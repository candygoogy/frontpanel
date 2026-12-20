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
        var destinations = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var field in editor.Design.Fields)
        {
            fieldId = field.Id;
            var value = editor.Value(field.Id);
            if (field.Kind == "openFile" && !File.Exists(value))
                return $"Select an existing file for {field.Label}.";
            if (field.Kind != "saveFile") continue;
            try
            {
                string path = Path.GetFullPath(value);
                if (Path.GetFileName(path).IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
                    !Directory.Exists(Path.GetDirectoryName(path)) || Path.EndsInDirectorySeparator(path))
                    return $"Choose a valid destination for {field.Label}.";
                if (Path.Exists(path) || !destinations.Add(path))
                    return $"Choose a new, unused output path for {field.Label}.";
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
        using var cancellation = new CancellationTokenSource();
        active = cancellation;
        try { return await runner(Executable!, editor.Preview!.Arguments, progress, cancellation.Token); }
        finally { active = null; }
    }

    public void Stop() => active?.Cancel();
}
