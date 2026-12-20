using System.Text.Json;
using Frontpanel.Core;
using Frontpanel.Desktop;
using Frontpanel.Runtime;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Frontpanel.Tests;

[TestClass]
public sealed class JobQueueTests
{
    private readonly DirectoryInfo folder = Directory.CreateTempSubdirectory("fp queue é ");
    private readonly EditorSession editor = new();
    private ToolSelection tools = null!;
    private string Input => Path.Combine(folder.FullName, "clip α.mp4");
    private string Output => Path.Combine(folder.FullName, "clip α-out.mp4");
    private static readonly Dictionary<string, string> Suffix = new() { ["output"] = "-out.mp4" };

    [TestInitialize]
    public void Setup()
    {
        File.WriteAllText(Input, "source");
        editor.LoadExample();
        editor.SetValue("input", Input);
        editor.SetValue("output", Output);
        tools = new ToolSelection(Path.Combine(folder.FullName, "tool.json"));
        tools.Select(editor.Tool, ProcessRunnerTests.ProbePath);
    }

    [TestCleanup]
    public void Cleanup() => folder.Delete(true);

    private JobQueue Create(RunSession.Runner? runner = null) => new(editor, new RunSession(editor, tools, runner));

    [TestMethod]
    public async Task CapturesExactArgumentsAndRunsOnlyPendingJobs()
    {
        var queue = Create();
        var first = queue.AddCurrent();
        var expected = editor.Preview!.Arguments;
        editor.SetValue("quality", "18");
        editor.SetValue("output", Path.Combine(folder.FullName, "other file.mp4"));
        var second = queue.AddCurrent();
        Assert.Throws<FormatException>(() => queue.AddCurrent());
        Assert.IsTrue(first.Pending && second.Pending);
        await queue.RunAsync();
        Assert.AreEqual(RunStatus.Succeeded, first.Status);
        CollectionAssert.AreEqual(expected, JsonSerializer.Deserialize<string[]>(first.Log));
        Assert.AreEqual("18", JsonSerializer.Deserialize<string[]>(second.Log)![5]);
        await queue.RunAsync(_ => Assert.Fail("Completed job was rerun."));
        queue.ClearCompleted();
        Assert.AreEqual(0, queue.Jobs.Count);
    }

    [TestMethod]
    public async Task QueueBoundsLargeLogsWithoutSplittingUnicode()
    {
        editor.Import("ffmpeg --probe-flood");
        var queue = Create();
        var job = queue.AddCurrent();
        await queue.RunAsync();
        Assert.AreEqual(RunStatus.Succeeded, job.Status);
        Assert.IsTrue(job.Truncated);
        Assert.IsTrue(job.Log.Length is > 0 and <= 16_384);
        Assert.IsFalse(char.IsLowSurrogate(job.Log[0]));
        Assert.IsFalse(job.Log.Contains('\uFFFD'));
    }

    [TestMethod]
    public void BatchIsAtomicAndReservesDistinctOutputsAcrossAdds()
    {
        var queue = Create();
        File.WriteAllText(Output, "existing");
        foreach (var invalid in new[] { "", "../escape", @"\other", "name.", "suffix " })
            Assert.Throws<FormatException>(() => queue.AddFiles("input", [Input], folder.FullName,
                new Dictionary<string, string> { ["output"] = invalid }));
        Assert.Throws<FormatException>(() => queue.AddFiles("input", [Input, Input + ".missing"], folder.FullName, Suffix));
        Assert.AreEqual(0, queue.Jobs.Count);
        foreach (var count in new[] { 1, 2, 5, 11 })
        {
            queue.AddFiles("input", Enumerable.Repeat(Input, count).ToArray(), folder.FullName, Suffix);
            var outputs = queue.Jobs.Select(j => j.Value("output")).ToArray();
            Assert.AreEqual(queue.Jobs.Count, outputs.Distinct(StringComparer.OrdinalIgnoreCase).Count());
            Assert.IsTrue(outputs.All(p => !Path.Exists(p) && Path.GetDirectoryName(p) == folder.FullName));
        }
        Assert.AreEqual("clip α-out (2).mp4", Path.GetFileName(queue.Jobs[0].Value("output")));
        Assert.AreEqual("existing", File.ReadAllText(Output));
        Assert.AreEqual(Output, editor.Value("output"));
    }

    [TestMethod]
    public async Task RechecksOutputsAndRetriesWithFreshNameWithoutRepeatingSuccess()
    {
        var calls = new List<string>();
        var queue = Create((_, args, _, _) =>
        {
            calls.Add(args[^1]);
            return Task.FromResult(new RunResult(RunStatus.Succeeded, 0, [], false, null));
        });
        var first = queue.AddFiles("input", [Input, Input], folder.FullName, Suffix);
        File.WriteAllText(Output, "late arrival");
        await queue.RunAsync();
        Assert.AreEqual(RunStatus.FailedToStart, first.Status);
        Assert.AreEqual(1, calls.Count);
        var retry = queue.Retry(first);
        Assert.IsTrue(retry.Pending);
        Assert.AreEqual("clip α-out (3).mp4", Path.GetFileName(retry.Value("output")));
        await queue.RunAsync();
        Assert.AreEqual(2, calls.Distinct().Count());
        Assert.AreEqual(2, calls.Count);
        Assert.AreEqual("late arrival", File.ReadAllText(Output));
    }

    [TestMethod]
    public async Task StopCancelsActiveJobAndLeavesRemainingWorkPending()
    {
        var count = 0;
        var queue = Create(async (_, _, _, cancellation) =>
        {
            if (++count == 1) await Task.Delay(Timeout.Infinite, cancellation);
            return new RunResult(RunStatus.Succeeded, 0, [], false, null);
        });
        var first = queue.AddFiles("input", [Input, Input], folder.FullName, Suffix);
        var run = queue.RunAsync();
        Assert.IsTrue(first.Running);
        Assert.ThrowsExactly<InvalidOperationException>(() => queue.Remove(first));
        await Assert.ThrowsAsync<InvalidOperationException>(() => queue.RunAsync());
        queue.Stop();
        await run.WaitAsync(TimeSpan.FromSeconds(4));
        Assert.AreEqual(RunStatus.Cancelled, first.Status);
        Assert.AreEqual(1, queue.Pending);
        Assert.IsFalse(queue.Running);
        await queue.RunAsync();
        Assert.AreEqual(2, count);
        Assert.AreEqual(RunStatus.Succeeded, queue.Jobs[1].Status);
    }

    [TestMethod]
    public async Task NonzeroExitDoesNotBlockLaterJobsAndToolChangesRequireReview()
    {
        editor.Import("ffmpeg --probe-exit");
        var queue = Create();
        var failed = queue.AddCurrent();
        editor.Import("ffmpeg ok");
        var next = queue.AddCurrent();
        await queue.RunAsync();
        Assert.AreEqual(7, failed.ExitCode);
        Assert.IsTrue(failed.CanRetry);
        Assert.AreEqual(RunStatus.Succeeded, next.Status);
        var retry = queue.Retry(failed);
        var other = Path.Combine(folder.FullName, "other.exe");
        File.WriteAllText(other, "");
        tools.Select(editor.Tool, other);
        await Assert.ThrowsAsync<InvalidOperationException>(() => queue.RunAsync());
        Assert.IsTrue(retry.Pending);
        Assert.IsFalse(queue.Trusted);
    }
}
