using System.Text.Json.Nodes;
using Frontpanel.Core;
using Frontpanel.Desktop;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Frontpanel.Tests;

[TestClass]
public sealed class LibraryTests
{
    [TestMethod]
    public void TemplateAndPinsSurviveRestartAndUseIndependentDesignCopies()
    {
        var folder = Directory.CreateTempSubdirectory("fp library ");
        try
        {
            var library = new StudioLibrary(folder.FullName);
            var project = StudioLibrary.BuiltIns().First();
            var file = Path.Combine(folder.FullName, "other file.json");
            File.WriteAllText(file, "unrelated");
            library.Pin(file, true);
            var item = library.SaveTemplate("  Film / 旅行  ", project).Templates.Single();
            project.Presets![0].Values["quality"] = "33";
            var reopened = new StudioLibrary(folder.FullName);
            Assert.AreEqual("28", ProjectJson.Read(reopened.Read().Templates.Single().Design).Presets![0].Values["quality"]);
            Assert.ThrowsExactly<FormatException>(() => library.SaveTemplate("film / 旅行", project));
            Assert.AreEqual(file, reopened.Read().Pinned.Single());
            Assert.AreEqual(1, reopened.Pin(file.ToUpperInvariant(), true).Pinned.Length);
            library.Pin(file, false);
            Assert.AreEqual(0, reopened.Read().Pinned.Length);
            Assert.AreEqual("unrelated", File.ReadAllText(file));
            reopened.Remove(item);
            Assert.AreEqual(0, library.Read().Templates.Length);
            File.WriteAllText(Path.Combine(folder.FullName, "library.json"), "{bad");
            Assert.ThrowsExactly<FormatException>(() => library.Pin(file, true));
            Assert.AreEqual("{bad", File.ReadAllText(Path.Combine(folder.FullName, "library.json")));
        }
        finally { folder.Delete(true); }
    }

    [TestMethod]
    public void AllStarterTemplatesProducePortableCommands()
    {
        foreach (var template in StudioLibrary.BuiltIns())
        {
            var session = new EditorSession();
            session.Open(ProjectJson.Read(ProjectJson.Write(template)));
            session.SetValue("input", "source clip.mp4");
            bool output = template.Fields.Any(f => f.Kind == "saveFile");
            if (output) session.SetValue("output", "result.mp4");
            Assert.IsNotNull(session.Preview);
            CollectionAssert.Contains(session.Preview.Arguments, "source clip.mp4");
            if (template.Tool == "ffmpeg") Assert.AreEqual("result.mp4", session.Preview.Arguments.Last());
            if (output) CollectionAssert.Contains(session.Preview.Arguments, "result.mp4");
        }
    }

    [TestMethod]
    public void PresetsRoundTripAndApplyInOneUndoWithoutCapturingOtherValues()
    {
        var session = new EditorSession();
        session.LoadExample();
        session.SetValue("input", @"D:\private\source.mp4");
        foreach (var codec in new[] { "libx264", "libx265" })
        foreach (var quality in new[] { "0", "7", "51" })
        {
            session.SetValue("codec", codec);
            session.SetValue("quality", quality);
            string name = $"旅行 {codec} · {quality}";
            session.SavePreset(name, ["codec", "quality"]);
            var json = ProjectJson.Write(session.Design);
            Assert.AreEqual(json, ProjectJson.Write(ProjectJson.Read(json)));
            Assert.IsFalse(json.Contains("private"));
            session.SetValue("codec", codec == "libx264" ? "libx265" : "libx264");
            session.SetValue("quality", "34");
            var before = session.CommandText;
            var design = session.Design;
            session.ApplyPreset(name);
            Assert.AreSame(design, session.Design);
            Assert.AreEqual(codec, session.Value("codec"));
            Assert.AreEqual(quality, session.Value("quality"));
            Assert.AreEqual(@"D:\private\source.mp4", session.Value("input"));
            session.Undo();
            Assert.AreEqual(before, session.CommandText);
            session.Redo();
            Assert.AreEqual(quality, session.Value("quality"));
        }
    }

    [TestMethod]
    public void UnbindingPrunesPresetMembersAndUndoRestoresThem()
    {
        var editor = new EditorSession();
        editor.Open(ProjectJson.Read(ProjectTests.Tags));
        editor.SavePreset("First", ["tag"]);
        editor.SavePreset("Both", ["tag", "fast"], "First");
        editor.Unbind(1);
        Assert.AreEqual(2, editor.Design.Presets!.Single().Values.Count);
        editor.Unbind(3);
        Assert.AreEqual("fast", editor.Design.Presets!.Single().Values.Keys.Single());
        editor.Unbind(4);
        Assert.IsNull(editor.Design.Presets);
        editor.Undo();
        editor.RemovePreset("Both");
        Assert.IsNull(editor.Design.Presets);
    }

    [TestMethod]
    public void InvalidPresetsAreRejectedWithoutChangingTheDesign()
    {
        var editor = new EditorSession();
        editor.LoadExample();
        var original = editor.Design;
        foreach (var id in new[] { "input", "output", "unknown" })
            Assert.Throws<FormatException>(() => editor.SavePreset("Private", [id]));
        Assert.Throws<FormatException>(() => editor.SavePreset("Empty", []));
        Assert.AreSame(original, editor.Design);
        editor.SavePreset("Portable", ["speed"]);
        Assert.Throws<FormatException>(() => editor.SavePreset(" portable ", ["quality"]));
        Assert.Throws<FormatException>(() => editor.Bind(7, new("speed", "text", "Speed")));
        foreach (var invalid in new[] { "null", "{}", "{\"name\":\"A\",\"values\":{}}",
            "{\"name\":\"A\",\"values\":{\"codec\":\"bad\"}}",
            "{\"name\":\"B\",\"values\":{\"quality\":\"99\"}}",
            "{\"name\":\"C\",\"values\":{\"input\":\"secret\"}}",
            "{\"name\":\"D\",\"values\":{\"speed\":null}}" })
        {
            var json = JsonNode.Parse(ProjectTests.VideoJson)!;
            json["presets"] = JsonNode.Parse("[" + invalid + "]");
            Assert.ThrowsExactly<ProjectValidationException>(() => ProjectJson.Read(json.ToJsonString()));
        }
    }
}
