using System.Diagnostics;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Frontpanel.Core;
using Frontpanel.Runtime;

namespace Frontpanel.Desktop;

public sealed partial class RunPanel : UserControl
{
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(100) };
    private readonly Stopwatch clock = new();
    private RunSession runs = null!;
    private JobQueue queue = null!;
    private ToolSelection tools = null!;
    private RunSource editor = null!;
    private int generation;
    private string latest = "";
    private bool following = true;
    private bool copying;
    private static readonly FontFamily Mono = new("Consolas");
    private const int DisplayLimit = 16_384;
    public event Action<bool>? RunningChanged;
    public event Action<string>? InvalidFile;
    public event Action<string, string>? OutputSelected;
    private sealed record FileProblem(Field Field, string Value, string Message);
    private FileProblem? issue;
    private string? suggestion;
    private CancellationTokenSource? search;
    private (Command? Preview, string Message)? blocked;
    public bool IsRunning => runs.IsRunning || queue.Running;
    public string? Executable => runs.Executable;
    private bool standalone;

    public RunPanel()
    {
        InitializeComponent();
        SizeChanged += (_, e) =>
        {
            bool compact = e.NewSize.Width < 720;
            Grid.SetRow(CommandArea, compact ? 1 : 0);
            Grid.SetColumn(CommandArea, compact ? 0 : 1);
            Grid.SetColumnSpan(CommandArea, compact ? 5 : 1);
            CommandArea.Margin = compact ? new Thickness(0, 7, 0, 0) : default;
            CommandScroll.MaxHeight = Resolved.LineHeight * (compact ? 2 : 3);
            Drawer.Height = compact ? 132 : 174;
        };
        FileAction.Click += (_, _) =>
        {
            if (IsRunning || FileAction.Tag is not string id) return;
            if (issue != null && suggestion != null) SuggestOutput(issue, suggestion);
            else InvalidFile?.Invoke(id);
        };
        ChooseTool.Click += (_, _) => SelectTool();
        QueueButton.Click += async (_, _) =>
        {
            if (IsRunning || TopLevel.GetTopLevel(this) is not Window owner) return;
            var dialog = new QueueWindow();
            await dialog.ShowFor(owner, queue, editor, running => RunningChanged?.Invoke(running));
            Refresh();
        };
        RunButton.Click += (_, _) => Start();
        StopButton.Click += (_, _) => Stop();
        ToggleOutput.Click += (_, _) => ShowOutput(!Drawer.IsVisible);
        CopyOutput.Click += (_, _) => CopyLog();
        ClearOutput.Click += (_, _) => ResetOutput(visible: true);
        JumpToEnd.Click += (_, _) => Follow(true);
        OutputScroll.ScrollChanged += (_, e) =>
        {
            if (!Drawer.IsVisible) return;
            if (e.ExtentDelta.Y != 0 || e.ViewportDelta.Y != 0)
            {
                if (following) OutputScroll.ScrollToEnd();
                return;
            }
            if (e.OffsetDelta.Y == 0) return;
            Follow(OutputScroll.Offset.Y >= OutputScroll.ScrollBarMaximum.Y - 1);
        };
        timer.Tick += (_, _) => UpdateTime();
        ResetOutput();
    }

    public void Connect(RunSource session, ToolSelection selection, bool standalone = false)
    {
        this.standalone = standalone;
        editor = session;
        tools = selection;
        runs = new RunSession(session, selection);
        queue = new JobQueue(editor, runs);
        editor.ToolChanged += _ => { ClearIssue(); ResetOutput(); };
    }

    public void Refresh()
    {
        var path = runs.Executable;
        bool missing = tools.Unavailable(editor.Tool);
        ToolAction.Text = path != null ? "Change tool" : standalone || missing ? "Locate tool" : "Choose tool";
        ChooseTool.Classes.Set("primary", path == null && (standalone || missing));
        AutomationProperties.SetName(ChooseTool, ToolAction.Text);
        ToolTip.SetTip(ChooseTool, path ?? "Choose a trusted executable to remember on this PC");
        if (issue != null && (!editor.Design.Fields.Contains(issue.Field) || editor.Value(issue.Field.Id) != issue.Value))
            ClearIssue();
        if (blocked is { } failure && !ReferenceEquals(failure.Preview, editor.Preview)) blocked = null;
        var empty = editor.Preview == null ? editor.Design.Fields.FirstOrDefault(f =>
            (f.Kind is "openFile" or "saveFile") && string.IsNullOrWhiteSpace(editor.Value(f.Id))) : null;
        var field = issue?.Field ?? empty;
        string? command = path != null && editor.Preview is { } preview
            ? CommandLine.Format(new(path, preview.Arguments)) : null;
        int count = editor.Preview?.Arguments.Length ?? 0;
        var guidance = missing ? $"The saved tool is missing. Locate {editor.Design.Tool} again."
            : path == null ? $"Select a trusted copy of {editor.Design.Tool} on this PC."
            : !editor.CanUseDesign ? "Resolve or discard the command draft first."
            : suggestion != null ? "Output already exists. Choose a new name."
            : issue?.Message ?? blocked?.Message ?? (empty == null ? editor.InputError : $"Choose a file for {empty.Label}.");
        bool problem = issue != null || blocked != null || missing;
        Resolved.Classes.Set("failure", problem);
        LogHeading.Text = problem && ClearOutput.IsEnabled ? "Last run" : "Output";
        Resolved.FontFamily = guidance != null || standalone ? FontFamily : Mono;
        Resolved.Text = guidance ?? (!standalone ? command : count == 1 ? "Ready  ·  1 argument" : $"Ready  ·  {count} arguments");
        ToolTip.SetTip(Resolved, issue?.Message ?? guidance ?? command);
        FileAction.IsVisible = field != null && path != null && editor.CanUseDesign && !IsRunning;
        FileAction.Tag = field?.Id;
        if (field != null)
        {
            string name = Path.GetFileName(suggestion) ?? "";
            FileAction.Content = suggestion == null ? "Go to field" : name.Length <= 20 ? $"Use {name}" : $"Use …{name[^17..]}";
            string help = suggestion == null ? $"Go to {field.Label}" : $"Use {suggestion}";
            AutomationProperties.SetName(FileAction, help);
            ToolTip.SetTip(FileAction, help);
        }
        QueueButton.Content = queue.Jobs.Count == 0 ? "Queue" : $"Queue ({queue.Jobs.Count})";
        QueueButton.IsEnabled = !IsRunning;
        RunButton.IsEnabled = path != null && editor.Preview != null && editor.CanUseDesign && !IsRunning;
    }

    private void ClearIssue()
    {
        search?.Cancel();
        issue = null;
        suggestion = null;
        blocked = null;
    }

    private async void SuggestOutput(FileProblem problem, string? accepted = null)
    {
        search?.Cancel();
        using var request = new CancellationTokenSource();
        search = request;
        var preview = editor.Preview;
        var reserved = editor.Design.Fields.Where(f => f.Kind == "saveFile" && f.Id != problem.Field.Id)
            .Select(f => editor.Value(f.Id)).Concat(queue.Jobs.SelectMany(j => j.Outputs)).ToArray();
        try
        {
            string? next = await Task.Run(() =>
            {
                string file = Path.GetFullPath(problem.Value);
                if (!Directory.Exists(Path.GetDirectoryName(file)) || !Path.Exists(file)) return null;
                var used = reserved.Select(Path.GetFullPath).ToHashSet(StringComparer.OrdinalIgnoreCase);
                return JobQueue.Available(file, used, request.Token);
            });
            if (request.IsCancellationRequested || issue != problem || IsRunning) return;
            if (next != null && accepted == next && ReferenceEquals(preview, editor.Preview)
                && IsEffectivelyVisible && TopLevel.GetTopLevel(this) != null)
            {
                ClearIssue();
                OutputSelected?.Invoke(problem.Field.Id, next);
                InvalidFile?.Invoke(problem.Field.Id);
            }
            else suggestion = next;
            Refresh();
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException or ArgumentException or NotSupportedException)
        {
            // Keep the original file error and manual edit available.
        }
        finally { if (search == request) search = null; }
    }

    private async void SelectTool()
    {
        try
        {
            using var file = (await TopLevel.GetTopLevel(this)!.StorageProvider.OpenFilePickerAsync(new()
            {
                Title = $"Choose a trusted executable for {editor.Design.Tool}",
                FileTypeFilter = [new FilePickerFileType("Windows executable") { Patterns = ["*.exe"] }]
            })).FirstOrDefault();
            if (file?.TryGetLocalPath() is not string path) return;
            tools.Select(editor.Tool, path);
            ClearIssue();
            ResetOutput();
            Refresh();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            ResetOutput();
            SetOutcome("Could not select the tool", RunStatus.FailedToStart);
            ShowLog(ex.Message);
            ClearOutput.IsEnabled = true;
            ShowOutput(true);
        }
    }

    private void ShowOutput(bool visible)
    {
        Drawer.IsVisible = visible;
        ToggleOutput.Classes.Set("open", visible);
        Chevron.Data = Geometry.Parse(visible ? "M4 7L9 12L14 7" : "M4 11L9 6L14 11");
        string action = visible ? "Hide output" : "Show output";
        AutomationProperties.SetName(ToggleOutput, action);
        ToolTip.SetTip(ToggleOutput, action);
        if (visible && following) OutputScroll.ScrollToEnd();
    }

    public void ResetOutput(bool visible = false)
    {
        generation++;
        latest = Output.Text = Elapsed.Text = Limit.Text = "";
        Limit.IsVisible = CopyOutput.IsEnabled = ClearOutput.IsEnabled = JumpToEnd.IsVisible = false;
        following = EmptyOutput.IsVisible = true;
        EmptyOutput.Text = "Run a command to see its output here.";
        LogHeading.Text = "Output";
        SetOutcome("No runs yet");
        ShowOutput(visible);
    }

    private void SetOutcome(string text, RunStatus? status = null)
    {
        Outcome.Text = text;
        ToolTip.SetTip(Outcome, text);
        Outcome.Classes.Set("success", status == RunStatus.Succeeded);
        Outcome.Classes.Set("failure", status is RunStatus.FailedToStart or RunStatus.ExitedWithError);
    }

    private async void CopyLog()
    {
        if (copying || string.IsNullOrEmpty(Output.Text)) return;
        copying = true;
        var original = CopyIcon.Data;
        CopyOutput.IsEnabled = false;
        try
        {
            var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
            if (clipboard == null) throw new InvalidOperationException();
            await clipboard.SetTextAsync(Output.Text!);
            CopyIcon.Data = Geometry.Parse("M2 9L7 14L16 4");
        }
        catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException or IOException
            or System.Runtime.InteropServices.ExternalException)
        {
            CopyIcon.Data = Geometry.Parse("M4 4L14 14 M14 4L4 14");
            ToolTip.SetTip(CopyOutput, "Clipboard unavailable. Select the text to copy it.");
        }
        await Task.Delay(1300);
        copying = false;
        CopyIcon.Data = original;
        ToolTip.SetTip(CopyOutput, "Copy displayed output");
        CopyOutput.IsEnabled = !string.IsNullOrEmpty(Output.Text);
    }

    private void Follow(bool enabled)
    {
        if (following == enabled) return;
        following = enabled;
        JumpToEnd.IsVisible = !enabled;
        if (enabled) DisplayLatest();
    }

    private static string Format(OutputChunk chunk) =>
        (chunk.Stream == OutputStream.Stderr ? "[stderr] " : "") + chunk.Text;

    private void ShowLog(string log)
    {
        if (log.Length > DisplayLimit)
        {
            int start = log.Length - DisplayLimit;
            if (char.IsLowSurrogate(log[start])) start++;
            log = log[start..];
            Limit.Text = "Showing the last 16K characters of captured output.";
            Limit.IsVisible = true;
        }
        latest = log;
        if (following) DisplayLatest();
    }

    private void DisplayLatest()
    {
        Output.Text = latest;
        EmptyOutput.IsVisible = latest.Length == 0;
        CopyOutput.IsEnabled = !copying && latest.Length > 0;
        OutputScroll.ScrollToEnd();
    }

    private void UpdateTime() => Elapsed.Text = clock.Elapsed.TotalSeconds < 1
        ? $"{clock.ElapsedMilliseconds} ms" : clock.Elapsed.ToString(@"hh\:mm\:ss\.f");

    public void Stop()
    {
        if (!IsRunning) return;
        if (queue.Running) { queue.Stop(); return; }
        SetOutcome("Stopping…");
        if (standalone) Resolved.Text = "Stopping…";
        StopButton.IsEnabled = false;
        runs.Stop();
    }

    private async void Start()
    {
        if (IsRunning) return;
        ClearIssue();
        int run = 0;
        bool started = false;
        void BeginRun()
        {
            started = true;
            ResetOutput(visible: true);
            Refresh();
            run = generation;
            StopButton.IsEnabled = true;
            StopButton.IsVisible = Busy.IsVisible = true;
            QueueButton.IsEnabled = RunButton.IsVisible = ChooseTool.IsEnabled = false;
            EmptyOutput.Text = "Waiting for output…";
            SetOutcome("Running");
            if (standalone) Resolved.Text = "Running…";
            clock.Restart();
            timer.Start();
            RunningChanged?.Invoke(true);
            FileAction.IsVisible = false;
        }
        try
        {
            var progress = new Progress<OutputChunk>(chunk =>
            {
                if (generation == run) ShowLog(latest + Format(chunk));
            });
            var result = await runs.RunAsync(progress, BeginRun);
            if (result == null) return;
            if (!started)
            {
                if (runs.InvalidField is { } id)
                {
                    var field = editor.Design.Fields.Single(f => f.Id == id);
                    issue = new FileProblem(field, editor.Value(id), result.Error!);
                    if (field.Kind == "saveFile") SuggestOutput(issue);
                    InvalidFile?.Invoke(id);
                }
                else blocked = (editor.Preview, result.Error!);
                Refresh();
                return;
            }
            generation++;
            // A short-lived process may finish before the UI dispatcher delivers its progress.
            var log = string.Concat(result.Output.Select(Format));
            ShowLog(result.Error == null ? log : log.Length == 0 ? result.Error : log + Environment.NewLine + result.Error);
            SetOutcome(result.Status switch
            {
                RunStatus.Succeeded when result.ExitCode == 1 => "No matches · Exit 1",
                RunStatus.Succeeded => "Succeeded · Exit 0",
                RunStatus.Cancelled => "Cancelled",
                RunStatus.FailedToStart => "Could not start",
                _ => $"Failed · Exit {result.ExitCode}"
            }, result.Status);
            EmptyOutput.Text = result is { Status: RunStatus.Succeeded, ExitCode: 1 } ? "No matches." : "No console output.";
            if (result.Truncated)
            {
                Limit.Text = result.Error == null ? "Capture stopped at 1 MiB. Showing the end of the captured text." : "Output incomplete.";
                Limit.IsVisible = true;
            }
            if (result.Status != RunStatus.Succeeded) ShowOutput(true);
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException)
        {
            EmptyOutput.Text = "No console output.";
            SetOutcome("Run failed", RunStatus.FailedToStart);
            ShowLog(ex.Message);
            ShowOutput(true);
        }
        finally
        {
            if (started)
            {
                clock.Stop();
                timer.Stop();
                UpdateTime();
                ClearOutput.IsEnabled = true;
                Busy.IsVisible = StopButton.IsVisible = false;
                RunButton.IsVisible = ChooseTool.IsEnabled = true;
                Refresh();
                RunningChanged?.Invoke(false);
            }
        }
    }
}
