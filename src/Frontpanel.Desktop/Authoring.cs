using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Styling;
using Frontpanel.Core;

namespace Frontpanel.Desktop;

public sealed partial class MainWindow
{
    private static IReadOnlyDictionary<string, string> Icons => Export.ProjectEmitter.Icons;
    private static readonly FilePickerFileType DesignType = new("Frontpanel design") { Patterns = ["*.json"] };

    private void ConfigureAuthoring()
    {
        var local = Environment.GetEnvironmentVariable("FRONTPANEL_DATA_HOME");
        if (string.IsNullOrEmpty(local) || !Path.IsPathFullyQualified(local))
            local = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Frontpanel");
        Start.Configure(local);
        try { Start.Profiles = new ToolProfiles(local); }
        catch (Exception ex) when (FileError(ex)) { Start.ShowError(ex.Message); }
        ProfileMenu.Click += (_, _) => ShowToolProfile();
        ConfigureDocuments(local);
        sdk = new ToolSelection(Path.Combine(local, "sdk.json"));
        ExportButton.Click += (_, _) => ShowExport();
        Start.FindActions.Click += (_, _) => ShowActions();
        FindActions.Click += (_, _) => ShowActions();
        library = new StudioLibrary(local);
        Start.DiagnosticsButton.Click += (_, _) => ShowDiagnostics();
        DiagnosticsMenu.Click += (_, _) => ShowDiagnostics();
        SaveCopy.Click += (_, _) => SaveDesign(saveAs: true, copyOnly: true);
        Start.LibraryButton.Click += (_, _) => ShowLibrary();
        LibraryMenu.Click += (_, _) => ShowLibrary();
        TemplateMenu.Click += async (_, _) => await SaveTemplate(this, Project);
        PresetsMenu.Click += (_, _) => ShowPresets();
        Appearance.Click += (_, _) => EditAppearance();
        OpenButton.Click += (_, _) => OpenDesign();
        SaveButton.Click += (_, _) => SaveDesign();
        var app = Application.Current!;
        app.ActualThemeVariantChanged += SystemThemeChanged;
        Closed += (_, _) => app.ActualThemeVariantChanged -= SystemThemeChanged;
    }

    private async void ShowExport()
    {
        var dialog = new ExportDialog();
        dialog.ExportFailed += () => lastProblem = Problem.Export;
        await dialog.ShowFor(this, Project, sdk);
    }

    private void SystemThemeChanged(object? sender, EventArgs e)
    {
        if (!Start.IsVisible && Project.Theme == "system") RenderEditor();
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
        return dark;
    }

    private async void EditAppearance()
    {
        var body = new StackPanel { Margin = new Thickness(22), Spacing = 14 };
        var dialog = Dialog("Appearance", body);
        var name = new TextBox { Text = Project.Name };
        var icon = new ComboBox { ItemsSource = Icons.Keys.Append(Project.Icon).Distinct().ToArray(), SelectedItem = Project.Icon };
        var theme = new ComboBox { ItemsSource = new[] { "system", "light", "dark" }, SelectedItem = Project.Theme };
        var swatches = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 10 };
        var pending = AccentPalette.Get(Project.Accent);
        var symbol = new PathIcon { Width = 24, Height = 22 };
        var title = new TextBlock { FontSize = 19, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
        var launcher = new TextBlock { FontFamily = "Consolas", FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis };
        var sample = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = 14 };
        var captions = new StackPanel { Spacing = 3, Children = { title, launcher } };
        Grid.SetColumn(captions, 1);
        sample.Children.Add(symbol);
        sample.Children.Add(captions);
        var header = new Border { Child = sample, Padding = new Thickness(18, 14), CornerRadius = new CornerRadius(7) };
        foreach (var color in AccentPalette.All)
        {
            var swatch = new Button { Width = 36, Height = 36, Padding = new Thickness(0) };
            swatch.Click += (_, _) => { pending = color; UpdateSample(); };
            ToolTip.SetTip(swatch, color.Name);
            Avalonia.Automation.AutomationProperties.SetName(swatch, color.Name);
            swatches.Children.Add(swatch);
        }

        void UpdateSample()
        {
            bool dark = theme.SelectedItem is "dark" ||
                (theme.SelectedItem is "system" && Application.Current!.ActualThemeVariant == ThemeVariant.Dark);
            header.Background = Brush.Parse(dark ? "#20252b" : "#ffffff");
            title.Foreground = Brush.Parse(dark ? "#edf1f5" : "#20283a");
            launcher.Foreground = Brush.Parse(dark ? "#aab5c2" : "#606979");
            title.Text = string.IsNullOrWhiteSpace(name.Text) ? "Untitled" : name.Text.Trim();
            launcher.Text = Export.ProjectEmitter.LauncherName(title.Text, Project.Tool);
            ToolTip.SetTip(header, launcher.Text);
            symbol.Data = Geometry.Parse(Icons.GetValueOrDefault(icon.SelectedItem as string ?? "", Icons["terminal"]));
            symbol.Foreground = Brush.Parse(dark ? pending.Dark : pending.Light);
            for (int i = 0; i < AccentPalette.All.Count; i++)
            {
                var color = AccentPalette.All[i];
                var button = (Button)swatches.Children[i];
                button.Content = color == pending ? "✓" : "";
                button.Background = Brush.Parse(dark ? color.Dark : color.Light);
                button.Foreground = dark ? Brushes.Black : Brushes.White;
            }
        }
        theme.SelectionChanged += (_, _) => UpdateSample();
        icon.SelectionChanged += (_, _) => UpdateSample();
        name.PropertyChanged += (_, e) => { if (e.Property == TextBox.TextProperty) UpdateSample(); };
        UpdateSample();
        var message = Note("Appearance is saved with the design and included in both exports.");
        var apply = ActionButton("Apply", () =>
        {
            try
            {
                editor.SetAppearance(name.Text?.Trim() ?? "", (string)icon.SelectedItem!, (string)theme.SelectedItem!, pending.Id);
                RenderEditor();
                dialog.Close();
            }
            catch (FormatException error) { message.Text = error.Message; }
        });
        apply.Classes.Add("primary");
        body.Children.Add(header);
        body.Children.Add(Labeled("Title", name));
        body.Children.Add(Pair(Labeled("Icon", icon), Labeled("Theme", theme)));
        body.Children.Add(Labeled("Accent colour", swatches));
        body.Children.Add(message);
        body.Children.Add(Pair(ActionButton("Cancel", dialog.Close), apply));
        dialog.Opened += (_, _) => { name.Focus(); name.SelectAll(); };
        await dialog.ShowDialog(this);
    }
}
