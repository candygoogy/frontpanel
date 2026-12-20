using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Frontpanel.Core;

namespace Frontpanel.Desktop;

public sealed partial class StartScreen : UserControl
{
    private string settings = "";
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

    private void CountArguments()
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
            ArgumentCount.Text = count == 1 ? "1 argument · Preview only" : $"{count} arguments · Preview only";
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

    private string[] ReadRecent()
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

    private void ShowRecent()
    {
        RecentFiles.Children.Clear();
        foreach (var path in ReadRecent())
        {
            var content = new Grid { ColumnDefinitions = new ColumnDefinitions("2*,3*"), ColumnSpacing = 18 };
            var file = new TextBlock { Text = Path.GetFileName(path), TextTrimming = TextTrimming.CharacterEllipsis };
            var folder = new TextBlock { Text = Path.GetDirectoryName(path), Classes = { "muted" },
                TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(folder, 1);
            content.Children.Add(file);
            content.Children.Add(folder);
            var button = new Button { Content = content, HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch };
            ToolTip.SetTip(button, path);
            Avalonia.Automation.AutomationProperties.SetName(button, path);
            button.Click += (_, _) => Open?.Invoke(path);
            RecentFiles.Children.Add(button);
        }
        RecentSection.IsVisible = RecentFiles.Children.Count != 0;
    }
}
