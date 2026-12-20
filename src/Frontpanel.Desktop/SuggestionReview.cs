using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;

namespace Frontpanel.Desktop;

public sealed partial class MainWindow
{
    private Control SuggestionPrompt()
    {
        int count = suggestions.Count;
        var panel = new StackPanel { Spacing = 8, Margin = new Thickness(10, 12, 10, 16) };
        panel.Children.Add(new TextBlock
        {
            Text = count == 1 ? "1 suggested field" : $"{count} suggested fields",
            FontSize = 17, FontWeight = FontWeight.SemiBold
        });
        var labels = Note(string.Join("  ·  ", suggestions.Values.Take(5).Select(s => s.Field.Label)) +
            (count > 5 ? $"  ·  +{count - 5}" : ""));
        labels.TextWrapping = TextWrapping.Wrap;
        labels.MaxLines = 3;
        labels.TextTrimming = TextTrimming.CharacterEllipsis;
        panel.Children.Add(labels);
        var review = ActionButton("Review fields", ReviewSuggestions);
        review.Classes.Add("primary");
        review.HorizontalAlignment = HorizontalAlignment.Left;
        review.Margin = new Thickness(0, 8, 0, 0);
        ToolTip.SetTip(review, "Review suggested fields (Ctrl+I)");
        panel.Children.Add(review);
        return panel;
    }

    private async void ReviewSuggestions()
    {
        var items = editor.Suggestions();
        if (items.Count == 0) return;
        var dialog = new Window
        {
            Title = "Suggested fields", ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Width = 712, MinWidth = 540, Height = Math.Min(580, 208 + items.Count * 56), MinHeight = 320
        };
        var body = new Grid { RowDefinitions = new RowDefinitions("Auto,*,Auto") };
        dialog.Content = body;
        var top = new StackPanel { Margin = new Thickness(22, 18, 22, 12), Spacing = 6 };
        var title = new TextBlock { Text = "Suggested fields", FontSize = 21, FontWeight = FontWeight.SemiBold };
        var tool = Note(Project.Tool);
        tool.FontFamily = "Consolas";
        tool.MaxWidth = 190;
        tool.TextTrimming = TextTrimming.CharacterEllipsis;
        ToolTip.SetTip(tool, Project.Tool);
        top.Children.Add(FormPreview.WithSide(title, tool));
        top.Children.Add(Note("Choose which arguments become controls. Unchecked arguments stay fixed."));
        body.Children.Add(top);

        var note = Note("");
        var rows = new StackPanel();
        bool updating = false;
        var checks = new List<CheckBox>();
        var all = new CheckBox { Content = "Select all", IsThreeState = false };
        var defaults = new CheckBox { Content = "Save numbers, choices and switches as defaults", IsChecked = true };
        var add = new Button { Classes = { "primary" }, MinWidth = 126 };
        var list = new ScrollViewer { Content = rows, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
        Grid.SetRow(list, 1);
        body.Children.Add(list);
        var line = Brush.Parse("#31373f");
        foreach (var item in items)
        {
            var field = item.Field;
            string type = Labels[Array.IndexOf(Kinds, field.Kind)];
            var info = new Grid { ColumnDefinitions = new ColumnDefinitions("38*,32*,30*"), ColumnSpacing = 14 };
            string argument = item.Option == null ? $"#{item.Index + 1}" : $"#{item.Index + 1}  {item.Prefix ?? item.Option}";
            string value = item.Value == "" ? "\"\"" : item.Value;
            var input = Detail(argument, field.Kind == "checkbox" ? "Switch" : value, mono: true);
            var proposed = Detail(field.Label, type);
            var reason = Note(item.Explanation);
            reason.TextTrimming = TextTrimming.CharacterEllipsis;
            reason.TextWrapping = TextWrapping.NoWrap;
            reason.VerticalAlignment = VerticalAlignment.Center;
            ToolTip.SetTip(reason, item.Explanation);
            Grid.SetColumn(proposed, 1);
            Grid.SetColumn(reason, 2);
            info.Children.Add(input);
            info.Children.Add(proposed);
            info.Children.Add(reason);
            var check = new CheckBox
            {
                Content = info, Tag = item.Index, IsChecked = item.Recommended,
                HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch
            };
            AutomationProperties.SetName(check, $"{argument}, {value}, {field.Label}, {type}, {item.Explanation}");
            checks.Add(check);
            check.IsCheckedChanged += (_, _) => Update();
            rows.Children.Add(new Border
            {
                Padding = new Thickness(22, 8), BorderBrush = line, BorderThickness = new Thickness(0, 1, 0, 0), Child = check
            });
        }

        var bottom = new StackPanel { Spacing = 6 };
        note.TextWrapping = TextWrapping.Wrap;
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        actions.Children.Add(ActionButton("Cancel", dialog.Close));
        actions.Children.Add(add);
        bottom.Children.Add(defaults);
        bottom.Children.Add(note);
        bottom.Children.Add(FormPreview.WithSide(all, actions));
        var footer = new Border { Child = bottom, Padding = new Thickness(22, 10, 22, 16),
            Background = Brush.Parse("#15191e"), BorderBrush = line, BorderThickness = new Thickness(0, 1, 0, 0) };
        Grid.SetRow(footer, 2);
        body.Children.Add(footer);

        void Update()
        {
            if (updating) return;
            int count = checks.Count(b => b.IsChecked == true);
            all.IsChecked = count == checks.Count;
            var missing = items.Where((s, i) => checks[i].IsChecked == true && s.Field.ShowWhen != null)
                .Select(s => items.FindIndex(h => h.Field.Id == s.Field.ShowWhen!.Field))
                .FirstOrDefault(i => i >= 0 && checks[i].IsChecked != true, -1);
            note.Text = missing >= 0 ? $"Select {items[missing].Field.Label} to control the dependent options."
                : "Selected text and paths are preview values only.";
            add.IsEnabled = count > 0 && missing < 0;
            add.Content = count == 1 ? "Add 1 field" : $"Add {count} fields";
            defaults.IsVisible = items.Any(s => s.Field.Kind is "choice" or "checkbox" or "integer");
        }
        all.Click += (_, _) =>
        {
            updating = true;
            foreach (var check in checks) check.IsChecked = all.IsChecked;
            updating = false;
            Update();
        };
        Update();
        add.Click += (_, _) =>
        {
            var chosen = checks.Where(c => c.IsChecked == true).Select(c => (int)c.Tag!).ToArray();
            if (chosen.Length == 0) return;
            try
            {
                editor.ApplySuggestions(chosen, defaults.IsChecked == true);
                selected = chosen[0];
                preview = false;
                RenderEditor();
                dialog.Close();
            }
            catch (FormatException error)
            {
                note.Text = error.Message;
                note.Foreground = Brush.Parse("#ff9e99");
            }
        };
        dialog.KeyDown += (_, e) => { if (e.Key == Key.Escape) dialog.Close(); };
        await dialog.ShowDialog(this);
    }

    private static StackPanel Detail(string primary, string secondary, bool mono = false)
    {
        var title = new TextBlock { Text = primary, TextTrimming = TextTrimming.CharacterEllipsis, FontWeight = FontWeight.Medium };
        var detail = Note(secondary);
        detail.TextWrapping = TextWrapping.NoWrap;
        detail.TextTrimming = TextTrimming.CharacterEllipsis;
        if (mono)
        {
            title.Foreground = Brush.Parse("#78e7c4");
            title.FontFamily = detail.FontFamily = "Consolas";
        }
        ToolTip.SetTip(title, primary);
        ToolTip.SetTip(detail, secondary);
        return new StackPanel { Spacing = 3, Children = { title, detail } };
    }
}
