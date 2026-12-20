using System.Diagnostics;
using Avalonia.Controls;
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
    private ToolSelection tools = null!;
    private RunSource editor = null!;
    private int generation;
    private const int DisplayLimit = 16_384;
    public event Action<bool>? RunningChanged;
    public bool IsRunning => runs.IsRunning;

    public RunPanel()
    {
        InitializeComponent();
        ChooseTool.Click += (_, _) => SelectTool();
        RunButton.Click += (_, _) => Start();
        StopButton.Click += (_, _) => Stop();
        ToggleOutput.Click += (_, _) => ShowOutput(!Drawer.IsVisible);
        timer.Tick += (_, _) => UpdateTime();
    }

    public void Connect(RunSource session, ToolSelection selection)
    {
        editor = session;
        tools = selection;
        runs = new RunSession(session, selection);
        editor.ToolChanged += _ => ResetOutput();
    }

    public void Refresh()
    {
        var path = runs.Executable;
        ChooseTool.Content = path == null ? "Choose tool" : "Change tool";
        Resolved.Text = path == null ? $"Select a trusted executable for {editor.Design.Tool}."
            : editor.Preview is { } preview ? CommandLine.Format(new(path, preview.Arguments)) : path;
        ToolTip.SetTip(Resolved, Resolved.Text);
        RunButton.IsEnabled = path != null && editor.Preview != null && editor.CanUseDesign && !IsRunning;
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
            ResetOutput();
            Refresh();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            ResetOutput();
            Outcome.Text = "Could not select the tool";
            Output.Text = ex.Message;
            ShowOutput(true);
        }
    }

    private void ShowOutput(bool visible)
    {
        Drawer.IsVisible = visible;
        ToggleOutput.Content = visible ? "Hide output" : "Output";
    }

    public void ResetOutput()
    {
        generation++;
        Output.Text = Elapsed.Text = Limit.Text = "";
        Outcome.Text = "No runs yet";
        ShowOutput(false);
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
            Limit.Text = "Showing latest output";
        }
        Output.Text = log;
        OutputScroll.ScrollToEnd();
    }

    private void UpdateTime() => Elapsed.Text = clock.Elapsed.TotalSeconds < 1
        ? $"{clock.ElapsedMilliseconds} ms" : clock.Elapsed.ToString(@"hh\:mm\:ss\.f");

    public void Stop()
    {
        if (!IsRunning) return;
        Outcome.Text = "Stopping…";
        StopButton.IsEnabled = false;
        runs.Stop();
    }

    private async void Start()
    {
        if (IsRunning) return;
        ResetOutput();
        int run = generation;
        ShowOutput(true);
        StopButton.IsEnabled = true;
        StopButton.IsVisible = Busy.IsVisible = true;
        RunButton.IsVisible = ChooseTool.IsEnabled = false;
        Outcome.Text = "Running";
        clock.Restart();
        timer.Start();
        RunningChanged?.Invoke(true);
        try
        {
            var progress = new Progress<OutputChunk>(chunk =>
            {
                if (generation == run) ShowLog(Output.Text + Format(chunk));
            });
            var result = await runs.RunAsync(progress);
            if (result == null) return;
            generation++;
            // A short-lived process may finish before the UI dispatcher delivers its progress.
            var log = string.Concat(result.Output.Select(Format));
            ShowLog(result.Error == null ? log : log + Environment.NewLine + result.Error);
            Outcome.Text = result.Status switch
            {
                RunStatus.Succeeded => "Succeeded · Exit 0",
                RunStatus.Cancelled => "Cancelled",
                RunStatus.FailedToStart => "Could not start",
                _ => $"Failed · Exit {result.ExitCode}"
            };
            if (result.Truncated) Limit.Text = result.Error == null ? "Truncated at 1 MiB · Showing tail" : "Output incomplete";
            if (result.Status != RunStatus.Succeeded) ShowOutput(true);
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException)
        {
            Outcome.Text = "Run failed";
            Output.Text = ex.Message;
        }
        finally
        {
            clock.Stop();
            timer.Stop();
            UpdateTime();
            Busy.IsVisible = StopButton.IsVisible = false;
            RunButton.IsVisible = ChooseTool.IsEnabled = true;
            Refresh();
            RunningChanged?.Invoke(false);
        }
    }
}
