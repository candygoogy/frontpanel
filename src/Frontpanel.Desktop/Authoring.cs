using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Styling;
using Frontpanel.Core;

namespace Frontpanel.Desktop;

public sealed partial class MainWindow
{
    private static readonly string[] DarkColors = ["#92a7ff", "#cf9aff", "#ff8ab8", "#ffb174", "#60dfc3"];
    private static readonly Dictionary<string, string> Icons = new()
    {
        ["terminal"] = "M0,0H24V18H0Z M2,2V16H22V2Z M5,6L8,9 5,12 6.5,13.5 11,9 6.5,4.5Z M12,11H18V13H12Z",
        ["video"] = "M0,0H24V18H0Z M2,2V16H22V2Z M10,5L16,9 10,13Z",
        ["audio"] = "M1 7H4V13H1Z M6 3H9V17H6Z M11 0H14V20H11Z M16 5H19V15H16Z M21 8H24V12H21Z",
        ["folder"] = "M0 0H9L12 3H24V19H0Z M2 2V17H22V5H11L8 2Z"
    };
    private static readonly FilePickerFileType DesignType = new("Frontpanel design") { Patterns = ["*.json"] };
    private Project? savedProject;
    private string savedName = "Video Compressor example";
    private bool closeAfterRun;

    private void ConfigureAuthoring()
    {
        savedProject = Project;
        var local = Environment.GetEnvironmentVariable("FRONTPANEL_DATA_HOME");
        if (string.IsNullOrEmpty(local) || !Path.IsPathFullyQualified(local))
            local = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Frontpanel");
        Execution.Connect(editor, new ToolSelection(Path.Combine(local, "executable.json")));
        Execution.RunningChanged += active =>
        {
            Toolbar.IsEnabled = CommandBar.IsEnabled = Workspace.IsEnabled = !active;
            if (!active && closeAfterRun) Close();
        };
        Closing += (_, e) =>
        {
            if (!Execution.IsRunning) return;
            e.Cancel = true;
            closeAfterRun = true;
            Execution.Stop();
        };
        Appearance.Click += (_, _) => EditAppearance();
        OpenButton.Click += (_, _) => ProjectFile(false);
        SaveButton.Click += (_, _) => ProjectFile(true);
        var app = Application.Current!;
        app.ActualThemeVariantChanged += SystemThemeChanged;
        Closed += (_, _) => app.ActualThemeVariantChanged -= SystemThemeChanged;
    }

    private void SystemThemeChanged(object? sender, EventArgs e)
    {
        if (Project.Theme == "system") RenderEditor();
    }

    private bool ApplyTheme()
    {
        FormTheme.RequestedThemeVariant = Project.Theme switch
        {
            "dark" => ThemeVariant.Dark,
            "light" => ThemeVariant.Light,
            _ => Application.Current!.ActualThemeVariant
        };
        bool dark = FormTheme.RequestedThemeVariant == ThemeVariant.Dark;
        Frame.Classes.Set("dark", dark);
        Frame.Background = dark ? Brush.Parse("#1c2433") : Brushes.White;
        FormHeader.BorderBrush = Brush.Parse(dark ? "#394357" : "#e4e6eb");
        Avalonia.Controls.Documents.TextElement.SetForeground(Frame, Brush.Parse(dark ? "#edf2fc" : "#20283a"));
        ToolName.Foreground = Brush.Parse(dark ? "#bfc9df" : "#525e74");
        return dark;
    }

    private async void EditAppearance()
    {
        var body = new StackPanel { Margin = new Thickness(22), Spacing = 14 };
        var dialog = Dialog("Appearance", body);
        var name = new TextBox { Text = Project.Name };
        var icon = new ComboBox { ItemsSource = Icons.Keys.Append(Project.Icon).Distinct().ToArray(), SelectedItem = Project.Icon };
        var theme = new ComboBox { ItemsSource = new[] { "system", "light", "dark" }, SelectedItem = Project.Theme };
        var message = Note("Theme applies to the form. Accent colour is local to this session.");
        var apply = ActionButton("Apply", () =>
        {
            try
            {
                editor.SetAppearance(name.Text?.Trim() ?? "", (string)icon.SelectedItem!, (string)theme.SelectedItem!);
                RenderEditor();
                dialog.Close();
            }
            catch (FormatException error) { message.Text = error.Message; }
        });
        apply.Classes.Add("primary");
        body.Children.Add(Heading("Appearance"));
        body.Children.Add(Labeled("Title", name));
        body.Children.Add(Pair(Labeled("Icon", icon), Labeled("Theme", theme)));
        body.Children.Add(message);
        body.Children.Add(Pair(ActionButton("Cancel", dialog.Close), apply));
        dialog.Opened += (_, _) => { name.Focus(); name.SelectAll(); };
        await dialog.ShowDialog(this);
    }

    private async void ProjectFile(bool save)
    {
        if (!Toolbar.IsEnabled || !editor.CanUseDesign) return;
        Toolbar.IsEnabled = CommandBar.IsEnabled = Workspace.IsEnabled = Execution.IsEnabled = false;
        try
        {
            using var file = save
                ? await StorageProvider.SaveFilePickerAsync(new()
                {
                    Title = "Save portable design", SuggestedFileName = "design.frontpanel.json",
                    DefaultExtension = "json", FileTypeChoices = [DesignType], ShowOverwritePrompt = true
                })
                : (await StorageProvider.OpenFilePickerAsync(new()
                {
                    Title = "Open design", FileTypeFilter = [DesignType]
                })).FirstOrDefault();
            if (file?.TryGetLocalPath() is not string path) return;
            if (save)
                await ProjectStore.SaveAsync(path, Project);
            else
            {
                editor.Open(await ProjectStore.OpenAsync(path));
                Execution.ResetOutput();
                selected = Project.Fields.Length > 0 ? editor.Position(Project.Fields[0].Id) : -1;
                preview = false;
                RenderEditor();
            }
            savedName = Path.GetFileName(path);
            savedProject = Project;
            DocumentName.Text = savedName;
            if (save) StatusLine.Text = "Design saved. Preview values and executable selection stay local.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException or ArgumentException or NotSupportedException)
        {
            StatusLine.Text = (save ? "Could not save. " : "Could not open. ") + ex.Message;
        }
        finally { Toolbar.IsEnabled = CommandBar.IsEnabled = Workspace.IsEnabled = Execution.IsEnabled = true; }
    }
}
