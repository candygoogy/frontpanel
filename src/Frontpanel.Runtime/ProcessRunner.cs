using System.ComponentModel;
using System.Diagnostics;

namespace Frontpanel.Runtime;

public enum RunStatus { Succeeded, FailedToStart, ExitedWithError, Cancelled }
public enum OutputStream { Stdout, Stderr }
public sealed record OutputChunk(OutputStream Stream, string Text);
public sealed record RunResult(RunStatus Status, int? ExitCode, IReadOnlyList<OutputChunk> Output,
    bool Truncated, string? Error);

public static class ProcessRunner
{
    public static async Task<RunResult> RunAsync(string executablePath, string[] arguments,
        IProgress<OutputChunk>? output, CancellationToken cancellation)
    {
        static RunResult Failed(string reason) => new(RunStatus.FailedToStart, null, [], false, reason);

        if (cancellation.IsCancellationRequested)
            return new(RunStatus.Cancelled, null, [], false, null);
        if (!Path.IsPathFullyQualified(executablePath) || executablePath.Contains('\0') ||
            (OperatingSystem.IsWindows() && (executablePath.Contains('"') ||
             !executablePath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))))
            return Failed("Select an absolute path to a native executable.");

        var start = new ProcessStartInfo(executablePath)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        foreach (var argument in arguments)
        {
            if (argument is null || argument.Contains('\0'))
                return Failed("Arguments cannot be null or contain a NUL character.");
            start.ArgumentList.Add(argument);
        }

        using var process = new Process { StartInfo = start };
        try
        {
            if (!process.Start())
                return Failed("The executable did not start.");
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException or ArgumentException)
        {
            return Failed(ex.Message);
        }

        process.StandardInput.Close();
        using var stdout = process.StandardOutput;
        using var stderr = process.StandardError;
        using var stopReading = new CancellationTokenSource();
        var buffer = new OutputBuffer();
        var drains = Task.WhenAll(
            buffer.DrainAsync(stdout.BaseStream, OutputStream.Stdout, stopReading.Token),
            buffer.DrainAsync(stderr.BaseStream, OutputStream.Stderr, stopReading.Token));
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(50));
        var updates = buffer.PublishAsync(timer, output);
        bool cancelled = false;
        var errors = new List<string>();
        try
        {
            await process.WaitForExitAsync(cancellation).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            cancelled = true;
            try
            {
                if (!process.HasExited)
                    process.Kill(entireProcessTree: true);
            }
            catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or AggregateException)
            {
                errors.Add($"Could not stop the process tree: {ex.Message}");
            }
            try
            {
                await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(4)).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                errors.Add("The process may still be running.");
            }
        }

        // A descendant can inherit the pipe handles and outlive the selected program.
        try
        {
            await drains.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            errors.Add("Output remained open after shutdown. A child process may still be running.");
            stopReading.Cancel();
        }
        catch (IOException ex)
        {
            errors.Add($"Could not read all output: {ex.Message}");
        }

        timer.Dispose();
        await updates.ConfigureAwait(false);
        int? code = process.HasExited ? process.ExitCode : null;
        var status = cancelled ? RunStatus.Cancelled :
            code == 0 && errors.Count == 0 ? RunStatus.Succeeded : RunStatus.ExitedWithError;
        return new(status, code, buffer.Chunks, buffer.Truncated || errors.Count > 0,
            errors.Count == 0 ? null : string.Join(Environment.NewLine, errors));
    }
}
