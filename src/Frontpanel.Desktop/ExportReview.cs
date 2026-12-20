using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Frontpanel.Core;

namespace Frontpanel.Desktop;

internal static class ExportReview
{
    private static readonly IBrush Muted = Brush.Parse("#aab5c2");
    private static readonly IBrush Accent = Brush.Parse("#78e7c4");
    private static readonly IBrush Warning = Brush.Parse("#f4c783");
    private static readonly IBrush Line = Brush.Parse("#2a3139");
    private static readonly IBrush Header = Brush.Parse("#20252b");
    private static readonly FontFamily Mono = new("Consolas");

    public static void Populate(Project project, StackPanel review, TextBlock hint, bool exact)
    {
        review.Children.Clear();
        var labels = project.Fields.ToDictionary(f => f.Id, f => f.Label);
        bool hasPath = false;
        if (exact) AddHeader("Type", "Field", "Exact value");
        else
        {
            var literals = project.Arguments.OfType<Argument.Literal>().Select(a => a.Value).ToArray();
            if (literals.Length > 0) AddGroup("Fixed arguments", literals);
        }

        foreach (var argument in project.Arguments)
        {
            if (exact && argument is Argument.Literal literal)
                AddValue("Fixed", "", JsonSerializer.Serialize(literal.Value), IsPath(literal.Value));
            if (argument is Argument.Reference { Prefix: { } prefix } reference)
            {
                if (exact) AddValue("Prefix", labels[reference.Field], JsonSerializer.Serialize(prefix), false);
                else AddGroup($"Prefix · {labels[reference.Field]}", [prefix]);
            }
            if (argument is Argument.Conditional group)
            {
                string label = labels[group.When];
                if (exact) AddValue("Switch", label, JsonSerializer.Serialize(group.Tokens), group.Tokens.Any(IsPath));
                else AddGroup($"Switch · {label}", group.Tokens);
            }
        }

        bool firstField = true;
        foreach (var field in project.Fields)
        {
            bool hasDefault = field.Default.ValueKind != JsonValueKind.Undefined;
            if (!hasDefault && field.Options == null) continue;
            bool stringValue = field.Default.ValueKind == JsonValueKind.String;
            bool path = stringValue && IsPath(field.Default.GetString()!);
            bool pathOption = field.Options?.Any(IsPath) == true;
            if (exact)
            {
                if (hasDefault) AddValue("Default", field.Label, field.Default.GetRawText(), path);
                if (field.Options != null) AddValue("Options", field.Label, JsonSerializer.Serialize(field.Options), pathOption);
            }
            else
            {
                if (firstField) AddHeader("Field", "Default", "Options");
                firstField = false;
                string value = !hasDefault ? "–" : stringValue ? Display(field.Default.GetString()!) : field.Default.GetRawText();
                string options = field.Options == null ? "–" : string.Join(" · ", field.Options.Select(Display));
                AddRow(Cell(field.Label), Cell(value, path ? Warning : Accent, true),
                    Cell(options, pathOption ? Warning : Muted, true));
                hasPath |= path || pathOption;
            }
        }

        foreach (var preset in project.Presets ?? [])
        {
            if (!exact) AddHeader("Preset", "Field", "Value");
            foreach (var (id, value) in preset.Values)
                AddValue(exact ? $"Preset · {preset.Name}" : preset.Name, labels[id],
                    exact ? JsonSerializer.Serialize(value) : Display(value), IsPath(value));
        }

        if (review.Children.Count == (exact ? 1 : 0))
        {
            review.Children.Clear();
            AddRow(Cell("No fixed arguments, switches, defaults or options.", Muted));
        }
        hint.Text = hasPath
            ? "Highlighted values look like paths. Export includes the path text only. Check for secrets."
            : "Check fixed arguments, defaults, presets and options for secrets or local paths.";
        hint.Foreground = hasPath ? Warning : Muted;

        void AddHeader(string a, string b, string c) =>
            AddRow(Cell(a, Muted), Cell(b, Muted), Cell(c, Muted), header: true);

        void AddValue(string type, string label, string value, bool path)
        {
            hasPath |= path;
            AddRow(Cell(type, Muted), Cell(label), Cell(value, path ? Warning : null, true));
        }

        void AddGroup(string title, string[] items)
        {
            var group = new WrapPanel();
            foreach (string item in items)
            {
                bool path = IsPath(item);
                hasPath |= path;
                var text = Cell(Display(item), path ? Warning : null, true);
                text.Margin = new Thickness(0, 0, 12, 0);
                group.Children.Add(text);
            }
            AddRow(Cell(title, Muted), group);
        }

        void AddRow(Control first, Control? second = null, Control? third = null, bool header = false)
        {
            string columns = second == null ? "*" : third == null ? "128,*" : exact ? "19*,29*,52*" : "34*,23*,43*";
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions(columns), ColumnSpacing = 10, Children = { first } };
            if (second != null) { Grid.SetColumn(second, 1); row.Children.Add(second); }
            if (third != null) { Grid.SetColumn(third, 2); row.Children.Add(third); }
            review.Children.Add(new Border
            {
                Child = row, Background = header ? Header : null, BorderBrush = Line,
                BorderThickness = new Thickness(0, review.Children.Count == 0 ? 0 : 1, 0, 0),
                Padding = new Thickness(12, 7)
            });
        }
    }

    private static SelectableTextBlock Cell(string text, IBrush? color = null, bool mono = false)
    {
        var cell = new SelectableTextBlock { Text = text, FontSize = 13, TextWrapping = TextWrapping.Wrap };
        if (color != null) cell.Foreground = color;
        if (mono) cell.FontFamily = Mono;
        return cell;
    }

    private static string Display(string value) =>
        value.Length == 0 || value.Any(char.IsWhiteSpace) ? JsonSerializer.Serialize(value) : value;

    private static bool IsPath(string value) => Path.IsPathFullyQualified(value) || value.StartsWith('/');
}
