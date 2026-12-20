using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Frontpanel.Core;

namespace Frontpanel.Desktop;

public sealed partial class MainWindow
{
    private async void ShowLayout(string id)
    {
        var fields = Project.Fields.ToDictionary(f => f.Id);
        var field = fields[id];
        var rows = Project.Rows;
        int index = Array.FindIndex(rows, row => row.Contains(id));
        var row = rows[index];
        int start = index, end = index;
        if (field.Section != null)
        {
            while (start > 0 && fields[rows[start - 1][0]].Section == field.Section) start--;
            while (end + 1 < rows.Length && fields[rows[end + 1][0]].Section == field.Section) end++;
        }

        var body = new StackPanel { Margin = new Thickness(22), Spacing = 14 };
        var dialog = Dialog("Layout and visibility", body);
        var section = new TextBox { Text = field.Section, PlaceholderText = "No section" };
        var labels = rows.Select((r, i) => $"{i + 1}   {string.Join(" + ", r.Select(key => fields[key].Label))}").ToArray();
        var first = new ComboBox { ItemsSource = labels[..(index + 1)], SelectedIndex = start };
        var last = new ComboBox { ItemsSource = labels[index..], SelectedIndex = end - index };
        body.Children.Add(Heading("Section"));
        body.Children.Add(Labeled("Name", section));
        body.Children.Add(Pair(Labeled("First row", first), Labeled("Last row", last)));
        body.Children.Add(Note("These rows share a collapsible heading. Clear the name to ungroup them."));

        var width = new ComboBox
        {
            ItemsSource = new[] { "Equal widths", "Wider left  ·  2 : 1", "Wider right  ·  1 : 2" },
            SelectedIndex = row.Length == 1 || fields[row[0]].Wide == fields[row[1]].Wide ? 0 : fields[row[0]].Wide ? 1 : 2
        };
        if (row.Length == 2) body.Children.Add(Labeled($"Row {index + 1} widths", width));

        body.Children.Add(new Separator());
        var title = Heading(field.Label);
        title.TextWrapping = Avalonia.Media.TextWrapping.Wrap;
        body.Children.Add(title);
        var sources = Project.Fields.Where(f => f.Id != id && f.ShowWhen == null && f.Kind is "checkbox" or "choice").ToArray();
        var dependent = Project.Fields.FirstOrDefault(f => f.ShowWhen?.Field == id);
        var repeatedLabels = sources.GroupBy(f => f.Label).Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet();
        var source = new ComboBox
        {
            ItemsSource = new[] { "Always" }.Concat(sources.Select(f =>
                repeatedLabels.Contains(f.Label) || f.Label == "Always" ? $"{f.Label} ({f.Id})" : f.Label)).ToArray(),
            SelectedIndex = Array.FindIndex(sources, f => f.Id == field.ShowWhen?.Field) + 1
        };
        var value = new ComboBox();
        string[] values = [];
        void UpdateValues()
        {
            var driver = source.SelectedIndex > 0 ? sources[source.SelectedIndex - 1] : null;
            values = driver == null ? [] : driver.Options ?? ["true", "false"];
            value.IsEnabled = driver != null;
            value.ItemsSource = driver?.Kind == "checkbox" ? ["Checked", "Unchecked"]
                : values.Select(v => v.Length == 0 ? "(empty)" : v).ToArray();
            value.SelectedIndex = driver == null ? -1 : driver.Id == field.ShowWhen?.Field
                ? Array.IndexOf(values, field.ShowWhen.Value) : 0;
        }
        source.SelectionChanged += (_, _) => UpdateValues();
        UpdateValues();
        if (field.Kind is "openFile" or "saveFile")
            body.Children.Add(Note("File pickers stay visible so paths can always be corrected."));
        else if (dependent != null)
            body.Children.Add(Note($"Always visible. This field controls the visibility of {dependent.Label}."));
        else if (sources.Length == 0)
            body.Children.Add(Note("Add a checkbox or a choice to control when this field appears."));
        else
        {
            body.Children.Add(Pair(Labeled("Show when", source), Labeled("Equals", value)));
            body.Children.Add(Note(field.ShowWhen?.Option is { } option
                ? $"Studio omits {option} when this field is hidden. Choose Always to remove the condition."
                : "Hidden fields keep their values in the command. Test this rule in Preview."));
        }

        var error = Note("");
        error.IsVisible = false;
        body.Children.Add(error);
        var apply = ActionButton("Apply", () =>
        {
            if (first.SelectedIndex < 0 || last.SelectedIndex < 0 || width.SelectedIndex < 0 ||
                source.SelectedIndex < 0 || (source.SelectedIndex > 0 && value.SelectedIndex < 0))
            {
                error.Text = "Choose a value for each layout setting.";
                error.IsVisible = true;
                return;
            }
            try
            {
                var rule = source.SelectedIndex > 0
                    ? new VisibilityRule(sources[source.SelectedIndex - 1].Id, values[value.SelectedIndex], field.ShowWhen?.Option) : null;
                editor.SetLayout(id, first.SelectedIndex, index + last.SelectedIndex, section.Text, width.SelectedIndex - 1, rule);
                dialog.Close();
                AfterMove(id);
            }
            catch (FormatException ex)
            {
                error.Text = ex.Message;
                error.IsVisible = true;
            }
        });
        apply.Classes.Add("primary");
        body.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8,
            HorizontalAlignment = HorizontalAlignment.Right, Children = { ActionButton("Cancel", dialog.Close), apply } });
        await dialog.ShowDialog(this);
    }
}
