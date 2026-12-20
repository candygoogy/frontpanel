using Frontpanel.Core;
using Frontpanel.Desktop;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Frontpanel.Tests;

[TestClass]
public sealed class ToolProfileTests
{
    private static readonly ToolRule[] Rules =
    [
        new("--threads", "integer", "Workers", 1, 16),
        new("-v", "checkbox", "Verbose"),
        new("/dest", "saveFile", "Destination"),
        new("--source", "openFile", "Source"),
        new("--format", "choice", "Format", Options: ["csv", "json"]),
        new("-T", "text", "Title")
    ];

    [TestMethod]
    public void ReuseAcrossPathsAndPartialEditsPreservesEveryArgument()
    {
        using var home = new TempHome();
        new ToolProfiles(home.Path).Save("pack", Rules);
        var profiles = new ToolProfiles(home.Path);
        foreach (var name in new[] { "pack", "PACK.exe", @"D:\local tools\Pack.EXE" })
        foreach (var n in new[] { "1", "5", "16" })
        foreach (var title in new[] { "private", "private \"é\" 日", "private=x", "private & more" })
        foreach (bool attached in new[] { true, false })
        {
            string[] args = [ "-v", "--source", "private.txt", "/dest:private.zip", "--format=json",
                .. attached ? new[] { "--threads=" + n } : new[] { "--threads", n }, "-T", title, "-T", "private" ];
            var editor = new EditorSession { Profiles = profiles };
            editor.Import(CommandLine.Format(new(name, args)));
            var first = editor.Suggestions();
            CollectionAssert.AreEqual(new[] { "Verbose", "Source", "Destination", "Format", "Workers", "Title", "Title 2" },
                first.Select(s => s.Field.Label).ToArray());
            editor.ApplySuggestions(first.Where((_, i) => i % 2 == 0).Select(s => s.Index), true);
            var rest = editor.Suggestions();
            Assert.AreEqual(3, rest.Count);
            editor.ApplySuggestions(rest.Select(s => s.Index), true);
            CollectionAssert.AreEqual(args, editor.Preview!.Arguments);
            Assert.AreEqual(0, editor.Suggestions().Count);
            string design = ProjectJson.Write(editor.Design);
            Assert.IsFalse(design.Contains("private"));
            var loaded = new EditorSession();
            loaded.Open(ProjectJson.Read(design));
            Assert.AreEqual(16, loaded.Design.Fields.Single(f => f.Label == "Workers").Max);
            Assert.AreEqual("saveFile", loaded.Design.Fields.Single(f => f.Label == "Destination").Kind);
            Assert.AreEqual(7, ToolRule.FromDesign(loaded.Design).Count());
        }
    }

    [TestMethod]
    public void ProfilesRespectBoundariesAndNeverCoerceIncompatibleValues()
    {
        using var home = new TempHome();
        var profiles = new ToolProfiles(home.Path);
        profiles.Save("pack", Rules);
        var session = new EditorSession { Profiles = profiles };
        session.Import("pack --threads 999 --format=xml --threads=01 -v other.txt -- -v --threads 4");
        var hints = session.Suggestions();
        Assert.AreEqual("Verbose", hints.Single(h => h.Index == 4).Field.Label);
        Assert.IsFalse(hints.Any(h => h.Index >= 6 || h.Field.Label is "Workers" or "Format"));
        session.Import("pack --threads --source input.txt --other /dest out.bin --threads");
        CollectionAssert.AreEqual(new[] { "Source", "Destination" }, session.Suggestions()
            .Where(s => s.Field.Kind is "openFile" or "saveFile").Select(s => s.Field.Label).ToArray());
        session.Import("pack -t sample --threads -v");
        Assert.IsFalse(session.Suggestions().Any(s => s.Field.Label == "Title"));
        Assert.AreEqual("Verbose", session.Suggestions().Last().Field.Label);
        session.Import("other --threads 3");
        Assert.IsFalse(session.Suggestions().Any(s => s.Field.Label == "Workers"));
    }

    [TestMethod]
    public void LearningCopiesControlDefinitionsOnly()
    {
        var session = new EditorSession();
        session.Import(@"D:\private\pack.exe --threads 3 --format=json -v --token private end.txt -- --after fixed");
        session.Bind(1, new("t", "integer", "Workers", 1, 16, Default: System.Text.Json.JsonSerializer.SerializeToElement(11)));
        session.Bind(2, new("f", "choice", "Format", Options: ["json", "csv"]), prefix: "--format=");
        session.Bind(3, new("v", "checkbox", "Verbose"));
        session.Bind(5, new("s", "text", "Secret"));
        session.Bind(6, new("x", "openFile", "Private file"));
        session.Bind(9, new("a", "text", "After"));
        using var home = new TempHome();
        var profiles = new ToolProfiles(home.Path);
        var rules = ToolRule.FromDesign(session.Design).ToArray();
        CollectionAssert.AreEqual(new[] { "--threads", "--format", "-v" }, rules.Select(r => r.Flag).ToArray());
        profiles.Save(session.Design.Tool, rules);
        string stored = File.ReadAllText(profiles.FileName);
        foreach (var excluded in new[] { "private", "token", "Default", "11", "fixed", "end.txt" })
            Assert.IsFalse(stored.Contains(excluded, StringComparison.OrdinalIgnoreCase));
    }

    [TestMethod]
    public void WritesPreserveOtherToolsAndRejectStaleOrDamagedProfiles()
    {
        using var home = new TempHome();
        var a = new ToolProfiles(home.Path);
        var b = new ToolProfiles(home.Path);
        a.Save("pack", Rules);
        Assert.Throws<FormatException>(() => b.Save("PACK.exe", [Rules[2]]));
        b.Save("copy", [Rules[1]]);
        a.Save("pack", []);
        Assert.AreEqual(0, a.For("pack").Count);
        Assert.AreEqual(1, new ToolProfiles(home.Path).For("copy.exe").Count);
        foreach (var invalid in new ToolRule[][] { [Rules[0], Rules[0]], [Rules[0] with { Min = 20 }],
            [Rules[1] with { Flag = "--token" }], [Rules[2] with { Flag = "--" }], [Rules[4] with { Options = ["a","a"] }] })
            Assert.Throws<FormatException>(() => a.Save("pack", invalid));
        foreach (string tool in new[] { "x\\y", "rg.exe", "7z", "ffmpeg", "sort" })
            Assert.Throws<FormatException>(() => a.Save(tool, Rules));
        foreach (string bad in new[] { "{", "null", """{"Version":2,"Profiles":[]}""", """{"Version":1,"Profiles":[null]}""",
            """{"Version":1,"Profiles":[{"Key":"x","Rules":[null]}]}""",
            """{"Version":1,"Profiles":[{"Key":"x","Rules":[{"Flag":"-v","Label":"V","Kind":"checkbox","Default":true}]}]}""" })
        {
            File.WriteAllText(a.FileName, bad);
            Assert.Throws<FormatException>(() => new ToolProfiles(home.Path));
            Assert.Throws<FormatException>(() => a.Save("pack", Rules));
            Assert.AreEqual(bad, File.ReadAllText(a.FileName));
        }
    }

    private sealed class TempHome : IDisposable
    {
        public string Path { get; } = Directory.CreateTempSubdirectory("fp profiles ").FullName;
        public void Dispose() => Directory.Delete(Path, true);
    }
}
