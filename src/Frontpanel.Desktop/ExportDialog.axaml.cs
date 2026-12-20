using Avalonia;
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
    private string? zipDestination, sourceParent;
    private string? suggestion;
    private CancellationTokenSource? search;

    internal event Action? ExportFailed;
    private ToolSelection? sdkSelection;
    private string? sdkHost;
    internal Func<string?> DetectSdk { get; set; } = PublishingSdk.FindHost;
    internal Func<Task<string?>> PickSdk { get; set; }

    public Task ShowFor(Window owner, Project project, ToolSelection? sdk = null)
    {
        this.project = project;
        sdkSelection = sdk;
        var saved = sdk?.Resolve("dotnet");
        sdkHost = PublishingSdk.IsSupported(saved) ? saved : DetectSdk();
        ProjectTitle.Text = project.Name;
        ToolTip.SetTip(ProjectTitle, project.Name);
        ProjectIcon.Data = Geometry.Parse(ProjectEmitter.Icons.GetValueOrDefault(project.Icon, ProjectEmitter.Icons["terminal"]));
        ProjectIcon.Foreground = Brush.Parse(AccentPalette.Get(project.Accent).Dark);
        SetMode(false);
        ToolName.Text = project.Tool;
        Privacy.Text = $"Preview inputs and your executable path stay local. Recipients supply {project.Tool}.";
        ShowReview(false);
        return ShowDialog(owner);
    }

    public ExportDialog()
    {
        InitializeComponent();
        SizeChanged += (_, e) =>
        {
            bool compact = e.NewSize.Width < 620;
            Grid.SetRow(FolderRow, compact ? 1 : 0);
            Grid.SetColumn(FolderRow, compact ? 0 : 1);
            FolderRow.Width = compact ? double.NaN : 176;
            FolderRow.Margin = compact ? new Thickness(0, 10, 0, 0) : new Thickness(12, 0, 0, 0);
        };
        PickSdk = ChooseSdk;
        LocateSdk.Click += async (_, _) => await SelectSdk();
        DesktopMode.Click += (_, _) => { if (source) SetMode(false); };
        SourceMode.Click += (_, _) => { if (!source) SetMode(true); };
        ByField.Click += (_, _) => ShowReview(false);
        ExactValues.Click += (_, _) => ShowReview(true);
        Destination.PropertyChanged += (_, e) =>
        {
            if (e.Property != TextBox.TextProperty) return;
            ToolTip.SetTip(Destination, Destination.Text);
            ValidateDestination();
        };
        UseSuggestion.Click += (_, _) =>
        {
            if (suggestion == null) return;
            if (source) FolderName.Text = Path.GetFileName(suggestion);
            else Destination.Text = suggestion;
        };
        Closed += (_, _) => search?.Cancel();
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

    private void ShowReview(bool exact)
    {
        ByField.Classes.Set("active", !exact);
        ExactValues.Classes.Set("active", exact);
        ExportReview.Populate(project, Review, ReviewHint, exact);
        ReviewScroll.Offset = default;
    }

    private void SetMode(bool exportSource)
    {
        if (source) sourceParent = Destination.Text;
        else zipDestination = Destination.Text;
        source = exportSource;
        DesktopMode.Classes.Set("active", !source);
        SourceMode.Classes.Set("active", source);
        Title = source ? "Export source project" : "Export desktop app";
        Target.Text = source ? "C#  ·  Avalonia" : "Windows x64  ·  ZIP";
        Dependency.Text = source ? "App, tests, build guide and notices" : $"{ProjectEmitter.LauncherName(project.Name, project.Tool)}  ·  Runtime included";
        ToolTip.SetTip(Dependency, Dependency.Text);
        UpdateSdk();
        DestinationIcon.Data = Geometry.Parse(source
            ? "M1 14V2H7L9 5H14V7 M3 7H16L14 14H1Z"
            : "M3 1H11L15 5V17H3Z M7 1V3H9V5H7V7H9V9H7 M7 11H9V14H7Z");
        DestinationLabel.Text = source ? "Parent folder" : "Destination";
        Destination.PlaceholderText = source ? "Choose an existing folder" : "Choose a new ZIP file";
        FolderRow.IsVisible = source;
        Publish.Content = source ? "Export source" : "Export ZIP";
        var target = (source ? sourceParent : zipDestination) ?? "";
        if (Destination.Text == target) ValidateDestination();
        else Destination.Text = target;
    }

    private void UpdateSdk()
    {
        LocateSdk.IsVisible = !source;
        LocateSdk.Content = sdkHost == null ? "Locate SDK…" : "Change SDK…";
        Requirements.Text = source ? "Export works offline. Building the project requires the .NET 10 SDK."
            : sdkHost == null ? "Install or locate the .NET 10 x64 SDK for ZIP export. Source export works offline."
            : ".NET 10 x64 SDK found. Publishing may download packages from nuget.org.";
        ToolTip.SetTip(Requirements, source ? null : sdkHost);
    }

    private async Task<string?> ChooseSdk()
    {
        using var file = (await StorageProvider.OpenFilePickerAsync(new()
        {
            Title = "Choose a trusted .NET 10 x64 SDK host",
            FileTypeFilter = [new FilePickerFileType(".NET host") { Patterns = ["dotnet.exe"] }]
        })).FirstOrDefault();
        return file?.TryGetLocalPath();
    }

    private async Task SelectSdk()
    {
        try
        {
            if (await PickSdk() is not string path) return;
            if (!PublishingSdk.IsSupported(path))
            {
                ShowStatus("Choose dotnet.exe from a stable .NET 10 x64 SDK installation.", true);
                return;
            }
            sdkSelection?.Select("dotnet", path);
            sdkHost = path;
            UpdateSdk();
            ValidateDestination();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            ShowStatus(ex.Message, true);
        }
    }

    private string? ValidateDestination()
    {
        Publish.IsEnabled = false;
        search?.Cancel();
        suggestion = null;
        Conflict.IsVisible = UseSuggestion.IsVisible = false;
        ShowStatus("Choose a destination.");
        var path = Destination.Text;
        if (string.IsNullOrEmpty(path)) return null;
        if (source)
        {
            string name = FolderName.Text ?? "";
            if (string.IsNullOrWhiteSpace(name) || name != name.Trim() || name.EndsWith('.') ||
                name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            {
                ShowProblem("Enter a single folder name without a path.");
                return null;
            }
            path = Path.Combine(path, name);
        }
        else if (!path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
        {
            ShowProblem("Choose a file name ending in .zip.");
            return null;
        }
        if (Path.Exists(path))
        {
            ShowProblem(source ? "That folder already exists." : "That ZIP already exists.");
            SuggestName(path);
            return null;
        }
        if (!source && sdkHost == null)
        {
            ShowStatus("Locate the .NET 10 x64 SDK to export this ZIP.");
            return null;
        }
        ShowStatus("Ready to export", success: true);
        Publish.IsEnabled = true;
        return path;
    }

    private void ShowProblem(string message)
    {
        Conflict.IsVisible = true;
        Problem.Text = message;
        ShowStatus("Existing files stay unchanged.");
    }

    private async void SuggestName(string path)
    {
        using var request = new CancellationTokenSource();
        search = request;
        string extension = source ? "" : Path.GetExtension(path);
        string stem = Path.GetFileName(path)[..^extension.Length];
        int split = stem.LastIndexOf(' ');
        int start = 2;
        if (split > 0 && int.TryParse(stem.AsSpan(split + 1), out int number) && number is >= 2 and < int.MaxValue)
        {
            start = number + 1;
            stem = stem[..split];
        }

        try
        {
            // A busy or networked directory must not block typing or replace a newer suggestion.
            var result = await Task.Run(() =>
            {
                string parent = Path.GetDirectoryName(path)!;
                for (long i = start; ; i++)
                {
                    request.Token.ThrowIfCancellationRequested();
                    string candidate = Path.Combine(parent, $"{stem} {i}{extension}");
                    if (!Path.Exists(candidate)) return candidate;
                }
            });
            if (request.IsCancellationRequested) return;
            suggestion = result;
            string name = Path.GetFileName(result);
            UseSuggestion.Content = name.Length <= 24 ? $"Use {name}" : $"Use …{name[^21..]}";
            ToolTip.SetTip(UseSuggestion, result);
            UseSuggestion.IsVisible = true;
        }
        catch (OperationCanceledException) { }
        finally
        {
            if (search == request) search = null;
        }
    }

    private void ShowStatus(string message, bool error = false, bool success = false)
    {
        CheckMark.IsVisible = success;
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
                    Title = "Choose a new ZIP file", SuggestedFileName = Path.ChangeExtension(ProjectEmitter.LauncherName(project.Name, project.Tool), ".zip"),
                    DefaultExtension = "zip", ShowOverwritePrompt = false,
                    FileTypeChoices = [new FilePickerFileType("ZIP archive") { Patterns = ["*.zip"] }]
                });
            if (file?.TryGetLocalPath() is not string path) return;
            if (Destination.Text == path) ValidateDestination();
            else Destination.Text = path;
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
        Modes.IsEnabled = LocateSdk.IsEnabled = FolderRow.IsEnabled = Browse.IsEnabled = Publish.IsEnabled = false;
        Cancel.Content = "Cancel export";
        var progress = new Progress<string>(message =>
        {
            if (active == stop && !stop.IsCancellationRequested) ShowStatus(message);
        });
        bool completed = false;
        try
        {
            var tree = ProjectEmitter.Emit(project);
            if (source)
            {
                ShowStatus("Writing source files…");
                await SourceExporter.ExportAsync(tree, destination, stop.Token);
                ShowStatus($"Exported {Path.GetFileName(destination)}. Open README.md for build instructions.", success: true);
            }
            else
            {
                await new StandalonePublisher(sdkHost: sdkHost).PublishAsync(tree, destination, progress, stop.Token);
                ShowStatus($"Exported {Path.GetFileName(destination)}. Extract the whole ZIP to run {tree.LauncherName}.", success: true);
            }
            completed = true;
        }
        catch (OperationCanceledException) { ShowStatus("Export cancelled."); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException
            or System.ComponentModel.Win32Exception or FormatException or ArgumentException or NotSupportedException)
        {
            ExportFailed?.Invoke();
            ShowStatus(ex.Message, true);
        }
        finally
        {
            active = null;
            Progress.IsVisible = false;
            Cancel.Content = "Close";
            Modes.IsEnabled = LocateSdk.IsEnabled = FolderRow.IsEnabled = Cancel.IsEnabled = Browse.IsEnabled = true;
            if (!completed && Path.Exists(destination)) ValidateDestination();
            else Publish.IsEnabled = !completed;
        }
    }
}
