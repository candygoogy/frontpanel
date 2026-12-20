using System.Text.Json;
using Frontpanel.Core;
using Frontpanel.Desktop;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Frontpanel.Tests;

[TestClass]
public sealed class SuggestionTests
{
    [TestMethod]
    public void FfmpegProfileIsExplicitAndAppliesInOneEdit()
    {
        const string video = "\"D:\\Tools and apps\\FFMPEG.EXE\" -i \"input clip.mp4\" -c:v libx265 -crf 23 -preset medium demo.mp4";
        var editor = new EditorSession();
        editor.Import(video);
        var original = editor.Design;
        var suggestions = FieldSuggestions.Find(original);
        CollectionAssert.AreEqual(new[] { 1, 3, 5, 7, 8 }, suggestions.Select(s => s.Index).ToArray());
        CollectionAssert.AreEqual(new[] { "openFile", "choice", "integer", "choice", "saveFile" },
            suggestions.Select(s => s.Field.Kind).ToArray());
        Assert.IsTrue(suggestions.All(s => s.Recommended));
        Assert.IsFalse(editor.CanUndo);
        editor.ApplySuggestions(suggestions.Select(s => s.Index), true);
        CollectionAssert.AreEqual(CommandLine.Parse(video).Arguments, editor.Preview!.Arguments);
        Assert.AreEqual(0, FieldSuggestions.Find(editor.Design).Count);
        Assert.AreEqual(51, editor.Design.Fields[2].Max);
        var json = ProjectJson.Write(editor.Design);
        Assert.IsFalse(json.Contains("Tools and apps") || json.Contains("input clip") || json.Contains("demo.mp4"));
        var reopened = new EditorSession();
        reopened.Open(ProjectJson.Read(json));
        Assert.AreEqual("libx265", reopened.Token(3));
        Assert.AreEqual("medium", reopened.Token(7));
        Assert.AreEqual("", reopened.Token(1));
        editor.Undo();
        Assert.AreSame(original, editor.Design);
        Assert.IsFalse(editor.CanUndo);
        editor.Redo();
        editor.SetValue(editor.Design.Fields[2].Id, "28");
        Assert.AreEqual("28", editor.Token(5));
        Assert.AreEqual("FFMPEG.EXE", editor.Design.Tool);
    }

    [TestMethod]
    public void AttachingFieldsNeverChangesTheArgumentVector()
    {
        string[] values = ["", "café file", "a=b", "-3", "-0", "00", "+7", "2147483648", "-2147483648",
            "x & y", "日本語", "a\"b", @"D:\A path\", "--flag", "@response", "https://example.test/a"];
        foreach (var prefix in new[] { "--tag=", "-Dkey=", "/TAG:", "--stream:0=", "--value=" })
        foreach (var value in values)
        {
            string[] vector = ["convert", prefix + value, "--tag", "same", "--tag", "same",
                "--gain", "-3", "--verbose", "--", "--stop=9", "file.txt"];
            var editor = new EditorSession();
            editor.Import(CommandLine.Format(new("probe", vector)));
            var proposals = FieldSuggestions.Find(editor.Design);
            CollectionAssert.AreEqual(new[] { 1, 3, 5, 7, 8 }, proposals.Select(s => s.Index).ToArray());
            editor.ApplySuggestions(proposals.Select(p => p.Index), false);
            CollectionAssert.AreEqual(vector, editor.Preview!.Arguments);
            Assert.AreEqual(value, editor.Value(editor.Design.Fields[0].Id));
            Assert.IsTrue(editor.Design.Fields.All(f => f.Default.ValueKind == JsonValueKind.Undefined));
            var design = ProjectJson.Read(ProjectJson.Write(editor.Design));
            var inputs = design.Fields.ToDictionary(f => f.Id, f => editor.Value(f.Id));
            CollectionAssert.AreEqual(vector, ArgumentBuilder.Build(design, inputs).Arguments);
            editor.SetValue(editor.Design.Fields[2].Id, "second");
            Assert.AreEqual("same", editor.Token(3));
            Assert.AreEqual("second", editor.Token(5));
            editor.SetValue(editor.Design.Fields[4].Id, "false");
            Assert.AreEqual("--", editor.Preview!.Arguments[8]);
        }
    }

    [TestMethod]
    public void MappingCanJoinAndSeparateAnExistingOption()
    {
        var editor = new EditorSession();
        editor.Import("probe --gain 3");
        editor.ApplySuggestions([1], true);
        var field = editor.Design.Fields.Single();
        editor.ApplyDraft("probe --gain=7");
        Assert.AreEqual(DraftStatus.NeedsMapping, editor.Status);
        editor.ResolveDraft(new() { [field.Id] = 0 });
        Assert.AreEqual(DraftStatus.Valid, editor.Status);
        Assert.AreEqual("7", editor.Value(field.Id));
        editor.SetValue(field.Id, "9");
        CollectionAssert.AreEqual(new[] { "--gain=9" }, editor.Preview!.Arguments);
        editor.ApplyDraft("probe --gain 10");
        editor.ResolveDraft(new() { [field.Id] = 1 });
        Assert.AreEqual(DraftStatus.Valid, editor.Status);
        editor.SetValue(field.Id, "12");
        CollectionAssert.AreEqual(new[] { "--gain", "12" }, editor.Preview!.Arguments);
        Assert.AreEqual(field, editor.Design.Fields.Single());
    }

    [TestMethod]
    public void AttachedDraftEditsAndRemappingPreservePrefixExactlyOnce()
    {
        var editor = new EditorSession();
        editor.Import("probe --gain=-3 /out:old.txt");
        editor.ApplySuggestions([0, 1], true);
        var gain = editor.Design.Fields[0];
        var output = editor.Design.Fields[1];
        editor.ApplyDraft("probe --gain=-4 /out:new.txt");
        Assert.AreEqual(DraftStatus.Valid, editor.Status);
        Assert.AreEqual("-4", editor.Value(gain.Id));
        Assert.AreEqual("new.txt", editor.Value(output.Id));
        editor.Bind(0, gain with { Label = "Level" });
        Assert.AreEqual("--gain=-4", editor.Token(0));
        editor.ApplyDraft("probe --level=-4 /out:new.txt");
        Assert.AreEqual(DraftStatus.NeedsMapping, editor.Status);
        editor.ResolveDraft(new() { [gain.Id] = 0, [output.Id] = 1 });
        Assert.AreEqual(DraftStatus.Valid, editor.Status);
        editor.SetValue(gain.Id, "-1");
        Assert.AreEqual("--level=-1", editor.Token(0));
        editor.Unbind(0);
        Assert.AreEqual(new Argument.Literal("--level=-1"), editor.Design.Arguments[0]);
        Assert.AreEqual("probe --level=-1 /out:new.txt", editor.CommandText);
    }

    [TestMethod]
    public void SuggestionsLeaveExistingControlsAndUnselectedOptionsAlone()
    {
        var editor = new EditorSession();
        editor.Import("probe sync --tag x --tag y --threads 4 --token=12345 -- --out=literal");
        editor.Bind(2, new Field("field1", "text", "Tag"));
        var before = editor.Design;
        var hints = FieldSuggestions.Find(before);
        Assert.AreEqual("Tag 2", hints[0].Field.Label);
        Assert.IsFalse(hints.Any(h => h.Index == 2 || h.Index >= 8));
        Assert.Throws<FormatException>(() => editor.ApplySuggestions([4, 99], true));
        Assert.AreSame(before, editor.Design);
        editor.ApplySuggestions([4, 7], true);
        Assert.AreEqual("x", editor.Value("field1"));
        Assert.AreEqual("12345", editor.Value(editor.Design.Fields.Last().Id));
        Assert.IsFalse(ProjectJson.Write(editor.Design).Contains("12345"));
        Assert.AreEqual(new Argument.Literal("4"), editor.Design.Arguments[6]);
        CollectionAssert.AreEqual(new[] { 6 }, FieldSuggestions.Find(editor.Design).Select(h => h.Index).ToArray());
        editor.Undo();
        Assert.AreSame(before, editor.Design);
    }

    [TestMethod]
    public void StreamSelectorsAndMultipleOutputsKeepTheirScope()
    {
        const string text = "ffmpeg -i left.mov -i right.mov -map 0:v:0 -c:v:0 libx264 -crf:v:0 20 first.mp4 " +
            "-map 1:v:0 -c:v:1 libx265 -preset:v:1 fast second.mp4";
        var editor = new EditorSession();
        editor.Import(text);
        var items = FieldSuggestions.Find(editor.Design);
        CollectionAssert.AreEqual(new[] { "Video", "Video 2", "Stream map", "Codec", "Quality (CRF)", "Save as",
            "Stream map 2", "Codec 2", "Encoding speed", "Save as 2" }, items.Select(s => s.Field.Label).ToArray());
        editor.ApplySuggestions(items.Select(s => s.Index), true);
        editor.SetValue(items[7].Field.Id, "libx264");
        var expected = CommandLine.Parse(text).Arguments;
        expected[14] = "libx264";
        CollectionAssert.AreEqual(expected, editor.Preview!.Arguments);
    }

    [TestMethod]
    public void AmbiguousShortFlagsAndOpaqueValuesStayConservative()
    {
        var command = CommandLine.Parse("tool search -i needle -o 8 --config @options --input - --debug -x -- --gain=17");
        var items = FieldSuggestions.Find(EditorSession.ImportedDesign(command));
        CollectionAssert.AreEqual(new[] { 2, 4, 9, 10 }, items.Select(i => i.Index).ToArray());
        Assert.AreEqual("text", items[0].Field.Kind);
        Assert.AreEqual("integer", items[1].Field.Kind);
        Assert.IsTrue(items[2].Recommended);
        Assert.IsFalse(items[3].Recommended);
    }

    [TestMethod]
    public void MalformedAttachedOptionsDoNotLoad()
    {
        var project = ProjectJson.Read(ProjectTests.Tags);
        foreach (string prefix in new[] { "", "=", "--=", "abc=", "-k", "/out", "--k=more", "--x\n=", "--key =",
            "/C:/", "--x=$(name)", "-x==" })
        {
            var args = project.Arguments.ToArray();
            args[1] = new Argument.Reference("tag", prefix);
            Assert.Throws<ProjectValidationException>(() => ProjectJson.Write(project with { Arguments = args }));
        }
        var json = ProjectJson.Write(project);
        var invalid = json.Replace("\"field\": \"tag\"", "\"field\": \"tag\", \"prefix\": \"--a=\", \"prefix\": \"--b=\"");
        Assert.Throws<ProjectValidationException>(() => ProjectJson.Read(invalid));
    }
}
