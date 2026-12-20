using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Frontpanel.Runtime;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Frontpanel.Tests;

[TestClass]
public sealed class ProcessRunnerTests
{
    internal static string ProbePath => Path.Combine(AppContext.BaseDirectory,
        OperatingSystem.IsWindows() ? "ArgProbe.exe" : "ArgProbe");

    [TestMethod]
    public async Task ReceivesExactArguments()
    {
        string[] values = ["", @"a b\", "a\"b", "caffè", "--tag", "-2", "--tag", "a&b", "@file", "x|y"];
        var result = await RunProbe(values);
        Assert.AreEqual(RunStatus.Succeeded, result.Status, result.Error);
        Assert.AreEqual(0, result.ExitCode);
        Assert.IsFalse(result.Truncated);
        var json = string.Concat(result.Output.Select(c => c.Text));
        Assert.AreEqual(JsonSerializer.Serialize(values), json.TrimEnd());
    }

    [TestMethod]
    public async Task ClosesInput()
    {
        var result = await RunProbe(["--probe-stdin"]);
        Assert.AreEqual(RunStatus.Succeeded, result.Status, result.Error);
    }

    [TestMethod]
    public async Task DrainsBothStreams()
    {
        var reports = new List<OutputChunk>();
        var result = await RunProbe(["--probe-flood"], new ProgressSink(reports.Add));
        Assert.AreEqual(RunStatus.Succeeded, result.Status, result.Error);
        Assert.IsTrue(result.Truncated);
        Assert.IsTrue(result.Output.Any(c => c.Stream == OutputStream.Stdout && c.Text.Contains("📺")));
        Assert.IsTrue(result.Output.Any(c => c.Stream == OutputStream.Stderr && c.Text.Contains('é')));
        Assert.IsFalse(result.Output.Any(c => c.Text.Contains('\uFFFD')));
        const int limit = 1_048_576;
        int retained = result.Output.Sum(c => Encoding.UTF8.GetByteCount(c.Text));
        Assert.IsTrue(retained is > limit - 4 and <= limit);
        Assert.IsTrue(result.Output.SequenceEqual(reports));
    }

    [TestMethod]
    public async Task TruncationDoesNotSplitUnicode()
    {
        var result = await RunProbe(["--probe-boundary"]);
        Assert.AreEqual(RunStatus.Succeeded, result.Status, result.Error);
        Assert.IsTrue(result.Truncated);
        var text = string.Concat(result.Output.Select(c => c.Text));
        Assert.AreEqual(1_048_575, text.Length);
        Assert.IsTrue(text.AsSpan().IndexOfAnyExcept('a') < 0);
    }

    [TestMethod]
    public async Task CancelStopsOwnedChild()
    {
        using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var started = new ChildStarted();
        var run = ProcessRunner.RunAsync(ProbePath, ["--probe-parent"], started, cancel.Token);
        using var child = await started.WaitAsync();
        try
        {
            Assert.IsFalse(child.HasExited);
            cancel.Cancel();
            var result = await run.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.AreEqual(RunStatus.Cancelled, result.Status);
            Assert.IsNull(result.Error);
            Assert.IsTrue(child.HasExited);
        }
        finally
        {
            await StopFixtureAsync(child);
        }
    }

    [TestMethod]
    public async Task InheritedPipesCannotHoldRunOpenAfterParentExits()
    {
        var started = new ChildStarted();
        var run = RunProbe(["--probe-orphan"], started);
        using var child = await started.WaitAsync();
        try
        {
            var result = await run;
            Assert.AreEqual(0, result.ExitCode);
            Assert.AreEqual(RunStatus.ExitedWithError, result.Status);
            Assert.IsTrue(result.Truncated);
            Assert.IsNotNull(result.Error);
        }
        finally
        {
            await StopFixtureAsync(child);
        }
    }

    [TestMethod]
    public async Task ReportsLaunchFailure()
    {
        foreach (var path in new[] { ProbePath + ".missing.exe", Path.GetFileName(ProbePath), ProbePath + ".cmd" })
        {
            var failure = await ProcessRunner.RunAsync(path, [], null, CancellationToken.None);
            Assert.AreEqual(RunStatus.FailedToStart, failure.Status);
            Assert.IsNull(failure.ExitCode);
            Assert.IsNotNull(failure.Error);
        }

        var invalid = await RunProbe(["a\0b"]);
        Assert.AreEqual(RunStatus.FailedToStart, invalid.Status);
        var nonzero = await RunProbe(["--probe-exit"]);
        Assert.AreEqual(RunStatus.ExitedWithError, nonzero.Status);
        Assert.AreEqual(7, nonzero.ExitCode);
    }

    [TestMethod]
    public async Task PreCancelledDoesNotStart()
    {
        var result = await ProcessRunner.RunAsync(ProbePath, ["--probe-exit"], null, new CancellationToken(true));
        Assert.AreEqual(RunStatus.Cancelled, result.Status);
        Assert.IsNull(result.ExitCode);
    }

    private static async Task<RunResult> RunProbe(string[] args, IProgress<OutputChunk>? progress = null)
    {
        using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        return await ProcessRunner.RunAsync(ProbePath, args, progress, cancel.Token)
            .WaitAsync(TimeSpan.FromSeconds(10));
    }

    private static async Task StopFixtureAsync(Process child)
    {
        if (!child.HasExited)
            child.Kill();
        await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(3));
    }

    private sealed class ProgressSink(Action<OutputChunk> report) : IProgress<OutputChunk>
    {
        public void Report(OutputChunk value) => report(value);
    }

    private sealed class ChildStarted : IProgress<OutputChunk>
    {
        private readonly TaskCompletionSource<int> id = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly StringBuilder text = new();

        public void Report(OutputChunk value)
        {
            if (value.Stream != OutputStream.Stdout)
                return;
            var line = text.Append(value.Text).ToString();
            if (line.EndsWith('\n') && int.TryParse(line, out int pid))
                id.TrySetResult(pid);
        }

        public async Task<Process> WaitAsync() =>
            Process.GetProcessById(await id.Task.WaitAsync(TimeSpan.FromSeconds(5)));
    }
}
