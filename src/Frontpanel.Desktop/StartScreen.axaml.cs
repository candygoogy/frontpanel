using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Frontpanel.Core;

namespace Frontpanel.Desktop;

public sealed partial class StartScreen : UserControl
{
    private string settings = "";
    internal ToolProfiles? Profiles { get; set; }
    internal event Action<string>? Import;
    internal event Action<string?>? Open;
    internal event Action? Example;

    public StartScreen()
    {
        InitializeComponent();
        OpenDesign.Click += (_, _) => Open?.Invoke(null);
        TryExample.Click += (_, _) => Example?.Invoke();
        ImportCommand.Click += (_, _) => Submit();
        ClearRecent.Click += (_, _) =>
        {
            try
            {
                File.Delete(settings);
                ShowRecent();
                Problem.IsVisible = false;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                ShowError("Could not clear the list. " + ex.Message);
            }
        };
        CommandInput.PropertyChanged += (_, e) =>
        {
            if (e.Property == TextBox.TextProperty) CountArguments();
        };
        CountArguments();
    }

    internal void CountArguments()
    {
        Problem.IsVisible = false;
        Arguments.Children.Clear();
        string text = CommandInput.Text ?? "";
        ArgumentCount.Text = "Import won’t run the command.";
        if (string.IsNullOrWhiteSpace(text)) return;
        try
        {
            var command = CommandLine.Parse(text);
            int count = command.Arguments.Length;
            Arguments.Children.Add(new TextBlock { Text = command.PortableTool, Foreground = Brush.Parse("#72e8c1") });
            foreach (var range in command.ArgumentRanges.Take(24))
            {
                var argument = new TextBlock { Text = text[range] };
                ToolTip.SetTip(argument, argument.Text);
                Arguments.Children.Add(argument);
            }
            if (count > 24) Arguments.Children.Add(new TextBlock { Text = $"+{count - 24} more" });
            int suggestions = FieldSuggestions.Find(EditorSession.ImportedDesign(command), Profiles).Count;
            ArgumentCount.Text = (count == 1 ? "1 argument" : $"{count} arguments") +
                (suggestions == 0 ? "" : suggestions == 1 ? " · 1 suggestion" : $" · {suggestions} suggestions") +
                " · Local recovery after import";
        }
        catch (FormatException) { ArgumentCount.Text = "Check your command"; }
    }

    internal void Submit()
    {
        try { Import?.Invoke(CommandInput.Text ?? ""); }
        catch (FormatException ex)
        {
            ShowError(string.IsNullOrWhiteSpace(CommandInput.Text) ? "Paste a command or try the example." : ex.Message);
            CommandInput.Focus();
        }
    }

    internal void ShowError(string message)
    {
        Problem.Text = message;
        Problem.IsVisible = true;
    }

    internal void Configure(string home)
    {
        settings = Path.Combine(home, "recent.json");
        ShowRecent();
    }

    internal string[] ReadRecent()
    {
        try
        {
            if (File.Exists(settings))
                return (JsonSerializer.Deserialize<string[]>(File.ReadAllText(settings)) ?? [])
                    .Where(p => !string.IsNullOrEmpty(p) && Path.IsPathFullyQualified(p) && !p.Any(char.IsControl))
                    .Distinct(StringComparer.OrdinalIgnoreCase).Take(5).ToArray();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
        return [];
    }

    internal void Remember(string path)
    {
        try
        {
            var recent = ReadRecent().Prepend(path).Distinct(StringComparer.OrdinalIgnoreCase).Take(5);
            Directory.CreateDirectory(Path.GetDirectoryName(settings)!);
            File.WriteAllText(settings, JsonSerializer.Serialize(recent));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // History is optional. A read-only profile must never block open or save.
        }
    }

    internal void ShowRecent()
    {
        RecentFiles.Children.Clear();
        foreach (var path in ReadRecent())
        {
            var content = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,2*,3*,Auto"), ColumnSpacing = 12 };
            content.Children.Add(new Avalonia.Controls.Shapes.Path
            {
                Classes = { "glyph" }, Data = Geometry.Parse("M3 1H10L15 6V17H3Z M10 1V6H15 M6 10H12 M6 13H10")
            });
            var file = new TextBlock { Text = Path.GetFileName(path), TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center, FontWeight = FontWeight.Medium };
            var folder = new TextBlock { Text = Path.GetDirectoryName(path), Classes = { "muted" },
                TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
            var arrow = new Avalonia.Controls.Shapes.Path { Classes = { "glyph" }, Data = Geometry.Parse("M7 4L12 9L7 14") };
            Grid.SetColumn(file, 1);
            Grid.SetColumn(folder, 2);
            Grid.SetColumn(arrow, 3);
            content.Children.Add(file);
            content.Children.Add(folder);
            content.Children.Add(arrow);
            var button = new Button { Content = content, Classes = { "recent" }, HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch };
            ToolTip.SetTip(button, path);
            Avalonia.Automation.AutomationProperties.SetName(button, path);
            button.Click += (_, _) => Open?.Invoke(path);
            RecentFiles.Children.Add(button);
        }
        RecentSection.IsVisible = RecentFiles.Children.Count != 0;
    }
}
