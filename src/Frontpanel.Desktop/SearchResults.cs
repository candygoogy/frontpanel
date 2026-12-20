using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace Frontpanel.Desktop;

// Keep the caret in the query while the user moves through matching rows.
internal sealed class SearchResults
{
    private readonly List<(Button Row, Action Invoke)> matches = [];
    private int selected;

    public TextBox Search { get; }
    public StackPanel Rows { get; } = new() { Spacing = 3, Margin = new Thickness(0, 0, 16, 0) };
    public ScrollViewer View { get; }

    public SearchResults(string prompt, double height)
    {
        Search = new TextBox { PlaceholderText = prompt };
        AutomationProperties.SetName(Search, prompt);
        View = new ScrollViewer { Height = height, Content = Rows,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        Search.AddHandler(InputElement.KeyDownEvent, Navigate, RoutingStrategies.Tunnel);
        Search.GotFocus += (_, _) => Highlight(true);
        Search.LostFocus += (_, _) => Highlight(false);
    }

    public void Clear()
    {
        matches.Clear();
        AutomationProperties.SetHelpText(Search, "");
        selected = 0;
        Rows.Children.Clear();
        View.ScrollToHome();
    }

    public void Register(Button row, Action invoke)
    {
        row.Click += (_, _) => invoke();
        matches.Add((row, invoke));
        if (matches.Count == 1 && Search.IsFocused) Highlight(true);
    }

    private void Highlight(bool active)
    {
        if (matches.Count == 0) return;
        var row = matches[selected].Row;
        row.Classes.Set("active", active);
        if (active) AutomationProperties.SetHelpText(Search, AutomationProperties.GetName(row));
    }

    private void Navigate(object? sender, KeyEventArgs e)
    {
        if (matches.Count == 0 || e.KeyModifiers != KeyModifiers.None) return;
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            matches[selected].Invoke();
        }
        else if (e.Key is Key.Down or Key.Up)
        {
            e.Handled = true;
            Highlight(false);
            selected = Math.Clamp(selected + (e.Key == Key.Down ? 1 : -1), 0, matches.Count - 1);
            Highlight(true);
            matches[selected].Row.BringIntoView();
        }
    }
}
