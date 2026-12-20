using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using System.Diagnostics;
using System.Xml.Linq;
using Frontpanel.Core;
using Frontpanel.Export;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using static Frontpanel.Tests.GeneratedAppChecks;

namespace Frontpanel.Tests;

[TestClass]
[DoNotParallelize]
public sealed class SourceExportTests
{
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("frontpanel developer é ");
    private string Target => Path.Combine(root.FullName, "Source project");

    [TestCleanup]
    public void Cleanup() => root.Delete(true);

    [TestMethod]
    public async Task SourceExportWorksWithoutSdk()
    {
        var video = ProjectJson.Read(ProjectTests.VideoJson);
        var standalone = ProjectEmitter.Emit(video);
        string[] names = ["PATH", "DOTNET_ROOT", "DOTNET_HOST_PATH", "MSBuildSDKsPath", "NUGET_PACKAGES"];
        var environment = names.ToDictionary(n => n, Environment.GetEnvironmentVariable);
        string missing = Path.Combine(root.FullName, "missing");
        try
        {
            foreach (var name in names) Environment.SetEnvironmentVariable(name, missing);
            await SourceExporter.ExportAsync(ProjectEmitter.Emit(video), Target, default);
        }
        finally
        {
            foreach (var (name, value) in environment) Environment.SetEnvironmentVariable(name, value);
        }

        Assert.IsFalse(Path.Exists(missing));
        var files = standalone.Files;
        foreach (var (path, data) in files)
            CollectionAssert.AreEqual(data.ToArray(), File.ReadAllBytes(Path.Combine(Target, path)), path);
        Assert.AreEqual(files.Count, Directory.GetFiles(Path.Combine(Target, "App"), "*", SearchOption.AllDirectories).Length);
        foreach (var path in new[] { "README.md", "THIRD-PARTY-NOTICES.md", "App/LICENSE.txt", "Tests/Tests.csproj", "Tests/ArgumentTests.cs" })
            Assert.IsTrue(File.Exists(Path.Combine(Target, path)), path);
        var handEdit = Path.Combine(Target, "App", "MainWindow.axaml");
        File.WriteAllText(handEdit, "keep");
        await Assert.ThrowsAsync<IOException>(() => SourceExporter.ExportAsync(standalone, Target, default));
        Assert.AreEqual("keep", File.ReadAllText(handEdit));
        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            SourceExporter.ExportAsync(standalone, Path.Combine(root.FullName, "cancel"), new CancellationToken(true)));
        Assert.AreEqual(1, root.GetFileSystemInfos().Length);
    }

    [TestMethod]
    public async Task JunctionCannotRedirectExport()
    {
        string real = root.CreateSubdirectory("real").FullName;
        string link = Path.Combine(root.FullName, "link");
        if (OperatingSystem.IsWindows())
        {
            // Directory junctions work without the symbolic-link privilege on Windows.
            using var process = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"))
            {
                WorkingDirectory = root.FullName, UseShellExecute = false, CreateNoWindow = true,
                ArgumentList = { "/d", "/c", "mklink", "/J", "link", "real" }
            })!;
            await process.WaitForExitAsync();
            Assert.AreEqual(0, process.ExitCode);
        }
        else Directory.CreateSymbolicLink(link, real);
        try
        {
            Assert.IsTrue(Directory.Exists(link));
            var tree = ProjectEmitter.Emit(ProjectJson.Read(ProjectTests.Tags));
            await Assert.ThrowsAsync<IOException>(() => SourceExporter.ExportAsync(tree, Path.Combine(link, "child"), default));
            Assert.AreEqual(0, Directory.GetFileSystemEntries(real).Length);
        }
        finally { Directory.Delete(link); }
    }

    [TestMethod]
    public async Task RebuildMatchesStandalone()
    {
        var video = Desktop.StudioLibrary.BuiltIns().First();
        await SourceExporter.ExportAsync(ProjectEmitter.Emit(video), Target, default);
        var path = Path.Combine(Target, "App", "BuildArguments.cs");
        string source = File.ReadAllText(path);
        File.WriteAllText(path, source.Replace("Quality (CRF)", "Compression quality"));
        await RunExportedTests();
        await DotNet(Target, "build", "App/App.csproj", "-c", "Release");
        await Verify(Target, ProjectTests.Expected, "Compression quality", model =>
        {
            model.GetType().GetMethod("UpdatePreview")!.Invoke(model, null);
            Assert.AreEqual("Choose a file for Video.", model.GetType().GetProperty("InputError")!.GetValue(model));
            Set(model, 1, ProjectTests.Expected[1]);
            Set(model, 3, 28);
            Set(model, 5, ProjectTests.Expected[8]);
        }, window =>
        {
            var selector = window.GetVisualDescendants().OfType<ComboBox>().Single(b => b.PlaceholderText == "Choose a preset");
            selector.SelectedIndex = 1;
            window.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, "Apply"))
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.AreEqual("High quality", selector.SelectedItem);
            Assert.IsTrue(window.GetVisualDescendants().OfType<Button>().Any(b => Equals(b.Content, "Active")));
            Assert.AreEqual("slow", window.FindControl<ComboBox>("Input4")!.SelectedItem);
            Assert.AreEqual(18d, window.FindControl<Slider>("Input3")!.Value);
            Assert.AreEqual("18", window.FindControl<TextBox>("Number3")!.Text);
            window.FindControl<ComboBox>("Input4")!.SelectedItem = "medium";
            Assert.AreEqual(-1, selector.SelectedIndex);
        });
        Assert.AreEqual("Quality (CRF)", video.Fields[2].Label);
    }

    [TestMethod]
    public async Task SuggestedAttachedOptionsSurviveGeneratedBuildAndRealArgv()
    {
        var editor = new Desktop.EditorSession();
        editor.Import("probe convert --tag=local --tag=other --gain=-3 /out:preview.txt --verbose -- --fixed");
        editor.ApplySuggestions([1, 2, 3, 4, 5], true);
        var tree = ProjectEmitter.Emit(editor.Design);
        await SourceExporter.ExportAsync(tree, Target, default);
        await RunExportedTests();
        await Verify(Target, ["convert", "--tag=a b", "--tag=", "--gain=-2", "/out:final file.txt",
            "--verbose", "--", "--fixed"], "Tag", model =>
        {
            Set(model, 1, "a b");
            Set(model, 2, "");
            Set(model, 3, -2);
            Set(model, 4, "final file.txt");
        });
    }

    [TestMethod]
    public async Task RepeatedArgumentsAndLiteralTestDataCompile()
    {
        const string literal = "\"\u0026 {Binding Name} $(Property) ../escape __CASES__";
        var project = ProjectJson.Read(ProjectTests.Tags);
        project = project with
        {
            Arguments = [.. project.Arguments, new Argument.Literal(literal)],
            Presets = [new(literal, new() { ["tag"] = literal, ["fast"] = "true" })],
            Fields = [project.Fields[0] with { Section = literal, Wide = true, ShowWhen = new("fast", "true") },
                project.Fields[1] with { Section = literal }]
        };
        await SourceExporter.ExportAsync(ProjectEmitter.Emit(project), Target, default);
        await RunExportedTests();
        await Verify(Target, ["--tag", "B", "--tag", "B", "--mode", "fast", literal], "Tag", model =>
        {
            Set(model, 1, "B");
            Set(model, 2, true);
        }, window =>
        {
            var tag = window.FindControl<TextBox>("Input1")!;
            var fast = window.FindControl<CheckBox>("Input2")!;
            var header = window.GetVisualDescendants().OfType<Button>().Single(b => Equals(ToolTip.GetTip(b), literal));
            Assert.IsFalse(tag.IsEffectivelyVisible);
            var picker = window.GetVisualDescendants().OfType<ComboBox>().Single(b => b.PlaceholderText == "Choose a preset");
            picker.SelectedIndex = 0;
            Assert.AreEqual(literal, picker.SelectedItem);
            window.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, "Apply"))
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.AreEqual(literal, tag.Text);
            Assert.IsTrue(fast.IsChecked);
            window.UpdateLayout();
            Assert.IsTrue(tag.IsEffectivelyVisible);
            Assert.IsTrue(tag.Bounds.Width > fast.Bounds.Width);
            header.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.IsFalse(fast.IsEffectivelyVisible);
            header.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.IsTrue(fast.IsEffectivelyVisible);
            fast.IsChecked = false;
            Assert.IsFalse(tag.IsEffectivelyVisible);
        });
    }

    private async Task RunExportedTests()
    {
        await DotNet(Target, "test", "Tests/Tests.csproj", "-c", "Release", "--logger", "trx;LogFileName=export.trx");
        var report = XDocument.Load(Directory.GetFiles(Target, "export.trx", SearchOption.AllDirectories).Single());
        var results = report.Descendants().Where(e => e.Name.LocalName == "UnitTestResult").ToArray();
        Assert.IsTrue(results.Length >= 2, "Expected discovered argument tests.");
        Assert.IsTrue(results.All(e => (string?)e.Attribute("outcome") == "Passed"));
    }
}
