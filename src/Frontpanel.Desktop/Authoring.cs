using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Styling;
using Frontpanel.Core;

namespace Frontpanel.Desktop;

public sealed partial class MainWindow
{
    private static readonly string[] DarkColors = ["#78e7c4", "#cf9aff", "#ff8ab8", "#ffb174", "#8eaeff"];
    private static IReadOnlyDictionary<string, string> Icons => Export.ProjectEmitter.Icons;
    private static readonly FilePickerFileType DesignType = new("Frontpanel design") { Patterns = ["*.json"] };

    private void ConfigureAuthoring()
    {
        var local = Environment.GetEnvironmentVariable("FRONTPANEL_DATA_HOME");
        if (string.IsNullOrEmpty(local) || !Path.IsPathFullyQualified(local))
            local = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Frontpanel");
        Start.Configure(local);
        ConfigureDocuments(local);
        Appearance.Click += (_, _) => EditAppearance();
        OpenButton.Click += (_, _) => OpenDesign();
        SaveButton.Click += (_, _) => SaveDesign();
        var app = Application.Current!;
        app.ActualThemeVariantChanged += SystemThemeChanged;
        Closed += (_, _) => app.ActualThemeVariantChanged -= SystemThemeChanged;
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
        int pendingAccent = accent;
        for (int i = 0; i < Colors.Length; i++)
        {
            int index = i;
            var swatch = new Button
            {
                Content = i == accent ? "✓" : "", Width = 27, Height = 27, MinHeight = 0, Padding = new Thickness(0)
            };
            swatch.Click += (_, _) =>
            {
                ((Button)swatches.Children[pendingAccent]).Content = "";
                pendingAccent = index;
                swatch.Content = "✓";
            };
            swatches.Children.Add(swatch);
        }
        void UpdateSwatches()
        {
            bool dark = theme.SelectedItem is "dark" ||
                (theme.SelectedItem is "system" && Application.Current!.ActualThemeVariant == ThemeVariant.Dark);
            var palette = dark ? DarkColors : Colors;
            for (int i = 0; i < palette.Length; i++)
            {
                var button = (Button)swatches.Children[i];
                button.Background = Brush.Parse(palette[i]);
                button.Foreground = dark ? Brushes.Black : Brushes.White;
                ToolTip.SetTip(button, palette[i]);
                Avalonia.Automation.AutomationProperties.SetName(button, palette[i]);
            }
        }
        theme.SelectionChanged += (_, _) => UpdateSwatches();
        UpdateSwatches();
        var message = Note("Theme applies to the form. Accent colour is local to this session.");
        var apply = ActionButton("Apply", () =>
        {
            try
            {
                editor.SetAppearance(name.Text?.Trim() ?? "", (string)icon.SelectedItem!, (string)theme.SelectedItem!);
                accent = pendingAccent;
                RenderEditor();
                dialog.Close();
            }
            catch (FormatException error) { message.Text = error.Message; }
        });
        apply.Classes.Add("primary");
        body.Children.Add(Heading("Appearance"));
        body.Children.Add(Labeled("Title", name));
        body.Children.Add(Pair(Labeled("Icon", icon), Labeled("Theme", theme)));
        body.Children.Add(Labeled("Preview accent", swatches));
        body.Children.Add(message);
        body.Children.Add(Pair(ActionButton("Cancel", dialog.Close), apply));
        dialog.Opened += (_, _) => { name.Focus(); name.SelectAll(); };
        await dialog.ShowDialog(this);
    }
}
