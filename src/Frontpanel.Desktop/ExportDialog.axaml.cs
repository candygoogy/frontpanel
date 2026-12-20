using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Frontpanel.Core;
using Frontpanel.Export;

namespace Frontpanel.Desktop;

public sealed partial class ExportDialog : Window
{
    private Project project = null!;
    private CancellationTokenSource? active;

    public Task ShowFor(Window owner, Project project)
    {
        this.project = project;
        ProjectTitle.Text = project.Name;
        Dependency.Text = "Extract the whole ZIP and open App.exe. The .NET runtime is included. " +
            $"Recipients choose their own trusted copy of {project.Tool}.";
        Review.Text = ReviewText(project);
        return ShowDialog(owner);
    }

    public ExportDialog()
    {
        InitializeComponent();
        Browse.Click += (_, _) => ChooseDestination();
        Publish.Click += (_, _) => Export();
        Cancel.Click += (_, _) => Close();
        KeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); };
        Closing += (_, e) =>
        {
            if (active == null) return;
            e.Cancel = true;
            Cancel.IsEnabled = false;
            ShowStatus("Cancelling export…");
            active.Cancel();
        };
    }

    private static string ReviewText(Project project)
    {
        List<string> lines = [];
        foreach (var argument in project.Arguments)
        {
            if (argument is Argument.Literal literal)
                lines.Add($"Fixed    {JsonSerializer.Serialize(literal.Value)}");
            if (argument is Argument.Conditional group)
                lines.Add($"Switch   {group.When}  {JsonSerializer.Serialize(group.Tokens)}");
        }
        foreach (var field in project.Fields)
        {
            if (field.Default.ValueKind != JsonValueKind.Undefined)
                lines.Add($"Default  {field.Label}  {field.Default.GetRawText()}");
            if (field.Options != null)
                lines.Add($"Options  {field.Label}  {JsonSerializer.Serialize(field.Options)}");
        }
        return lines.Count == 0 ? "No fixed arguments or defaults." : string.Join(Environment.NewLine, lines);
    }

    private void ShowStatus(string message, bool error = false)
    {
        Status.Foreground = Brush.Parse(error ? "#ab2138" : "#47536b");
        Status.Text = message;
    }

    private async void ChooseDestination()
    {
        try
        {
            using var file = await StorageProvider.SaveFilePickerAsync(new()
            {
                Title = "Choose a new ZIP file", SuggestedFileName = "Desktop app.zip",
                DefaultExtension = "zip", ShowOverwritePrompt = false,
                FileTypeChoices = [new FilePickerFileType("ZIP archive") { Patterns = ["*.zip"] }]
            });
            if (file?.TryGetLocalPath() is not string path) return;
            Destination.Text = path;
            ToolTip.SetTip(Destination, path);
            Publish.IsEnabled = !Path.Exists(path) && path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase);
            ShowStatus(Publish.IsEnabled ? "" : "Choose a new .zip file. Existing files are never replaced.", true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            ShowStatus(ex.Message, true);
        }
    }

    private async void Export()
    {
        if (active != null || Destination.Text is not string destination) return;
        using var stop = new CancellationTokenSource();
        active = stop;
        Progress.IsVisible = true;
        Browse.IsEnabled = Publish.IsEnabled = false;
        Cancel.Content = "Cancel export";
        var progress = new Progress<string>(message =>
        {
            if (active == stop && !stop.IsCancellationRequested) ShowStatus(message);
        });
        try
        {
            await new StandalonePublisher().PublishAsync(ProjectEmitter.Emit(project), destination, progress, stop.Token);
            ShowStatus($"Exported {Path.GetFileName(destination)}. Extract the whole ZIP to run App.exe.");
        }
        catch (OperationCanceledException) { ShowStatus("Export cancelled."); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException
            or System.ComponentModel.Win32Exception or FormatException or ArgumentException or NotSupportedException)
        {
            ShowStatus(ex.Message, true);
        }
        finally
        {
            active = null;
            Progress.IsVisible = false;
            Cancel.Content = "Close";
            Cancel.IsEnabled = Browse.IsEnabled = true;
            Publish.IsEnabled = !Path.Exists(destination);
        }
    }
}
