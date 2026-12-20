using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Loader;
using System.Text;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.VisualTree;
using Frontpanel.Core;
using Frontpanel.Export;
using Frontpanel.Runtime;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Frontpanel.Tests;

[TestClass]
[DoNotParallelize]
public sealed class EmissionTests
{
    [TestMethod]
    public async Task GeneratesIndependentApp()
    {
        var video = ProjectJson.Read(ProjectTests.VideoJson);
        var tree = ProjectEmitter.Emit(video);
        var again = ProjectEmitter.Emit(video);
        CollectionAssert.AreEqual(tree.Files.Keys.ToArray(), again.Files.Keys.ToArray());
        foreach (var (path, data) in tree.Files)
        {
            Assert.IsTrue(data.Span.SequenceEqual(again.Files[path].Span), path);
            if (path.EndsWith(".ttf")) continue;
            var text = Encoding.UTF8.GetString(data.Span);
            Assert.IsFalse(text.Contains(Path.GetFullPath(Environment.CurrentDirectory)), path);
            Assert.IsFalse(text.Contains("ProjectReference") || text.Contains("Frontpanel."), path);
        }
        Assert.IsTrue(Encoding.UTF8.GetString(tree.Files["App/MainWindow.axaml"].Span).Contains("<Slider"));
        await BuildAndCheck(tree, ProjectTests.Expected, "Quality (CRF)", model =>
        {
            Set(model, 1, ProjectTests.Expected[1]);
            Set(model, 3, 28);
            Set(model, 5, ProjectTests.Expected[8]);
        });
    }

    [TestMethod]
    public async Task UntrustedTextRemainsLiteral()
    {
        string[] literals = ["\" & '<xml>'", "{Binding Name}", "$(SomeProperty)", "CON", "../escape",
            "x);}#error", "日本語", @"C:\ends with slash\", "", "<Target Name=\"Build\"/>"];
        string label = string.Join(" ", literals);
        var project = ProjectJson.Read(ProjectTests.Tags);
        project = project with
        {
            Name = label, Icon = "../escape",
            Arguments = [.. project.Arguments, .. literals.Select(t => new Argument.Literal(t))],
            Fields = [project.Fields[0] with { Label = label }, project.Fields[1]]
        };
        var tree = ProjectEmitter.Emit(project);
        var baseline = ProjectEmitter.Emit(ProjectJson.Read(ProjectTests.VideoJson));
        CollectionAssert.AreEqual(baseline.Files.Keys.ToArray(), tree.Files.Keys.ToArray());
        foreach (var (path, data) in tree.Files)
            if (!path.EndsWith(".cs") && !path.EndsWith(".axaml"))
                Assert.IsTrue(data.Span.SequenceEqual(baseline.Files[path].Span), path);
        Assert.IsFalse(Encoding.UTF8.GetString(tree.Files["App/MainWindow.axaml"].Span).Contains("$(SomeProperty)"));
        await BuildAndCheck(tree, ["--tag", "B", "--tag", "B", "--mode", "fast", .. literals], label, model =>
        {
            Set(model, 1, "B");
            Set(model, 2, true);
        });
    }

    private static void Set(object model, int index, object value) =>
        model.GetType().GetProperty($"Field{index}")!.SetValue(model, value);

    private static async Task BuildAndCheck(SourceTree tree, string[] expected, string label, Action<object> configure)
    {
        var root = Directory.CreateTempSubdirectory("frontpanel emission ");
        var context = new AssemblyLoadContext(null, isCollectible: true);
        try
        {
            string target = Path.Combine(root.FullName, "source");
            await tree.WriteNewAsync(target, default);
            await Assert.ThrowsAsync<IOException>(() => tree.WriteNewAsync(target, default));
            var rootPath = Path.GetFullPath(Path.Combine(RuntimeEnvironment.GetRuntimeDirectory(), "../../.."));
            var start = new ProcessStartInfo(Path.Combine(rootPath, OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet"))
            {
                WorkingDirectory = target, UseShellExecute = false, CreateNoWindow = true,
                ArgumentList = { "build", "App/App.csproj", "-c", "Release", "--disable-build-servers" },
                RedirectStandardOutput = true, RedirectStandardError = true
            };
            using var build = Process.Start(start)!;
            var log = Task.WhenAll(build.StandardOutput.ReadToEndAsync(), build.StandardError.ReadToEndAsync());
            try { await build.WaitForExitAsync().WaitAsync(TimeSpan.FromMinutes(3)); }
            finally { if (!build.HasExited) build.Kill(true); }
            Assert.AreEqual(0, build.ExitCode, string.Join("\n", await log));
            Assert.IsFalse(Path.Exists(Path.Combine(root.FullName, "escape")));
            string dll = Path.Combine(target, "App/bin/Release/net10.0/App.dll");
            var app = context.LoadFromStream(new MemoryStream(await File.ReadAllBytesAsync(dll)));
            Assert.IsFalse(app.GetReferencedAssemblies().Any(a => a.Name!.StartsWith("Frontpanel")));
            var model = Activator.CreateInstance(app.GetType("GeneratedApp.FormViewModel")!)!;
            configure(model);
            var args = (string[])model.GetType().GetMethod("BuildArguments")!.Invoke(model, null)!;
            CollectionAssert.AreEqual(expected, args);
            var result = await ProcessRunner.RunAsync(ProcessRunnerTests.ProbePath, args, null, default);
            Assert.AreEqual(RunStatus.Succeeded, result.Status, result.Error);
            CollectionAssert.AreEqual(expected, JsonSerializer.Deserialize<string[]>(string.Concat(result.Output.Select(c => c.Text))));
            var session = HeadlessUnitTestSession.GetOrStartForAssembly(typeof(EmissionTests).Assembly);
            await session.Dispatch(() =>
            {
                var window = (Window)Activator.CreateInstance(app.GetType("GeneratedApp.MainWindow")!)!;
                try
                {
                    window.Show();
                    window.UpdateLayout();
                    Assert.IsTrue(window.GetVisualDescendants().OfType<TextBlock>().Any(b => b.Text == label));
                }
                finally { window.Close(); }
            }, default).WaitAsync(TimeSpan.FromSeconds(15));
        }
        finally
        {
            context.Unload();
            root.Delete(true);
        }
    }
}
