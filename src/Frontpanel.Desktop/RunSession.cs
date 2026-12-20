using Frontpanel.Core;
using Frontpanel.Runtime;

namespace Frontpanel.Desktop;

public abstract class RunSource
{
    public abstract Project Design { get; }
    public virtual string Tool => Design.Tool;
    public virtual bool CanUseDesign => true;
    public abstract string Value(string id);
    public Command? Preview { get; protected set; }
    public string? InputError { get; protected set; }
    public event Action<string>? ToolChanged;

    protected void ChangingTool(string next)
    {
        if (Tool != next) ToolChanged?.Invoke(Tool);
    }
}

public sealed class RunSession
{
    public delegate Task<RunResult> Runner(string path, string[] arguments, IProgress<OutputChunk>? progress,
        CancellationToken cancellation);

    private readonly RunSource editor;
    private readonly ToolSelection tools;
    private readonly Runner runner;
    private CancellationTokenSource? active;

    public RunSession(RunSource editor, ToolSelection tools, Runner? runner = null)
    {
        this.editor = editor;
        this.tools = tools;
        this.runner = runner ?? ProcessRunner.RunAsync;
        editor.ToolChanged += tools.Forget;
    }

    public bool IsRunning => active != null;
    public string? Executable => tools.Resolve(editor.Tool);
    public string? InvalidField { get; private set; }

    public string? ValidationError() => ValidationError(out _);

    private string? ValidationError(out string? fieldId)
    {
        fieldId = null;
        if (!editor.CanUseDesign) return "Resolve or discard the command draft first.";
        if (editor.Preview == null) return editor.InputError ?? "Complete the form first.";
        if (!File.Exists(Executable)) return "Choose a trusted executable before running.";
        return CheckFiles(editor, out fieldId);
    }

    internal static string? CheckFiles(RunSource source, out string? fieldId)
    {
        var destinations = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var field in source.Design.Fields)
        {
            fieldId = field.Id;
            var value = source.Value(field.Id);
            if (field.Kind == "openFile" && !File.Exists(value))
                return $"Select an existing file for {field.Label}.";
            if (field.Kind != "saveFile") continue;
            try
            {
                string path = Path.GetFullPath(value);
                if (Path.GetFileName(path).IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
                    !Directory.Exists(Path.GetDirectoryName(path)) || Path.EndsInDirectorySeparator(path))
                    return $"Choose a valid destination for {field.Label}.";
                if (Path.Exists(path)) return $"The output already exists. Choose a new name for {path}.";
                if (!destinations.Add(path)) return $"Choose a different output path for {field.Label}.";
            }
            catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException)
            {
                return $"Invalid output path for {field.Label}.";
            }
        }
        fieldId = null;
        return null;
    }

    public async Task<RunResult?> RunAsync(IProgress<OutputChunk>? progress = null)
    {
        if (IsRunning) return null;
        var problem = ValidationError(out var fieldId);
        InvalidField = fieldId;
        if (problem != null)
            return new RunResult(RunStatus.FailedToStart, null, [], false, problem);
        return await ExecuteAsync(Executable!, editor.Preview!.Arguments, progress);
    }

    internal async Task<RunResult> RunJobAsync(QueueJob job, IProgress<OutputChunk>? progress)
    {
        if (IsRunning) throw new InvalidOperationException("Another job is running.");
        string? error = editor.Tool != job.Tool || Executable != job.Executable || !File.Exists(job.Executable)
            ? "The selected executable changed or is missing. Restore the original selection before retrying."
            : CheckFiles(job, out _);
        if (error != null) return new(RunStatus.FailedToStart, null, [], false, error);
        return await ExecuteAsync(job.Executable, job.Preview!.Arguments, progress);
    }

    private async Task<RunResult> ExecuteAsync(string path, string[] arguments, IProgress<OutputChunk>? progress)
    {
        using var cancellation = new CancellationTokenSource();
        active = cancellation;
        try { return await runner(path, arguments, progress, cancellation.Token); }
        finally { active = null; }
    }

    public void Stop() => active?.Cancel();
}
