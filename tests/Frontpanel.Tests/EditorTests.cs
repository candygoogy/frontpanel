using Frontpanel.Core;
using Frontpanel.Desktop;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Frontpanel.Tests;

[TestClass]
public sealed class EditorTests
{
    private const string Video = "ffmpeg -i input.mp4 -c:v libx264 -crf 23 -preset medium output.mp4";

    [TestMethod]
    public void QualityChangesOneArgument()
    {
        var editor = new EditorSession();
        editor.Import(Video);
        editor.Bind(5, new Field("quality", "integer", "Quality", 0, 51));
        var gesture = new object();
        for (int i = 24; i <= 28; i++)
            editor.SetValue("quality", i.ToString(), gesture);
        var expected = CommandLine.Parse(Video).Arguments;
        expected[5] = "28";
        CollectionAssert.AreEqual(expected, editor.Preview!.Arguments);
        editor.ApplyDraft(Video.Replace("23", "21"));
        Assert.AreEqual("21", editor.Preview!.Arguments[5]);
        editor.Undo();
        Assert.AreEqual("28", editor.Preview!.Arguments[5]);
        editor.Undo();
        Assert.AreEqual("23", editor.Preview!.Arguments[5]);
        editor.Redo();
        Assert.AreEqual("28", editor.Preview!.Arguments[5]);
    }

    [TestMethod]
    public void AmbiguousDraftPreservesDesign()
    {
        var editor = new EditorSession();
        editor.Import("probe --tag A --tag A");
        editor.Bind(3, new Field("tag", "text", "Tag"));
        var design = editor.Design;
        editor.ApplyDraft("probe --tag A");
        Assert.AreEqual(DraftStatus.NeedsMapping, editor.Status);
        Assert.AreSame(design, editor.Design);
        editor.ResolveDraft(new() { ["tag"] = 1 });
        Assert.AreEqual(DraftStatus.Valid, editor.Status);
        Assert.AreEqual(new Argument.Reference("tag"), editor.Design.Arguments[1]);
        editor.Undo();
        Assert.AreSame(design, editor.Design);
        editor.ApplyDraft("probe \"invalid");
        Assert.AreEqual(DraftStatus.Invalid, editor.Status);
        Assert.AreSame(design, editor.Design);
    }

    [TestMethod]
    public void MovingFieldsPreservesArguments()
    {
        var editor = new EditorSession();
        editor.Import(Video);
        editor.Bind(3, new Field("codec", "text", "Codec"));
        editor.Bind(7, new Field("speed", "text", "Speed"));
        editor.Move("speed", 0, 1);
        CollectionAssert.AreEqual(new[] { "codec", "speed" }, editor.Design.Rows.Single());
        CollectionAssert.AreEqual(CommandLine.Parse(Video).Arguments, editor.Preview!.Arguments);
        editor.Undo();
        Assert.AreEqual(2, editor.Design.Rows.Length);
    }

    [TestMethod]
    public void MissingFileIsAnInputErrorAndDoesNotLeakIntoDesign()
    {
        var editor = new EditorSession();
        editor.Import(@"""D:\Test tools\probe.exe"" -i ""D:\My video.mp4""");
        editor.Bind(1, new Field("input", "openFile", "Input"));
        var design = editor.Design;
        Assert.AreEqual("probe.exe", design.Tool);
        Assert.IsFalse(ProjectJson.Write(design).Contains(@"D:"));
        editor.SetValue("input", "");
        Assert.IsTrue(editor.CanUseDesign);
        Assert.IsNull(editor.Preview);
        Assert.IsNotNull(editor.InputError);
        editor.ApplyDraft("probe \"");
        Assert.IsFalse(editor.CanUseDesign);
        Assert.IsNotNull(editor.DraftError);
        editor.DiscardDraft();
        Assert.AreSame(design, editor.Design);
        Assert.IsNotNull(editor.InputError);
        editor.Undo();
        Assert.IsNull(editor.InputError);
        Assert.AreEqual(@"D:\My video.mp4", editor.Preview!.Arguments[1]);
    }

    [TestMethod]
    public void EmptyFileDoesNotBlockAuthoringOrHideOtherValidationFailures()
    {
        var editor = new EditorSession();
        editor.Import("probe -i \"\" -q 5");
        editor.Bind(1, new Field("input", "openFile", "Input"));
        editor.Bind(3, new Field("quality", "integer", "Quality", 0, 10));
        Assert.IsNull(editor.Preview);
        Assert.IsNotNull(editor.InputError);
        editor.ApplyDraft("probe -i \"\" -q 25");
        Assert.AreEqual(DraftStatus.Invalid, editor.Status);
        Assert.AreEqual("5", editor.Value("quality"));
        editor.DiscardDraft();
        editor.SetValue("input", "video.mp4");
        Assert.AreEqual("5", editor.Preview!.Arguments[3]);
    }

    [TestMethod]
    public void MappingRequiresOneExplicitDecisionPerField()
    {
        var editor = new EditorSession();
        editor.Import("probe --tag A --tag A");
        editor.Bind(1, new Field("first", "text", "First"));
        editor.Bind(3, new Field("second", "text", "Second"));
        var original = editor.Design;
        editor.ApplyDraft("probe --tag B --tag C");
        Assert.AreEqual(DraftStatus.NeedsMapping, editor.Status);
        editor.ResolveDraft(new() { ["first"] = 1, ["second"] = 1 });
        Assert.AreSame(original, editor.Design);
        Assert.AreEqual(DraftStatus.NeedsMapping, editor.Status);
        editor.ResolveDraft(new() { ["first"] = -1, ["second"] = 1 });
        Assert.AreEqual("B", editor.Value("second"));
        Assert.AreEqual("second", editor.Design.Rows.Single().Single());
        Assert.AreEqual(new Argument.Literal("C"), editor.Design.Arguments[3]);
        editor.Undo();
        Assert.AreSame(original, editor.Design);
    }

    [TestMethod]
    public void EditingAnotherArgumentPreservesAnOmittedSwitch()
    {
        var editor = new EditorSession();
        editor.Import("probe --verbose --tag A");
        editor.Bind(0, new Field("verbose", "checkbox", "Verbose"));
        editor.Bind(2, new Field("tag", "text", "Tag"));
        editor.SetValue("verbose", "false");
        Assert.AreEqual("probe --tag A", editor.CommandText);
        editor.ApplyDraft("probe --tag B");
        Assert.AreEqual(DraftStatus.Valid, editor.Status);
        Assert.AreEqual("B", editor.Value("tag"));
        Assert.AreEqual("false", editor.Value("verbose"));
        editor.SetValue("verbose", "true");
        Assert.AreEqual("probe --verbose --tag B", editor.CommandText);
    }

    [TestMethod]
    public void DuplicatesNeverRebindSilently()
    {
        for (int count = 2; count < 10; count++)
        for (int index = 0; index < count; index++)
        {
            var editor = new EditorSession();
            editor.Import("probe " + string.Join(" ", Enumerable.Repeat("X", count)));
            editor.Bind(index, new Field("tag", "text", "Tag"));
            var old = editor.Design;
            editor.ApplyDraft("probe " + string.Join(" ", Enumerable.Repeat("X", count - 1)));
            Assert.AreEqual(DraftStatus.NeedsMapping, editor.Status);
            Assert.AreSame(old, editor.Design);
        }
    }
}
