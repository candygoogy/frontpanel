using Frontpanel.Core;
using Frontpanel.Desktop;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Frontpanel.Tests;

[TestClass]
public sealed class LayoutTests
{
    [TestMethod]
    public void LayoutRoundTripsIndependentlyOfCommandAndValues()
    {
        var video = ProjectJson.Read(ProjectTests.VideoJson);
        var original = ProjectJson.Write(video);
        Assert.IsFalse(original.Contains("section") || original.Contains("showWhen") || original.Contains("wide"));
        foreach (var section in new[] { "Encoding", "  色彩 & <Output>  ", "", "{Binding Name}", "Audio \"main\"" })
        foreach (var option in video.Fields[1].Options!)
        foreach (int wide in new[] { -1, 0, 1 })
        {
            var editor = new EditorSession();
            editor.Open(video);
            editor.SetLayout("speed", 1, 2, section, wide, new("codec", option));
            var json = ProjectJson.Write(editor.Design);
            var project = ProjectJson.Read(json);
            Assert.AreEqual(json, ProjectJson.Write(project));
            Assert.AreEqual(section.Length == 0 ? null : section.Trim(), project.Fields[2].Section);
            Assert.AreEqual(wide == 1, project.Fields[3].Wide);
            Assert.AreEqual(new VisibilityRule("codec", option), project.Fields[3].ShowWhen);
            CollectionAssert.AreEqual(ProjectTests.Expected, ArgumentBuilder.Build(project, ProjectTests.VideoValues).Arguments);
            editor.Undo();
            Assert.AreEqual(original, ProjectJson.Write(editor.Design));
            editor.Redo();
            Assert.AreEqual(json, ProjectJson.Write(editor.Design));
        }
    }

    [TestMethod]
    public void InvalidRulesCannotHideRequiredInputsOrCreateDependencies()
    {
        var video = ProjectJson.Read(ProjectTests.VideoJson);
        void Reject(string id, VisibilityRule rule)
        {
            var project = video with { Fields = video.Fields.Select(f => f.Id == id ? f with { ShowWhen = rule } : f).ToArray() };
            Assert.ThrowsExactly<ProjectValidationException>(() => ProjectValidation.Validate(project));
        }
        Reject("input", new("codec", "libx264"));
        Reject("output", new("codec", "libx264"));
        Reject("quality", new("missing", "true"));
        Reject("speed", new("quality", "23"));
        Reject("speed", new("codec", "libx26"));
        Reject("speed", new("speed", "fast"));
        var editor = new EditorSession();
        editor.Open(video);
        editor.SetLayout("speed", 1, 1, null, 0, new("codec", "libx264"));
        var saved = editor.Design;
        Assert.ThrowsExactly<ProjectValidationException>(() =>
            editor.SetLayout("codec", 1, 1, null, 1, new("speed", "fast")));
        Assert.ThrowsExactly<ProjectValidationException>(() =>
            editor.SetLayout("quality", 1, 2, "Bad\nname", -1, null));
        Assert.AreSame(saved, editor.Design);
        var tags = ProjectJson.Read(ProjectTests.Tags);
        editor.Open(tags);
        Assert.ThrowsExactly<ProjectValidationException>(() => editor.SetLayout("tag", 0, 0, null, -1, new("fast", "yes")));
    }

    [TestMethod]
    public void MovingEditingAndRemovingFieldsKeepValidGroups()
    {
        var editor = new EditorSession();
        editor.Open(ProjectJson.Read(ProjectTests.VideoJson));
        var rule = new VisibilityRule("codec", "libx264");
        Field Speed() => editor.Design.Fields.Single(f => f.Id == "speed");
        editor.SetLayout("speed", 1, 2, "Encoding", 1, rule);
        editor.Bind(editor.Position("speed"), new Field("speed", "choice", "Preset", Options: ["medium", "fast"]));
        Assert.AreEqual(rule, Speed().ShowWhen);
        Assert.IsTrue(Speed().Wide);
        editor.Shift("codec", -1);
        Assert.AreEqual("Encoding", editor.Design.Fields.Single(f => f.Id == "input").Section);
        editor.Move("speed", 2, 0);
        Assert.IsFalse(Speed().Wide);
        editor.Move("speed", 0, 1);
        Assert.IsNull(Speed().Section);
        editor.Unbind(editor.Position("codec"));
        Assert.IsNull(Speed().ShowWhen);
        editor.Undo();
        Assert.AreEqual(rule, Speed().ShowWhen);
        ProjectValidation.Validate(editor.Design);
    }
}
