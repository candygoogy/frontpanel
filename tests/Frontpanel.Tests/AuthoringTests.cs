using System.Text.Json;
using Frontpanel.Core;
using Frontpanel.Desktop;
using Frontpanel.Runtime;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Frontpanel.Tests;

[TestClass]
public sealed class AuthoringTests
{
    private readonly string folder = Directory.CreateTempSubdirectory("frontpanel-").FullName;
    private string DesignPath => Path.Combine(folder, "demo.frontpanel.json");
    private string Input => Path.Combine(folder, "caffè input.mp4");
    private string Output => Path.Combine(folder, "output.mp4");
    private string Settings => Path.Combine(folder, "trusted.json");

    [TestCleanup]
    public void Cleanup() => Directory.Delete(folder, recursive: true);

    [TestMethod]
    public async Task OnlyRunStartsTool()
    {
        int starts = 0;
        var editor = new EditorSession();
        editor.LoadExample();
        var tools = new ToolSelection(Settings);
        var runs = new RunSession(editor, tools, async (path, args, progress, stop) =>
        {
            starts++;
            Assert.AreEqual(ProcessRunnerTests.ProbePath, path);
            CollectionAssert.AreEqual(editor.Preview!.Arguments, args);
            await Task.Delay(Timeout.Infinite, stop).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            return new RunResult(RunStatus.Cancelled, null, [], false, null);
        });
        tools.Select(editor.Tool, ProcessRunnerTests.ProbePath);
        Assert.AreEqual(ProcessRunnerTests.ProbePath, new ToolSelection(Settings).Resolve(editor.Tool));
        File.WriteAllText(Input, "");
        editor.SetFile("input", Input);
        editor.SetValue("output", Output);
        editor.SetAppearance("Demo", "terminal", "dark");
        await ProjectStore.SaveAsync(DesignPath, editor.Design);
        editor.Open(await ProjectStore.OpenAsync(DesignPath));
        Assert.AreEqual("", editor.Value("input"));
        Assert.IsNull(editor.Preview);
        editor.SetFile("input", Input);
        editor.SetValue("output", Output);
        Assert.IsNotNull(editor.Preview);
        Assert.AreEqual(0, starts);
        var running = runs.RunAsync();
        Assert.IsTrue(runs.IsRunning);
        Assert.IsNull(await runs.RunAsync());
        Assert.AreEqual(1, starts);
        runs.Stop();
        Assert.AreEqual(RunStatus.Cancelled, (await running)!.Status);
        Assert.IsFalse(runs.IsRunning);
        editor.Import("something-else test");
        Assert.IsNull(tools.Resolve(editor.Tool));
        editor.Undo();
        Assert.IsNull(tools.Resolve(editor.Tool));
        Assert.AreEqual(1, starts);
    }

    [TestMethod]
    public async Task SaveAndReopenPreservesLayout()
    {
        var editor = new EditorSession();
        editor.LoadExample();
        editor.Move("speed", 0, 0);
        editor.SetAppearance("Video {é}", "audio", "dark");
        editor.SetValue("quality", "28");
        editor.SetValue("input", Input);
        editor.SetValue("output", Output);
        var original = editor.Design;
        await ProjectStore.SaveAsync(DesignPath, original);
        string good = await File.ReadAllTextAsync(DesignPath);
        Assert.AreEqual(ProjectJson.Write(original), good);
        Assert.IsFalse(good.Contains("input.mp4"));
        await Assert.ThrowsExactlyAsync<ProjectValidationException>(() =>
            ProjectStore.SaveAsync(DesignPath, original with { Version = 2 }));
        if (OperatingSystem.IsWindows())
        {
            using var locked = File.Open(DesignPath, FileMode.Open, FileAccess.Read, FileShare.Read);
            try
            {
                await ProjectStore.SaveAsync(DesignPath, original with { Name = "Locked" });
                Assert.Fail("Replaced a locked project.");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        Assert.AreEqual(good, await File.ReadAllTextAsync(DesignPath));
        Assert.AreEqual(1, Directory.GetFiles(folder).Length);
        var bad = Path.Combine(folder, "broken.json");
        await File.WriteAllTextAsync(bad, "{}");
        await Assert.ThrowsAsync<FormatException>(async () => editor.Open(await ProjectStore.OpenAsync(bad)));
        Assert.AreSame(original, editor.Design);
        editor.Open(await ProjectStore.OpenAsync(DesignPath));
        Assert.AreEqual(good, ProjectJson.Write(editor.Design));
        Assert.AreEqual("23", editor.Value("quality"));
        var tools = new ToolSelection(Settings);
        tools.Select(editor.Tool, ProcessRunnerTests.ProbePath);
        var runs = new RunSession(editor, tools);
        editor.SetValue("input", Input);
        editor.SetValue("output", Output);
        Assert.IsNotNull(runs.ValidationError());
        Assert.AreEqual(RunStatus.FailedToStart, (await runs.RunAsync())!.Status);
        Assert.AreEqual("input", runs.InvalidField);
        File.WriteAllText(Input, "");
        File.WriteAllText(Output, "keep");
        Assert.IsNotNull(runs.ValidationError());
        Assert.AreEqual(RunStatus.FailedToStart, (await runs.RunAsync())!.Status);
        Assert.AreEqual("output", runs.InvalidField);
        Assert.AreEqual("keep", await File.ReadAllTextAsync(Output));
        editor.SetValue("output", Output + ".new");
        editor.SetValue("quality", "28");
        var result = await runs.RunAsync();
        Assert.IsNull(runs.InvalidField);
        Assert.AreEqual(RunStatus.Succeeded, result!.Status, result.Error);
        var received = JsonSerializer.Deserialize<string[]>(string.Concat(result.Output.Select(c => c.Text)));
        CollectionAssert.AreEqual(new[] { "-i", Input, "-c:v", "libx264", "-crf", "28", "-preset", "medium", Output + ".new" }, received);
    }

    [TestMethod]
    public async Task RepeatedFieldsAndGroupedFlagsRoundTrip()
    {
        var editor = new EditorSession();
        var tags = ProjectJson.Read(ProjectTests.Tags);
        foreach (var theme in new[] { "system", "light", "dark" })
        foreach (var title in new[] { "A", "B λ", "{Binding}", "動画" })
        {
            var design = tags with { Name = title, Theme = theme };
            await ProjectStore.SaveAsync(DesignPath, design);
            editor.Open(await ProjectStore.OpenAsync(DesignPath));
            editor.SetValue("tag", "B");
            editor.SetValue("fast", "true");
            CollectionAssert.AreEqual(new[] { "--tag", "B", "--tag", "B", "--mode", "fast" },
                editor.Preview!.Arguments);
            Assert.AreEqual(ProjectJson.Write(design), ProjectJson.Write(editor.Design));
        }
    }
}
