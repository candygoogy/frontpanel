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
    private bool source;

    public Task ShowFor(Window owner, Project project)
    {
        this.project = project;
        ProjectTitle.Text = project.Name;
        SetMode(false);
        Review.Text = ReviewText(project);
        return ShowDialog(owner);
    }

    public ExportDialog()
    {
        InitializeComponent();
        DesktopMode.Click += (_, _) => { if (source) SetMode(false); };
        SourceMode.Click += (_, _) => { if (!source) SetMode(true); };
        FolderName.PropertyChanged += (_, e) =>
        {
            if (source && e.Property == TextBox.TextProperty) ValidateDestination();
        };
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

    private void SetMode(bool exportSource)
    {
        source = exportSource;
        DesktopMode.Classes.Set("active", !source);
        SourceMode.Classes.Set("active", source);
        Title = source ? "Export source project" : "Export desktop app";
        Target.Text = source ? "C#  ·  Avalonia" : "Windows x64  ·  ZIP";
        Dependency.Text = source
            ? "Create an editable app with tests, build instructions and dependency notices. Source changes stay separate from the design."
            : "Extract the whole ZIP and open App.exe. The .NET runtime is included. " +
              $"Recipients choose their own trusted copy of {project.Tool}.";
        Requirements.Text = source
            ? $"Export works offline. Building requires the .NET 10 SDK. Supply {project.Tool} separately to run commands."
            : "Publishing needs the .NET 10 SDK. The first build may download packages from nuget.org.";
        DestinationLabel.Text = source ? "Parent folder" : "Destination";
        Destination.PlaceholderText = source ? "Choose an existing folder" : "Choose a new ZIP file";
        Destination.Text = "";
        ToolTip.SetTip(Destination, null);
        FolderRow.IsVisible = source;
        Publish.Content = source ? "Export source" : "Export ZIP";
        ValidateDestination();
    }

    private string? ValidateDestination()
    {
        Publish.IsEnabled = false;
        ShowStatus("");
        var path = Destination.Text;
        if (string.IsNullOrEmpty(path)) return null;
        if (source)
        {
            string name = FolderName.Text ?? "";
            if (string.IsNullOrWhiteSpace(name) || name != name.Trim() || name.EndsWith('.') ||
                name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            {
                ShowStatus("Enter a single folder name without a path.", true);
                return null;
            }
            path = Path.Combine(path, name);
        }
        else if (!path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
        {
            ShowStatus("Choose a file name ending in .zip.", true);
            return null;
        }
        if (Path.Exists(path))
        {
            ShowStatus(source ? "That folder already exists. Choose a new name." :
                "Choose a new ZIP name. Existing files are never replaced.", true);
            return null;
        }
        Publish.IsEnabled = true;
        return path;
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
        Status.Foreground = Brush.Parse(error ? "#ff9e99" : "#aab5c2");
        Status.Text = message;
    }

    private async void ChooseDestination()
    {
        try
        {
            using IStorageItem? file = source
                ? (await StorageProvider.OpenFolderPickerAsync(new() { Title = "Choose parent folder" })).FirstOrDefault()
                : await StorageProvider.SaveFilePickerAsync(new()
                {
                    Title = "Choose a new ZIP file", SuggestedFileName = "Desktop app.zip",
                    DefaultExtension = "zip", ShowOverwritePrompt = false,
                    FileTypeChoices = [new FilePickerFileType("ZIP archive") { Patterns = ["*.zip"] }]
                });
            if (file?.TryGetLocalPath() is not string path) return;
            Destination.Text = path;
            ToolTip.SetTip(Destination, path);
            ValidateDestination();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            ShowStatus(ex.Message, true);
        }
    }

    private async void Export()
    {
        if (active != null || ValidateDestination() is not string destination) return;
        using var stop = new CancellationTokenSource();
        active = stop;
        Progress.IsVisible = true;
        Modes.IsEnabled = FolderRow.IsEnabled = Browse.IsEnabled = Publish.IsEnabled = false;
        Cancel.Content = "Cancel export";
        var progress = new Progress<string>(message =>
        {
            if (active == stop && !stop.IsCancellationRequested) ShowStatus(message);
        });
        try
        {
            var tree = ProjectEmitter.Emit(project);
            if (source)
            {
                ShowStatus("Writing source files…");
                await SourceExporter.ExportAsync(tree, destination, stop.Token);
                ShowStatus($"Exported {Path.GetFileName(destination)}. Open README.md for build instructions.");
            }
            else
            {
                await new StandalonePublisher().PublishAsync(tree, destination, progress, stop.Token);
                ShowStatus($"Exported {Path.GetFileName(destination)}. Extract the whole ZIP to run App.exe.");
            }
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
            Modes.IsEnabled = FolderRow.IsEnabled = Cancel.IsEnabled = Browse.IsEnabled = true;
            Publish.IsEnabled = !Path.Exists(destination);
        }
    }
}
