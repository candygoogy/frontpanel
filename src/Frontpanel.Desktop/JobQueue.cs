using System.Diagnostics;
using Frontpanel.Core;
using Frontpanel.Runtime;

namespace Frontpanel.Desktop;

internal sealed class QueueJob : RunSource, IProgress<OutputChunk>
{
    private readonly Dictionary<string, string> values;
    private readonly Stopwatch clock = new();
    public override Project Design { get; }
    public override string Tool { get; }
    public string Executable { get; }
    public string Title { get; }
    public string? InputId { get; }
    public override string Value(string id) => values[id];
    public string CommandText => CommandLine.Format(new(Executable, Preview!.Arguments));
    public IEnumerable<string> Outputs => Design.Fields.Where(f => f.Kind == "saveFile").Select(f => Value(f.Id));
    public TimeSpan Elapsed => clock.Elapsed;
    public bool Running => clock.IsRunning;
    public RunStatus? Status { get; private set; }
    public int? ExitCode { get; private set; }
    public bool Pending => !Running && Status == null;
    public bool CanRetry => Status is RunStatus.Cancelled or RunStatus.FailedToStart or RunStatus.ExitedWithError;
    private volatile string log = "";
    public string Log => log;
    public bool Truncated { get; private set; }

    public QueueJob(RunSource source, string executable, Dictionary<string, string> settings, string? input = null)
    {
        Design = source.Design;
        Tool = source.Tool;
        Executable = executable;
        values = settings;
        Preview = ArgumentBuilder.Build(Design, values);
        input ??= Design.Fields.FirstOrDefault(f => f.Kind == "openFile")?.Id;
        InputId = input;
        Title = input == null ? Design.Name : Path.GetFileName(Value(input));
    }

    private void Append(string text)
    {
        const int limit = 16_384;
        string combined = log + text;
        int offset = combined.Length - limit;
        if (offset > 0)
        {
            Truncated = true;
            if (char.IsLowSurrogate(combined[offset])) offset++;
            combined = combined[offset..];
        }
        log = combined;
    }

    private void Append(OutputChunk chunk) => Append(
        chunk.Stream == OutputStream.Stderr ? "[stderr] " + chunk.Text : chunk.Text);

    // The runner publishes serially on a worker thread and drains both streams before returning.
    void IProgress<OutputChunk>.Report(OutputChunk chunk) => Append(chunk);

    public async Task ExecuteAsync(RunSession session)
    {
        clock.Start();
        try
        {
            var result = await session.RunJobAsync(this, this);
            Status = result.Status;
            ExitCode = result.ExitCode;
            if (log.Length == 0)
                foreach (var chunk in result.Output) Append(chunk);
            Truncated |= result.Truncated;
            if (result.Error != null) Append((Log.Length == 0 ? "" : Environment.NewLine) + result.Error);
        }
        catch (OperationCanceledException) { Status = RunStatus.Cancelled; }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException)
        {
            Status = RunStatus.FailedToStart;
            Append(ex.Message);
        }
        finally { clock.Stop(); }
    }
}

internal sealed class JobQueue(RunSource source, RunSession session)
{
    private readonly List<QueueJob> jobs = [];
    public IReadOnlyList<QueueJob> Jobs => jobs;
    public bool Running { get; private set; }
    public bool Stopping { get; private set; }
    public int Pending => jobs.Count(j => j.Pending);
    public bool Trusted => session.Executable is { } path && File.Exists(path) &&
        jobs.Where(j => j.Pending).All(j => j.Tool == source.Tool && j.Executable == path);

    private void RequireIdle()
    {
        if (Running || session.IsRunning) throw new InvalidOperationException("Stop the queue before changing it.");
    }

    private string CaptureExecutable()
    {
        RequireIdle();
        if (!source.CanUseDesign) throw new FormatException("Resolve the command draft first.");
        if (!Trusted) throw new FormatException("Choose the original trusted executable for all pending jobs.");
        return session.Executable!;
    }

    private static HashSet<string> Outputs(IEnumerable<QueueJob> entries) =>
        entries.SelectMany(j => j.Outputs).Select(Path.GetFullPath).ToHashSet(StringComparer.OrdinalIgnoreCase);

    private static void Check(QueueJob job)
    {
        if (RunSession.CheckFiles(job, job.Executable, out _) is { } error) throw new FormatException(error);
    }

    public QueueJob AddCurrent()
    {
        var path = CaptureExecutable();
        var job = new QueueJob(source, path, source.Design.Fields.ToDictionary(f => f.Id, f => source.Value(f.Id)));
        Check(job);
        var used = Outputs(jobs);
        if (job.Outputs.Any(file => used.Contains(Path.GetFullPath(file))))
            throw new FormatException("An output is already in the queue. Choose another destination.");
        jobs.Add(job);
        return job;
    }

    internal static string Available(string file, HashSet<string> used, CancellationToken cancellation = default)
    {
        var path = Path.GetFullPath(file);
        var stem = Path.GetFileNameWithoutExtension(path);
        var extension = Path.GetExtension(path);
        var folder = Path.GetDirectoryName(path)!;
        string candidate = path;
        for (int n = 2; Path.Exists(candidate) || !used.Add(candidate); n++)
        {
            cancellation.ThrowIfCancellationRequested();
            candidate = Path.Combine(folder, $"{stem} ({n}){extension}");
        }
        return candidate;
    }

    public QueueJob AddFiles(string input, IReadOnlyList<string> files, string folder,
        IReadOnlyDictionary<string, string> suffixes)
    {
        string path = CaptureExecutable();
        if (files.Count == 0) throw new FormatException("Choose at least one input file.");
        if (!source.Design.Fields.Any(f => f.Id == input && f.Kind == "openFile") ||
            !source.Design.Arguments.OfType<Argument.Reference>().Any(r => r.Field == input))
            throw new FormatException("Choose an input file used in the command.");
        var outputs = source.Design.Fields.Where(f => f.Kind == "saveFile").ToArray();
        if (outputs.Length > 0 && (!Path.IsPathFullyQualified(folder) || !Directory.Exists(folder)))
            throw new FormatException("Choose an existing output folder.");
        foreach (var field in outputs)
        {
            if (!suffixes.TryGetValue(field.Id, out var suffix) || string.IsNullOrWhiteSpace(suffix) ||
                suffix.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || suffix.EndsWith('.') || suffix.EndsWith(' '))
                throw new FormatException($"Enter a filename suffix for {field.Label}, including the extension.");
        }

        // Stage every row first. Invalid settings or one missing source must leave the queue untouched.
        var staged = new List<QueueJob>();
        var used = Outputs(jobs);
        foreach (var file in files)
        {
            var settings = source.Design.Fields.ToDictionary(f => f.Id, f => source.Value(f.Id));
            settings[input] = file;
            foreach (var field in outputs)
            {
                string name = Path.GetFileNameWithoutExtension(file) + suffixes[field.Id];
                settings[field.Id] = Available(Path.Combine(folder, name), used);
            }
            var job = new QueueJob(source, path, settings, input);
            Check(job);
            staged.Add(job);
        }
        jobs.AddRange(staged);
        return staged[0];
    }

    public QueueJob Retry(QueueJob job)
    {
        RequireIdle();
        if (!jobs.Contains(job) || !job.CanRetry) throw new InvalidOperationException("Choose a failed or stopped job.");
        var used = Outputs(jobs.Where(j => j != job));
        var settings = job.Design.Fields.ToDictionary(f => f.Id, f => f.Kind == "saveFile"
            ? Available(job.Value(f.Id), used) : job.Value(f.Id));
        var retry = new QueueJob(job, job.Executable, settings, job.InputId);
        Check(retry);
        jobs[jobs.IndexOf(job)] = retry;
        return retry;
    }

    public void Remove(QueueJob job)
    {
        RequireIdle();
        jobs.Remove(job);
    }

    public void ClearCompleted()
    {
        RequireIdle();
        jobs.RemoveAll(j => j.Status == RunStatus.Succeeded);
    }

    public async Task RunAsync(Action<QueueJob>? changed = null)
    {
        RequireIdle();
        if (!Trusted) throw new InvalidOperationException("Restore the selected tool before running the queue.");
        Running = true;
        try
        {
            foreach (var job in jobs)
            {
                if (Stopping) break;
                if (!job.Pending) continue;
                var task = job.ExecuteAsync(session);
                changed?.Invoke(job);
                await task;
                changed?.Invoke(job);
            }
        }
        finally { Running = Stopping = false; }
    }

    public void Stop()
    {
        if (!Running) return;
        Stopping = true;
        session.Stop();
    }
}
