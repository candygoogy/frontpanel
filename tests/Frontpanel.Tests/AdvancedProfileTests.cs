using Frontpanel.Core;
using Frontpanel.Desktop;
using Frontpanel.Export;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Frontpanel.Tests;

[TestClass]
public sealed class AdvancedProfileTests
{
    private static readonly ToolRule[] Rules =
    [
        new("-v", "checkbox", "Verbose"),
        new("--config", "text", "Settings"),
        new("#1", "openFile", "Source", Subcommand: "convert"),
        new("#2", "saveFile", "Destination", Subcommand: "convert"),
        new("--mode", "choice", "Mode", Options: ["fast", "best"], Subcommand: "convert"),
        new("--level", "integer", "Level", 1, 9, Subcommand: "convert", When: "--mode=best"),
        new("--log", "text", "Log label", Subcommand: "convert", When: "-v"),
        new("#1", "text", "Identifier", Subcommand: "inspect"),
        new("--level", "text", "Detail", Subcommand: "inspect"),
        new("#1", "text", "Remote", Subcommand: "remote add")
    ];

    [TestMethod]
    public void PositionalSlotsSurviveOptionsSeparatorsAndPartialBinding()
    {
        using var fixture = new Fixture();
        foreach (var src in new[] { "plain", "é folder/one.txt", "a=b", "日本.csv" })
        foreach (var dest in new[] { "-name", "a b.txt", "新.txt" })
        foreach (var config in new[] { new[] { "--config", "settings.txt" }, new[] { "--config=settings.txt" } })
        {
            string[] args = [.. config, "convert", "-v", src, "--", dest];
            var editor = fixture.Import(CommandLine.Format(new("pack.exe", args)));
            var first = editor.Suggestions();
            CollectionAssert.AreEqual(new[] { "Settings", "Verbose", "Source", "Destination" }, first.Select(s => s.Field.Label).ToArray());
            editor.ApplySuggestions(first.Take(3).Select(s => s.Index), true);
            var remaining = editor.Suggestions().Single();
            Assert.AreEqual("Destination", remaining.Field.Label);
            editor.ApplySuggestions([remaining.Index], true);
            CollectionAssert.AreEqual(args, editor.Preview!.Arguments);
        }
        Assert.AreEqual("Remote", fixture.Import("pack remote add origin").Suggestions().Single().Field.Label);
        Assert.AreEqual("Identifier", fixture.Import("pack inspect item").Suggestions().Single().Field.Label);
        Assert.AreEqual("Detail", fixture.Import("pack inspect --level=raw").Suggestions().Single().Field.Label);
        Assert.IsFalse(fixture.Import("pack convert --unknown file.txt out.txt").Suggestions()
            .Any(s => s.Field.Label is "Source" or "Destination"));
        Assert.IsFalse(fixture.Import("pack -- convert file.txt").Suggestions().Any(s => s.Field.Label == "Source"));
    }

    [TestMethod]
    public void ConditionalOptionsOmitWholePairsAndRestoreValuesWithoutAProfile()
    {
        using var fixture = new Fixture();
        foreach (bool attached in new[] { true, false })
        foreach (bool partial in new[] { true, false })
        {
            string[] args = ["convert", .. attached ? new[] { "--level=7" } : new[] { "--level", "7" },
                "--log", "hello world", "--mode=best", "-v", "in", "out"];
            var editor = fixture.Import(CommandLine.Format(new("pack", args)));
            var hints = editor.Suggestions();
            Assert.AreEqual(6, hints.Count);
            Assert.Throws<FormatException>(() => editor.ApplySuggestions([hints[0].Index], true));
            if (partial) editor.ApplySuggestions(hints.Where(s => s.Field.Label is "Mode" or "Verbose").Select(s => s.Index), true);
            editor.ApplySuggestions(editor.Suggestions().Select(s => s.Index), true);
            CollectionAssert.AreEqual(args, editor.Preview!.Arguments);
            string Id(string label) => editor.Design.Fields.Single(f => f.Label == label).Id;
            var saved = ProjectJson.Read(ProjectJson.Write(editor.Design));
            Assert.IsNotNull(saved.Fields.Single(f => f.Label == "Level").ShowWhen);
            Assert.AreEqual("--mode=best", ToolRule.FromDesign(saved).Single(r => r.Flag == "--level").When);
            var loaded = new EditorSession();
            loaded.Open(saved);
            foreach (var f in saved.Fields) loaded.SetValue(f.Id, editor.Value(f.Id));
            loaded.ApplyDraft(loaded.CommandText.Replace("--mode=best", "--mode=fast"));
            Assert.AreEqual(DraftStatus.Invalid, loaded.Status);
            loaded.DiscardDraft();
            CollectionAssert.AreEqual(args, loaded.Preview!.Arguments);
            loaded.SetValue(Id("Mode"), "fast");
            loaded.SetValue(Id("Verbose"), "false");
            CollectionAssert.AreEqual(new[] { "convert", "--mode=fast", "in", "out" }, loaded.Preview!.Arguments);
            loaded.ApplyDraft("pack convert --mode=fast other out");
            Assert.AreEqual("other", loaded.Value(Id("Source")));
            loaded.Undo();
            loaded.SetValue(Id("Verbose"), "true");
            loaded.SetValue(Id("Mode"), "best");
            CollectionAssert.AreEqual(args, loaded.Preview!.Arguments);
            Assert.IsNotNull(ProjectEmitter.Emit(saved));
        }
    }

    [TestMethod]
    public void ScopeAndConditionSurviveSharingAndRejectAmbiguousRules()
    {
        using var fixture = new Fixture();
        var encoded = new PortableProfile("pack", Rules).Encode();
        StringAssert.Contains(System.Text.Encoding.UTF8.GetString(encoded), "\"version\": 2");
        Assert.Throws<FormatException>(() => new PortableProfile("pack", [Rules[5]]).Encode());
        var copy = PortableProfile.Decode(encoded);
        var saved = fixture.Profiles.For("pack");
        Assert.IsTrue(copy.Compare(saved).All(c => c.Change == RuleChange.Identical));
        var incoming = copy with { Rules = [Rules[8] with { Label = "Changed" }] };
        var merged = incoming.Merge(saved, [Rules[8].Key]);
        Assert.AreEqual("Level", merged.Single(r => r.Key == Rules[5].Key).Label);
        Assert.AreEqual("Changed", merged.Single(r => r.Key == Rules[8].Key).Label);
        foreach (string command in new[] { "pack convert --level 5", "pack convert --level 5 --mode fast",
            "pack convert --mode best --level 5 --mode fast" })
            Assert.IsFalse(fixture.Import(command).Suggestions().Any(s => s.Field.Label == "Level"));
        foreach (var invalid in new ToolRule[] {
            new("#0", "text", "Zero"), new("#01", "text", "Alias"), new("#1", "checkbox", "Invalid switch"),
            new("--x", "text", "Bad", Subcommand: "bad/verb"), new("--x", "text", "Bad", When: "--missing"),
            new("--x", "text", "Bad", When: "--config=foo"), new("--x", "text", "Bad", When: "--mode=unknown", Subcommand: "convert") })
            Assert.Throws<FormatException>(() => fixture.Profiles.Save("pack", [.. Rules, invalid]));
    }

    [TestMethod]
    public void ConditionalSwitchAndDetachedFlagCannotRemoveUnrelatedTokens()
    {
        using var fixture = new Fixture();
        fixture.Profiles.Save("pack", [new("--detail", "checkbox", "Details"),
            new("-v", "checkbox", "Verbose", When: "--detail"),
            new("--count", "integer", "Count", 1, 10, When: "--detail")]);
        var editor = fixture.Import("pack --detail -v --count 5 plain");
        editor.ApplySuggestions(editor.Suggestions().Select(s => s.Index), true);
        var design = editor.Design;
        var driver = design.Fields.Single(f => f.Label == "Details");
        editor.SetValue(driver.Id, "false");
        CollectionAssert.AreEqual(new[] { "plain" }, editor.Preview!.Arguments);
        editor.Undo();
        CollectionAssert.AreEqual(new[] { "--detail", "-v", "--count", "5", "plain" }, editor.Preview!.Arguments);
        var args = design.Arguments.ToArray();
        args[2] = new Argument.Literal("unrelated");
        Assert.Throws<ProjectValidationException>(() => ProjectValidation.Validate(design with { Arguments = args }));
    }

    private sealed class Fixture : IDisposable
    {
        private readonly DirectoryInfo home = Directory.CreateTempSubdirectory("fp advanced ");
        public ToolProfiles Profiles { get; }
        public Fixture()
        {
            new ToolProfiles(home.FullName).Save("pack", Rules);
            Profiles = new ToolProfiles(home.FullName);
        }
        public EditorSession Import(string text)
        {
            var editor = new EditorSession { Profiles = Profiles };
            editor.Import(text);
            return editor;
        }
        public void Dispose() => home.Delete(true);
    }
}
