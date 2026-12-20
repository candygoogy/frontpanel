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
    public void LauncherIsAlwaysOneSafeExecutableName()
    {
        Assert.AreEqual("Video Compressor.exe", ProjectEmitter.LauncherName("Video Compressor", "ffmpeg"));
        Assert.AreEqual("ffmpeg UI.exe", ProjectEmitter.LauncherName("ffmpeg", "FFMPEG.EXE"));
        Assert.AreEqual("変換 2.exe", ProjectEmitter.LauncherName("変換 2", "tool"));
        string[] pieces = ["..", "/", "\\", ":", " ", ".exe", "🙂", "\u202e", "$(Property)", "🎬", "É", "音声", "CON", "COM1", "nul", "PRN", "lpt9", "Aux", new string('a', 130)];
        foreach (var first in pieces)
        foreach (var second in pieces.Append(""))
        {
            var name = ProjectEmitter.LauncherName(first + second, "tool");
            Assert.AreEqual(name, Path.GetFileName(name));
            Assert.AreEqual(".exe", Path.GetExtension(name));
            Assert.IsTrue(name.Length is > 4 and <= 66 && name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0);
            Assert.IsFalse(name.Contains("..") || name.Contains('\u202e'));
            Assert.IsFalse(Path.GetFileNameWithoutExtension(name).ToUpperInvariant() is
                "CON" or "COM1" or "NUL" or "PRN" or "LPT9" or "AUX");
        }
    }

    [TestMethod]
    public void AccentsRoundTripAndLegacyDesignsStayCompatible()
    {
        var video = ProjectJson.Read(ProjectTests.VideoJson);
        Assert.IsNull(video.Accent);
        Assert.IsFalse(ProjectJson.Write(video).Contains("\"accent\""));
        foreach (var palette in AccentPalette.All)
        {
            var json = ProjectJson.Write(video with { Accent = palette.Id });
            Assert.AreEqual(palette.Id, ProjectJson.Read(json).Accent);
            Assert.AreEqual(json, ProjectJson.Write(ProjectJson.Read(json)));
        }
        Assert.Throws<ProjectValidationException>(() => ProjectJson.Write(video with { Accent = "unknown" }));
    }

    [TestMethod]
    public async Task GeneratesIndependentApp()
    {
        var video = ProjectJson.Read(ProjectTests.VideoJson) with { Accent = "violet", Theme = "dark" };
        var tree = ProjectEmitter.Emit(video);
        var again = ProjectEmitter.Emit(video);
        CollectionAssert.AreEqual(tree.Files.Keys.ToArray(), again.Files.Keys.ToArray());
        foreach (var (path, data) in tree.Files)
        {
            Assert.IsTrue(data.Span.SequenceEqual(again.Files[path].Span), path);
            if (path.EndsWith(".ttf") || path.EndsWith(".ico")) continue;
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
        var baseline = ProjectEmitter.Emit(ProjectJson.Read(ProjectTests.VideoJson) with { Icon = "terminal" });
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
