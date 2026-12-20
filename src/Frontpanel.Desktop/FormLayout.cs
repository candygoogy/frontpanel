using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Frontpanel.Core;

namespace Frontpanel.Desktop;

// Both the generated XAML and Studio supply one grid per design row, in layout order.
internal sealed class FormLayout
{
    private sealed class Section(string name, Control header, PathIcon arrow)
    {
        public Control Header { get; } = header;
        public bool HasVisibleRows { get; set; }
        public Separator? End { get; set; }
        public bool Collapsed { get; private set; }

        public void Collapse(bool value)
        {
            Collapsed = value;
            AutomationProperties.SetName(Header, $"{(value ? "Expand" : "Collapse")} {name}");
            arrow.Data = Geometry.Parse(value ? "M0 0L6 6 0 12V9L3 6 0 3Z" : "M0 0L6 6 12 0H9L6 3 3 0Z");
            arrow.Width = value ? 6 : 12;
            arrow.Height = value ? 12 : 6;
        }
    }

    private sealed class Row(Grid grid, Field[] fields, Section? section)
    {
        public Grid Grid { get; } = grid;
        public Field[] Fields { get; } = fields;
        public Section? Section { get; } = section;
        public (bool Pair, bool Stack)? Shape { get; set; }
    }

    private readonly RunSource source;
    private readonly bool designer;
    private readonly List<Row> rows = new();
    private readonly List<Section> sections = new();
    private bool wide;

    public FormLayout(StackPanel host, RunSource source, bool designer)
    {
        this.source = source;
        this.designer = designer;
        var grids = host.Children.OfType<Grid>().ToArray();
        var fields = source.Design.Fields.ToDictionary(f => f.Id);
        Section? section = null;
        string? previous = null;
        int offset = 0;
        for (int i = 0; i < grids.Length; i++)
        {
            var members = source.Design.Rows[i].Select(id => fields[id]).ToArray();
            var name = members[0].Section;
            if (name != previous)
            {
                if (name != null)
                {
                    section = CreateSection(name);
                    sections.Add(section);
                    host.Children.Insert(i + offset++, section.Header);
                }
                else if (section != null)
                {
                    section.End = new Separator { Margin = new Thickness(12, 4), Opacity = 0.35 };
                    host.Children.Insert(i + offset++, section.End);
                    section = null;
                }
                previous = name;
            }
            rows.Add(new Row(grids[i], members, section));
        }
        Refresh();
    }

    private Section CreateSection(string name)
    {
        var title = new TextBlock { Text = name, FontWeight = FontWeight.SemiBold, FontSize = 15, MaxWidth = 240,
            TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        var line = new Separator { Opacity = 0.5, Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        var bar = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,Auto,*") };
        var arrow = new PathIcon { IsVisible = !designer, Margin = new Thickness(0, 0, 10, 0) };
        bar.Children.Add(arrow);
        Grid.SetColumn(title, 1);
        Grid.SetColumn(line, 2);
        bar.Children.Add(title);
        bar.Children.Add(line);
        Control header = bar;
        if (designer) bar.Margin = new Thickness(12, 12, 12, 5);
        else
            header = new Button { Content = bar, Classes = { "flat" }, Padding = new Thickness(8, 4),
                HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch };
        var section = new Section(name, header, arrow);
        ToolTip.SetTip(header, name);
        if (header is Button toggle)
        {
            section.Collapse(false);
            toggle.Click += (_, _) =>
            {
                section.Collapse(!section.Collapsed);
                Refresh();
            };
        }
        return section;
    }

    public bool Resize(double width)
    {
        if (wide == (width >= 600)) return false;
        wide = width >= 600;
        Refresh();
        return true;
    }

    public void Reveal(string id)
    {
        var section = rows.FirstOrDefault(row => row.Fields.Any(f => f.Id == id))?.Section;
        if (section?.Collapsed != true) return;
        section.Collapse(false);
        Refresh();
    }

    public void Refresh()
    {
        foreach (var section in sections) section.HasVisibleRows = false;

        foreach (var row in rows)
        {
            var grid = row.Grid;
            int count = 0;
            for (int i = 0; i < row.Fields.Length; i++)
            {
                var rule = row.Fields[i].ShowWhen;
                bool visible = designer || rule == null || source.Value(rule.Field) == rule.Value;
                grid.Children[i].IsVisible = visible;
                if (visible) count++;
            }
            if (count > 0 && row.Section != null) row.Section.HasVisibleRows = true;
            grid.IsVisible = count > 0 && row.Section?.Collapsed != true;
            if (row.Fields.Length != 2) continue;
            bool pair = count == 2 && wide;
            bool stack = count == 2 && !wide;
            if (row.Shape == (pair, stack)) continue;
            row.Shape = (pair, stack);
            var columns = row.Fields[0].Wide == row.Fields[1].Wide ? "*,*" : row.Fields[0].Wide ? "2*,*" : "*,2*";
            grid.ColumnDefinitions = new ColumnDefinitions(pair ? columns : "*");
            grid.RowDefinitions = new RowDefinitions(stack ? "Auto,Auto" : "Auto");
            Grid.SetRow(grid.Children[1], stack ? 1 : 0);
            Grid.SetColumn(grid.Children[1], pair ? 1 : 0);
        }

        foreach (var section in sections)
        {
            section.Header.IsVisible = section.HasVisibleRows;
            if (section.End != null) section.End.IsVisible = section.HasVisibleRows && !section.Collapsed;
        }
    }
}
