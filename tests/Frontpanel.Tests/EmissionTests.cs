using System.Text;
using Frontpanel.Core;
using static Frontpanel.Tests.GeneratedAppChecks;
using Frontpanel.Export;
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

    private static async Task BuildAndCheck(SourceTree tree, string[] expected, string label, Action<object> configure)
    {
        var root = Directory.CreateTempSubdirectory("frontpanel emission ");
        try
        {
            string target = Path.Combine(root.FullName, "source");
            await tree.WriteNewAsync(target, default);
            await Assert.ThrowsAsync<IOException>(() => tree.WriteNewAsync(target, default));
            await DotNet(target, "build", "App/App.csproj", "-c", "Release");
            Assert.IsFalse(Path.Exists(Path.Combine(root.FullName, "escape")));
            await Verify(target, expected, label, configure);
        }
        finally { root.Delete(true); }
    }
}
