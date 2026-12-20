using Frontpanel.Core;
using Frontpanel.Desktop;
using Frontpanel.Runtime;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Frontpanel.Tests;

[TestClass]
public sealed class ToolCompatibilityTests
{
    [TestMethod]
    public async Task WindowsSortRunsThePastedCommandAndProtectsExistingOutput()
    {
        if (!OperatingSystem.IsWindows()) return;
        var folder = Directory.CreateTempSubdirectory("fp sort ");
        try
        {
            string input = Path.Combine(folder.FullName, "unsorted text.txt");
            string output = Path.Combine(folder.FullName, "sorted text.txt");
            File.WriteAllLines(input, ["apple", "pear", "banana"]);
            var editor = new EditorSession();
            editor.Import(CommandLine.Format(new("sort.exe", ["/R", input, "/O", output])));
            editor.ApplySuggestions(FieldSuggestions.Find(editor.Design).Select(s => s.Index), true);
            var tools = new ToolSelection(Path.Combine(folder.FullName, "settings.json"));
            tools.Select(editor.Tool, Path.Combine(Environment.SystemDirectory, "sort.exe"));
            var session = new RunSession(editor, tools);
            Assert.AreEqual(RunStatus.Succeeded, (await session.RunAsync())!.Status);
            CollectionAssert.AreEqual(new[] { "pear", "banana", "apple" }, File.ReadAllLines(output));
            editor.SetValue(editor.Design.Fields.Single(f => f.Kind == "checkbox").Id, "false");
            Assert.AreEqual(RunStatus.FailedToStart, (await session.RunAsync())!.Status);
            CollectionAssert.AreEqual(new[] { "pear", "banana", "apple" }, File.ReadAllLines(output));
        }
        finally { folder.Delete(true); }
    }

    [TestMethod]
    public async Task SortRejectsPathsThatWindowsWouldSilentlyRename()
    {
        if (!OperatingSystem.IsWindows()) return;
        var encoding = System.Text.CodePagesEncodingProvider.Instance.GetEncoding(0)!;
        if (encoding.GetString(encoding.GetBytes("🗂")) == "🗂") return;
        var folder = Directory.CreateTempSubdirectory("fp sort ");
        try
        {
            var editor = new EditorSession();
            editor.Import(CommandLine.Format(new("sort", ["source.txt", "/O", Path.Combine(folder.FullName, "🗂.txt")])));
            var tools = new ToolSelection(Path.Combine(folder.FullName, "settings.json"));
            tools.Select(editor.Tool, Path.Combine(Environment.SystemDirectory, "sort.exe"));
            var session = new RunSession(editor, tools, (_, _, _, _) => throw new Exception("Unsafe path reached Sort"));
            var result = await session.RunAsync();
            Assert.AreEqual(RunStatus.FailedToStart, result!.Status);
            StringAssert.Contains(result.Error, "Windows Sort");
            Assert.Throws<FormatException>(() => new JobQueue(editor, session).AddCurrent());
        }
        finally { folder.Delete(true); }
    }

    [TestMethod]
    public void TemplateArgumentsUseTheToolsOwnConventions()
    {
        string[] Build(string tool)
        {
            var template = StudioLibrary.BuiltIns().Single(p => p.Tool == tool);
            var editor = new EditorSession();
            editor.Open(ProjectJson.Read(ProjectJson.Write(template)));
            editor.SetValue("input", "source file.txt");
            if (tool != "rg") editor.SetValue("output", "new file.zip");
            return editor.Preview!.Arguments;
        }

        CollectionAssert.AreEqual(new[] { "a", "-tzip", "-sae", "-mcu=on", "-mx=5", "--", "new file.zip", "source file.txt" }, Build("7z"));
        CollectionAssert.AreEqual(new[] { "source file.txt", "/O", "new file.zip" }, Build("sort"));
        CollectionAssert.AreEqual(new[] { "--no-config", "--color=never", "-F", "-n", "-i", "-e", "error", "--", "source file.txt" }, Build("rg"));
    }

    [TestMethod]
    public void ProfilesPreserveExactArgumentsAcrossPartialApplication()
    {
        foreach (var input in new[] { "private file.txt", @"D:\path with spaces\private 日.log", "private", "private=a.csv" })
        foreach (var pattern in new[] { "12", "--verbose", "data.txt", "a & b", "é東京", "hello \"world\"" })
        {
            Check("sort.exe", ["/r", input, "/O", "out.txt"], ["checkbox", "openFile", "saveFile"]);
            Check("7Z.EXE", ["a", "-tzip", "-mx=9", "--", "out.zip", input], ["choice", "saveFile", "openFile"]);
            Check("RG.exe", ["-i", "-n", "-e", pattern, "--", input], ["checkbox", "checkbox", "text", "openFile"]);
            Check("rg", ["--regexp=" + pattern, input], ["text", "openFile"]);
        }

        static void Check(string tool, string[] arguments, string[] kinds)
        {
            var editor = new EditorSession();
            editor.Import(CommandLine.Format(new(tool, arguments)));
            var first = FieldSuggestions.Find(editor.Design);
            CollectionAssert.AreEqual(kinds, first.Select(s => s.Field.Kind).ToArray());
            Assert.IsTrue(first.All(s => s.Recommended));
            editor.ApplySuggestions(first.Where((_, i) => i % 2 == 0).Select(s => s.Index), true);
            var rest = FieldSuggestions.Find(editor.Design);
            CollectionAssert.AreEqual(first.Where((_, i) => i % 2 == 1).Select(s => s.Index).ToArray(),
                rest.Select(s => s.Index).ToArray());
            editor.ApplySuggestions(rest.Select(s => s.Index), true);
            CollectionAssert.AreEqual(arguments, editor.Preview!.Arguments);
            Assert.AreEqual(0, FieldSuggestions.Find(editor.Design).Count);
            Assert.IsFalse(ProjectJson.Write(editor.Design).Contains("private"));
        }
    }

    [TestMethod]
    public void PositionalAndOptionRolesStayToolSpecific()
    {
        static FieldSuggestion[] Find(string command) =>
            FieldSuggestions.Find(EditorSession.ImportedDesign(CommandLine.Parse(command))).ToArray();

        var search = Find("rg -F -i error app.log");
        CollectionAssert.AreEqual(new[] { "checkbox", "checkbox", "text", "openFile" }, search.Select(s => s.Field.Kind).ToArray());
        var archive = Find("7z a -tzip save.zip one.txt two.txt");
        CollectionAssert.AreEqual(new[] { "saveFile", "openFile", "openFile" }, archive.Select(s => s.Field.Kind).ToArray());
        Assert.IsFalse(Find("7z x data.zip").Any(s => s.Field.Kind == "saveFile"));
        Assert.IsFalse(Find("7z a -psecret data.zip @list.txt").Any(s => s.Value.Contains("secret")));
        Assert.IsFalse(Find("rg -i pattern .").Any(s => s.Field.Kind == "openFile"));
        Assert.IsFalse(Find("other /R in.txt /O out.txt").Any(s => s.Field.Kind == "saveFile"));
    }

    [TestMethod]
    public async Task OnlyRipgrepTreatsAnEmptySearchAsANormalOutcome()
    {
        var folder = Directory.CreateTempSubdirectory("fp tools ");
        try
        {
            foreach (var (tool, file, exit, success) in new[]
                     { ("rg", "rg.exe", 1, true), ("rg.exe", "rg.exe", 2, false), ("sort", "rg.exe", 1, false), ("rg", "other.exe", 1, false) })
            {
                var editor = new EditorSession();
                editor.Import(tool + " -e needle");
                string path = Path.Combine(folder.FullName, file);
                File.WriteAllText(path, "");
                var tools = new ToolSelection(Path.Combine(folder.FullName, "selected.json"));
                tools.Select(editor.Tool, path);
                var session = new RunSession(editor, tools, (_, _, _, _) =>
                    Task.FromResult(new RunResult(RunStatus.ExitedWithError, exit, [], false, null)));
                var run = await session.RunAsync();
                Assert.AreEqual(success, run!.Status == RunStatus.Succeeded);
                Assert.AreEqual(exit, run.ExitCode);
                var queue = new JobQueue(editor, session);
                var job = queue.AddCurrent();
                await queue.RunAsync();
                Assert.AreEqual(run.Status, job.Status);
                Assert.AreEqual(!success, job.CanRetry);
            }
        }
        finally { folder.Delete(true); }
    }
}
