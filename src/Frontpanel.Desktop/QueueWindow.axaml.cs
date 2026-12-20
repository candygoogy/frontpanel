using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Frontpanel.Core;
using Frontpanel.Runtime;

namespace Frontpanel.Desktop;

public sealed partial class QueueWindow : Window
{
    private sealed record Row(Button Button, TextBlock State, TextBlock Duration);
    private readonly Dictionary<QueueJob, Row> rows = new();
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(200) };
    private JobQueue queue = null!;
    private RunSource source = null!;
    private QueueJob? selected;
    private QueueJob? current;
    private Field[] inputs = [];
    internal Func<Task<string[]>> PickInputs { get; set; }

    public QueueWindow()
    {
        InitializeComponent();
        PickInputs = ChooseInputs;
        CommandView.Click += (_, _) => ShowTranscript(false);
        OutputView.Click += (_, _) => ShowTranscript(true);
        AddCurrent.Click += (_, _) => Change(() => queue.AddCurrent());
        AddFiles.Click += async (_, _) => await Batch();
        RemoveJob.Click += (_, _) => Change(() =>
        {
            queue.Remove(selected!);
            return queue.Jobs.LastOrDefault();
        });
        ClearDone.Click += (_, _) => Change(() =>
        {
            queue.ClearCompleted();
            return selected?.Status == RunStatus.Succeeded ? queue.Jobs.LastOrDefault() : selected;
        });
        Retry.Click += (_, _) => Change(() => queue.Retry(selected!), retry: true);
        StopQueue.Click += (_, _) => Stop();
        Dismiss.Click += (_, _) => Close();
        KeyDown += (_, e) => { if (e.Key == Key.Escape && !queue.Running) Close(); };
        Closing += (_, e) =>
        {
            if (!queue.Running) return;
            e.Cancel = true;
            Stop();
        };
        timer.Tick += (_, _) =>
        {
            if (current == null) return;
            UpdateRow(current);
            if (selected == current) ShowLog(current);
        };
        SizeChanged += (_, e) => Transcript.Height = e.NewSize.Height < 530 ? 74 : 112;
    }

    internal Task ShowFor(Window owner, JobQueue jobs, RunSource editor, Action<bool> running)
    {
        queue = jobs;
        source = editor;
        Icon = owner.Icon;
        RequestedThemeVariant = owner.RequestedThemeVariant;
        void ApplyAccent() => AppAccent.Apply(this, source.Design.Accent, ActualThemeVariant == Avalonia.Styling.ThemeVariant.Dark);
        ActualThemeVariantChanged += (_, _) => ApplyAccent();
        ApplyAccent();
        inputs = source.Design.Fields.Where(f => f.Kind == "openFile" &&
            source.Design.Arguments.OfType<Argument.Reference>().Any(r => r.Field == f.Id)).ToArray();
        AddFiles.IsVisible = inputs.Length > 0;
        Instructions.Text = inputs.Length > 0
            ? "Add the current form or select several files to use the same settings."
            : "Add the current form. Close the queue to change settings for another job.";
        RunQueue.Click += async (_, _) =>
        {
            if (queue.Running) return;
            running(true);
            string? error = null;
            timer.Start();
            try
            {
                await queue.RunAsync(job =>
                {
                    current = job;
                    UpdateRow(job);
                    Select(job);
                    UpdateSummary();
                });
            }
            catch (InvalidOperationException ex) { error = ex.Message; }
            finally
            {
                timer.Stop();
                current = null;
                UpdateSummary();
                running(false);
                if (error != null) Error(error);
            }
        };
        Rebuild(queue.Jobs.FirstOrDefault(j => j.CanRetry) ?? queue.Jobs.LastOrDefault());
        return ShowDialog(owner);
    }

    private static bool Recoverable(Exception ex) => ex is IOException or UnauthorizedAccessException or FormatException
        or InvalidOperationException or ArgumentException or NotSupportedException;

    private void Change(Func<QueueJob?> change, bool retry = false)
    {
        try
        {
            Rebuild(change());
            if (retry && queue.Trusted)
                Notice.Text = "Pending again. Review the command before running. Existing outputs get new names.";
        }
        catch (Exception ex) when (Recoverable(ex)) { Error(ex.Message); }
    }

    private void Error(string message)
    {
        Notice.Classes.Set("failure", true);
        Notice.Text = message;
    }

    private void Stop()
    {
        queue.Stop();
        UpdateSummary();
    }

    private void Rebuild(QueueJob? focus)
    {
        rows.Clear();
        Rows.Children.Clear();
        int number = 0;
        foreach (var job in queue.Jobs)
        {
            var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("38,*,98,74"), ColumnSpacing = 6 };
            var index = new TextBlock { Text = (++number).ToString("00"), Classes = { "note" }, FontFamily = "Consolas",
                VerticalAlignment = VerticalAlignment.Center };
            var name = new TextBlock { Text = job.Title, FontWeight = FontWeight.Medium, TextTrimming = TextTrimming.CharacterEllipsis };
            var detail = new TextBlock { Text = string.Join("   ·   ", job.Outputs.Select(Path.GetFileName)),
                Classes = { "note" }, TextWrapping = TextWrapping.NoWrap, TextTrimming = TextTrimming.CharacterEllipsis };
            if (detail.Text.Length == 0) detail.Text = job.CommandText;
            var caption = new StackPanel { Spacing = 2, Children = { name, detail } };
            var state = new TextBlock { VerticalAlignment = VerticalAlignment.Center, FontSize = 13 };
            var duration = new TextBlock { FontFamily = "Consolas", FontSize = 13, Classes = { "note" },
                HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(caption, 1);
            Grid.SetColumn(state, 2);
            Grid.SetColumn(duration, 3);
            grid.Children.Add(index);
            grid.Children.Add(caption);
            grid.Children.Add(state);
            grid.Children.Add(duration);
            var button = new Button { Content = grid, Classes = { "job" } };
            ToolTip.SetTip(button, job.CommandText);
            button.Click += (_, _) => { Select(job); UpdateSummary(); };
            Rows.Children.Add(button);
            rows[job] = new(button, state, duration);
            UpdateRow(job);
        }
        Select(focus);
        UpdateSummary();
    }

    private void UpdateRow(QueueJob job)
    {
        var row = rows[job];
        row.State.Text = job.Status switch
        {
            RunStatus.Succeeded when job.ExitCode == 1 => "No matches",
            RunStatus.Succeeded => "Succeeded",
            RunStatus.Cancelled => "Stopped",
            RunStatus.FailedToStart => "Blocked",
            RunStatus.ExitedWithError => job.ExitCode is int code ? $"Exit {code}" : "Failed",
            _ => job.Running ? "Running" : "Pending"
        };
        row.State.Classes.Set("success", job.Status == RunStatus.Succeeded || job.Running);
        row.State.Classes.Set("failure", job.CanRetry);
        row.Duration.Text = job.Pending ? "" : job.Elapsed.TotalSeconds < 1 ? $"{(int)job.Elapsed.TotalMilliseconds} ms"
            : job.Elapsed.ToString(@"hh\:mm\:ss");
        AutomationProperties.SetName(row.Button, $"{job.Title}, {row.State.Text}");
    }

    private void Select(QueueJob? job)
    {
        if (selected != null && rows.TryGetValue(selected, out var previous)) previous.Button.Classes.Remove("selected");
        selected = job;
        Detail.IsVisible = job != null;
        if (job == null) return;
        var button = rows[job].Button;
        button.Classes.Set("selected", true);
        Dispatcher.UIThread.Post(() => button.BringIntoView(), DispatcherPriority.Loaded);
        SelectedTitle.Text = job.Title;
        CommandText.Text = job.CommandText;
        Retry.IsVisible = job.CanRetry;
        Activity.IsVisible = job.Running;
        ShowLog(job);
        ShowTranscript(!job.Pending);
    }

    private void ShowTranscript(bool output)
    {
        CommandView.Classes.Set("selected", !output);
        OutputView.Classes.Set("selected", output);
        CommandText.IsVisible = !output;
        Log.IsVisible = output;
        if (output) Transcript.ScrollToEnd();
        else Transcript.ScrollToHome();
    }

    private void ShowLog(QueueJob job)
    {
        Log.Text = job.Log.Length == 0 ? job.Pending ? "Waiting to run." : job.Running ? "Waiting for output…"
            : job is { Status: RunStatus.Succeeded, ExitCode: 1 } ? "No matches (exit 1)."
            : "No console output." : (job.Truncated ? "Partial output shown.\n" : "") + job.Log;
        if (job.Running && Log.IsVisible) Transcript.ScrollToEnd();
    }

    private void UpdateSummary()
    {
        int count = queue.Jobs.Count;
        int failed = queue.Jobs.Count(j => j.CanRetry);
        int done = queue.Jobs.Count(j => j.Status == RunStatus.Succeeded);
        Empty.IsVisible = count == 0;
        Summary.Text = $"{queue.Pending} pending   ·   {done} succeeded   ·   {failed} to review";
        ToolTip.SetTip(Summary, Summary.Text);
        Overall.Maximum = Math.Max(1, count);
        Overall.Value = done + failed;
        bool idle = !queue.Running;
        bool trusted = queue.Trusted;
        ClearDone.IsEnabled = idle && done > 0;
        AddCurrent.IsEnabled = idle && trusted && source.Preview != null;
        AddFiles.IsEnabled = idle && trusted;
        RunQueue.IsVisible = Dismiss.IsEnabled = RemoveJob.IsEnabled = Retry.IsEnabled = idle;
        RunQueue.IsEnabled = trusted && queue.Pending > 0;
        StopQueue.IsVisible = !idle;
        StopQueue.IsEnabled = !queue.Stopping;
        Notice.Classes.Set("failure", false);
        Notice.Text = queue.Stopping ? "Stopping the active job. Remaining jobs will stay pending."
            : !idle ? $"Running job {count - queue.Pending} of {count}. Stop leaves waiting jobs pending."
            : !trusted ? count == 0 ? "Close the queue and choose a trusted executable in the main window."
                : "Select the original trusted executable in the main window before adding or running jobs."
            : selected?.Status == RunStatus.FailedToStart ? "Retry checks the files again and suggests a new name for any existing output."
            : failed > 0 ? "Select a blocked, failed or stopped job to review its output and retry."
            : "Jobs stay in this session only. Review each command before running.";
    }

    private async Task<string[]> ChooseInputs()
    {
        var files = await StorageProvider.OpenFilePickerAsync(new() { Title = "Choose input files", AllowMultiple = true });
        try
        {
            return files.Select(f => f.TryGetLocalPath() ?? throw new IOException("Choose local files.")).ToArray();
        }
        finally { foreach (var file in files) file.Dispose(); }
    }

    private async Task Batch()
    {
        string[] files;
        try { files = await PickInputs(); }
        catch (Exception ex) when (Recoverable(ex)) { Error(ex.Message); return; }
        if (files.Length == 0) return;
        var panel = new StackPanel { Margin = new Thickness(20), Spacing = 12 };
        var dialog = new Window
        {
            Title = "Add files", Icon = Icon, Width = 560, MinWidth = 410, MaxHeight = 570,
            SizeToContent = SizeToContent.Height, Content = new ScrollViewer { Content = panel },
            WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false,
            RequestedThemeVariant = ActualThemeVariant
        };
        dialog.KeyDown += (_, e) => { if (e.Key == Key.Escape) dialog.Close(); };
        panel.Children.Add(new TextBlock { Text = files.Length == 1 ? "Add 1 job" : $"Add {files.Length} jobs",
            FontSize = 19, FontWeight = FontWeight.SemiBold });
        void Label(string text) => panel.Children.Add(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Classes = { "note" } });
        Label("Replace this input for each job. Other settings and fixed arguments stay the same.");
        var input = new ComboBox { ItemsSource = inputs.Select(f => f.Label).ToArray(), SelectedIndex = 0 };
        AutomationProperties.SetName(input, "Input field");
        panel.Children.Add(input);
        var outputs = source.Design.Fields.Where(f => f.Kind == "saveFile").ToArray();
        var folder = new TextBox { Text = Path.GetDirectoryName(files[0]) };
        var suffixes = new Dictionary<string, TextBox>();
        if (outputs.Length > 0)
        {
            var seed = source.Value(outputs[0].Id);
            if (Path.IsPathFullyQualified(seed)) folder.Text = Path.GetDirectoryName(seed);
            Label("Output folder");
            AutomationProperties.SetName(folder, "Output folder");
            var browse = new Button { Content = "Browse…" };
            browse.Click += async (_, _) =>
            {
                try
                {
                    using var item = (await dialog.StorageProvider.OpenFolderPickerAsync(new() { Title = "Output folder" })).FirstOrDefault();
                    if (item?.TryGetLocalPath() is string path) folder.Text = path;
                }
                catch (Exception ex) when (Recoverable(ex)) { Label(ex.Message); }
            };
            var pathRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 8 };
            Grid.SetColumn(browse, 1);
            pathRow.Children.Add(folder);
            pathRow.Children.Add(browse);
            panel.Children.Add(pathRow);
            foreach (var field in outputs)
            {
                string ext = Path.GetExtension(source.Value(field.Id));
                Label($"{field.Label}  ·  Append to each input name");
                var suffix = new TextBox { PlaceholderText = "Example: -converted.mp4", Text = ext.Length == 0 ? "" : "-out" + ext };
                AutomationProperties.SetName(suffix, field.Label + " suffix");
                suffixes[field.Id] = suffix;
                panel.Children.Add(suffix);
            }
            Label("Existing and queued filenames get a number to keep each output separate.");
        }
        else Label("This design has no output picker. Check that repeated commands can safely share any fixed paths.");
        var error = new TextBlock { Classes = { "failure" }, IsVisible = false, TextWrapping = TextWrapping.Wrap };
        panel.Children.Add(error);
        var cancel = new Button { Content = "Cancel" };
        cancel.Click += (_, _) => dialog.Close();
        var add = new Button { Content = "Add to queue", Classes = { "primary" } };
        add.Click += (_, _) =>
        {
            try
            {
                if (input.SelectedIndex < 0) throw new FormatException("Select the input field.");
                var job = queue.AddFiles(inputs[input.SelectedIndex].Id, files, folder.Text ?? "",
                    suffixes.ToDictionary(p => p.Key, p => p.Value.Text ?? ""));
                dialog.Close();
                Rebuild(job);
            }
            catch (Exception ex) when (Recoverable(ex)) { error.Text = ex.Message; error.IsVisible = true; }
        };
        panel.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8,
            HorizontalAlignment = HorizontalAlignment.Right, Children = { cancel, add } });
        await dialog.ShowDialog(this);
    }
}
