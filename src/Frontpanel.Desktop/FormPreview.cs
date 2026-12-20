using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Frontpanel.Core;

namespace Frontpanel.Desktop;

internal sealed class DotGrid : Control
{
    private static readonly IBrush Dot = Brush.Parse("#282e35");

    public override void Render(DrawingContext context)
    {
        for (int x = 9; x < Bounds.Width; x += 18)
        for (int y = 9; y < Bounds.Height; y += 18)
            context.DrawEllipse(Dot, null, new Point(x, y), 0.9, 0.9);
    }
}

internal sealed class FormPreview : StackPanel
{
    private readonly EditorSession session;
    private readonly bool preview;
    private readonly Dictionary<string, Border> boxes = new();
    private readonly Dictionary<string, Control> inputs = new();
    private readonly FormLayout layout;
    private string? selected;
    private (int Row, int Column)? target;
    private Border? guide;
    private readonly IBrush highlight;
    public event Action<int>? SelectToken;
    public event Action<string?>? HoverField;
    public event Action? ValuesChanged;
    public event Action<string>? Moved;
    public event Action<string>? Error;

    public FormPreview(EditorSession session, bool preview, IBrush accent, bool dark, Control? prompt = null)
    {
        highlight = Brush.Parse(dark ? "#65c8aa" : "#3855e5");
        this.session = session;
        this.preview = preview;
        var body = new StackPanel { Margin = new Thickness(14, 12), Spacing = 2 };
        Children.Add(body);
        var rows = session.Design.Rows;
        for (int i = 0; i < rows.Length; i++)
        {
            var row = new Grid { ColumnSpacing = 6, RowSpacing = 2 };
            foreach (var id in rows[i])
                row.Children.Add(CreateBox(session.Design.Fields.Single(f => f.Id == id), accent));
            body.Children.Add(row);
        }
        if (rows.Length == 0)
            body.Children.Add(prompt ?? new TextBlock
            {
                Text = preview ? "No fields yet." : "Select an argument above to turn it into a form field.",
                Margin = new Thickness(16, 24), TextWrapping = TextWrapping.Wrap, Classes = { "note" }
            });
        layout = new FormLayout(body, session, !preview);
        SizeChanged += (_, e) =>
        {
            if (layout.Resize(e.NewSize.Width) && !preview && rows.Any(row => row.Length == 2))
                Dispatcher.UIThread.Post(RevealSelection, DispatcherPriority.Loaded);
        };
        AddHandler(KeyDownEvent, OnMoveKey, RoutingStrategies.Tunnel);
    }

    public void RevealSelection()
    {
        if (selected != null) boxes[selected].BringIntoView();
    }

    public void SetOutput(string id, string value)
    {
        if (inputs.GetValueOrDefault(id) is TextBox input) input.Text = value;
    }

    public void FocusField(string id)
    {
        if (inputs.TryGetValue(id, out var input))
        {
            layout.Reveal(id);
            input.Focus();
            boxes[id].BringIntoView();
        }
    }

    public void Highlight(string? id)
    {
        selected = id;
        foreach (var (key, box) in boxes)
            box.Classes.Set("active", !preview && key == id);
    }

    public void HighlightRelated(string? id)
    {
        foreach (var (key, box) in boxes)
            box.Classes.Set("related", key == id);
    }

    internal static Grid WithSelectionRail(Control content)
    {
        var grid = new Grid();
        grid.Children.Add(content);
        grid.Children.Add(new Border { Classes = { "selectionRail" }, IsHitTestVisible = false,
            HorizontalAlignment = HorizontalAlignment.Left, Width = 3, Margin = new Thickness(0, 5),
            CornerRadius = new CornerRadius(2) });
        return grid;
    }

    private Border CreateBox(Field field, IBrush accent)
    {
        var id = field.Id;
        var title = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        title.Children.Add(new TextBlock { Text = field.Label, Classes = { "fieldLabel" }, FontWeight = FontWeight.SemiBold,
            TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center });
        if (!preview)
        {
            var grip = new Border
            {
                Background = Brushes.Transparent, Width = 24, Height = 22, Tag = "grip-" + id,
                Cursor = new Cursor(StandardCursorType.SizeAll),
                Child = new PathIcon { Width = 10, Height = 16, Classes = { "grip" },
                    Data = Geometry.Parse("M0 0h3v3H0Z M6 0h3v3H6Z M0 6h3v3H0Z M6 6h3v3H6Z M0 12h3v3H0Z M6 12h3v3H6Z") }
            };
            ToolTip.SetTip(grip, "Drag to move or pair. Alt+Up/Down moves, Alt+Left/Right splits or pairs.");
            Grid.SetColumn(grip, 1);
            title.Children.Add(grip);
            WireDrag(grip, id);
        }
        var content = new StackPanel { Spacing = 5, Margin = new Thickness(11, 7) };
        content.Children.Add(title);
        content.Children.Add(CreateInput(field, accent));
        if (!preview && field.ShowWhen is { } rule)
        {
            var source = session.Design.Fields.Single(f => f.Id == rule.Field);
            var match = source.Kind == "checkbox" ? (rule.Value == "true" ? "checked" : "unchecked") : rule.Value;
            var hint = new TextBlock { Text = $"When {source.Label} = {match}", Classes = { "note" },
                TextWrapping = TextWrapping.NoWrap, TextTrimming = TextTrimming.CharacterEllipsis };
            ToolTip.SetTip(hint, hint.Text);
            content.Children.Add(hint);
        }
        AutomationProperties.SetName(inputs[id], field.Label);
        var box = new Border
        {
            Child = preview ? content : WithSelectionRail(content), Tag = id, Classes = { "fieldBox" },
            BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8)
        };
        void Select()
        {
            if (!preview && selected != id) SelectToken?.Invoke(session.Position(id));
        }
        box.AddHandler(PointerPressedEvent, (_, _) => Select(), RoutingStrategies.Tunnel);
        box.GotFocus += (_, _) => Select();
        if (!preview)
        {
            box.PointerEntered += (_, _) => HoverField?.Invoke(id);
            box.PointerExited += (_, _) => HoverField?.Invoke(null);
        }
        boxes.Add(id, box);
        return box;
    }

    private void Change(string id, string value, object? edit = null)
    {
        session.SetValue(id, value, edit);
        if (preview) layout.Refresh();
        ValuesChanged?.Invoke();
    }

    private Control CreateInput(Field field, IBrush accent)
    {
        string id = field.Id, value = session.Value(id);
        if (field.Kind == "choice")
        {
            var list = new ComboBox { ItemsSource = field.Options, SelectedItem = value };
            list.SelectionChanged += (_, _) =>
            {
                if (list.SelectedItem is string option) Change(id, option);
            };
            inputs[id] = list;
            var host = new Grid { Children = { list } };
            FormControls.ConnectChoice(host, list, field.Options!, field.Label, target => inputs[id] = target);
            return host;
        }
        if (field.Kind == "checkbox")
        {
            int position = session.Position(id);
            var check = new CheckBox { Content = position >= 0 && session.Design.Arguments[position] is Argument.Conditional
                ? session.Token(position) : "Enabled", IsChecked = value == "true" };
            check.IsCheckedChanged += (_, _) => Change(id, check.IsChecked == true ? "true" : "false");
            return inputs[id] = check;
        }
        if (field.Kind == "integer") return CreateSlider(field, accent);

        var text = new TextBox { Text = value };
        inputs.Add(id, text);
        object group = new();
        text.LostFocus += (_, _) => group = new();
        text.PropertyChanged += (_, e) =>
        {
            if (e.Property != TextBox.TextProperty) return;
            if (text.Text?.IndexOfAny(['\0', '\r', '\n']) >= 0)
            {
                text.Text = session.Value(id);
                Error?.Invoke("Enter a single argument without newlines or NUL.");
                return;
            }
            Change(id, text.Text ?? "", group);
        };
        if (field.Kind == "text") return text;
        void Choose(string path)
        {
            try
            {
                session.SetFile(id, path);
                group = new();
                text.Text = path;
                group = new();
            }
            catch (ArgumentException ex) { Error?.Invoke(ex.Message); }
        }
        if (field.Kind == "openFile")
        {
            DragDrop.SetAllowDrop(text, true);
            text.AddHandler(DragDrop.DragOverEvent, (_, e) =>
            {
                e.DragEffects = e.DataTransfer.TryGetFiles() is { } files && files.Take(2).Count() == 1
                    ? DragDropEffects.Copy : DragDropEffects.None;
                e.Handled = true;
            }, RoutingStrategies.Bubble, handledEventsToo: true);
            text.AddHandler(DragDrop.DropEvent, (_, e) =>
            {
                e.Handled = true;
                if (e.DataTransfer.TryGetFiles()?.Take(2).ToArray() is [IStorageFile file] &&
                    file.TryGetLocalPath() is string path) Choose(path);
                else Error?.Invoke("Drop one local file.");
            }, RoutingStrategies.Bubble, handledEventsToo: true);
        }
        var browse = new Button();
        FormControls.ConnectPath(text, browse, field.Label, field.Kind == "saveFile");
        browse.Click += async (_, _) =>
        {
            try
            {
                var storage = TopLevel.GetTopLevel(this)!.StorageProvider;
                var file = field.Kind == "openFile"
                    ? (await storage.OpenFilePickerAsync(new() { Title = field.Label })).FirstOrDefault()
                    : await storage.SaveFilePickerAsync(new() { Title = field.Label, ShowOverwritePrompt = false });
                using (file)
                {
                    if (file?.TryGetLocalPath() is string path) Choose(path);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
            {
                Error?.Invoke(ex.Message);
            }
        };
        return WithSide(text, browse);
    }

    private Control CreateSlider(Field field, IBrush accent)
    {
        var id = field.Id;
        var slider = new Slider
        {
            Minimum = field.Min!.Value, Maximum = field.Max!.Value,
            TickFrequency = 1, IsSnapToTickEnabled = true, SmallChange = 1, Foreground = accent,
            Value = int.Parse(session.Value(id), CultureInfo.InvariantCulture)
        };
        slider.Resources["AccentInk"] = accent;
        inputs.Add(id, slider);
        var number = new TextBox { Text = session.Value(id), Foreground = accent };
        object? drag = null;
        object typing = new();
        bool syncing = false;
        slider.AddHandler(PointerPressedEvent, (_, _) => drag = new(), RoutingStrategies.Tunnel);
        slider.AddHandler(PointerReleasedEvent, (_, _) => drag = null, RoutingStrategies.Bubble, true);
        slider.ValueChanged += (_, _) =>
        {
            if (syncing) return;
            syncing = true;
            number.Text = Math.Round(slider.Value).ToString(CultureInfo.InvariantCulture);
            Change(id, number.Text, drag);
            syncing = false;
        };
        number.PropertyChanged += (_, e) =>
        {
            if (syncing || e.Property != TextBox.TextProperty) return;
            if (int.TryParse(number.Text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int n)
                && n >= field.Min && n <= field.Max)
            {
                syncing = true;
                slider.Value = n;
                Change(id, n.ToString(CultureInfo.InvariantCulture), typing);
                syncing = false;
            }
            else Error?.Invoke($"Enter a number from {field.Min} to {field.Max}.");
        };
        number.LostFocus += (_, _) =>
        {
            if (TopLevel.GetTopLevel(this) == null || session.Position(id) < 0) return;
            syncing = true;
            number.Text = session.Value(id);
            syncing = false;
            typing = new();
            ValuesChanged?.Invoke();
        };
        var scale = new StackPanel();
        scale.Children.Add(slider);
        scale.Children.Add(WithSide(new TextBlock { Text = field.Min.ToString(), Classes = { "note" } },
            new TextBlock { Text = field.Max.ToString(), Classes = { "note" } }));
        var stepper = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(14, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Top, Children = { number } };
        FormControls.ConnectSlider(slider, number, scale, stepper, field.Label);
        return WithSide(scale, stepper);
    }

    internal static Grid WithSide(Control main, Control side)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        Grid.SetColumn(side, 1);
        grid.Children.Add(main);
        grid.Children.Add(side);
        return grid;
    }

    private void OnMoveKey(object? sender, KeyEventArgs e)
    {
        if (preview || selected == null || e.KeyModifiers != KeyModifiers.Alt) return;
        var rows = session.Design.Rows;
        int row = Array.FindIndex(rows, r => r.Contains(selected));
        if (row < 0) return;
        switch (e.Key)
        {
            case Key.Up: session.Shift(selected, -1); break;
            case Key.Down: session.Shift(selected, 1); break;
            case Key.Right when row > 0: session.Move(selected, row - 1, 1); break;
            case Key.Left when rows[row].Length == 2:
                session.Move(selected, rows[row][0] == selected ? row : row + 1, 0);
                break;
            default: return;
        }
        e.Handled = true;
        Moved?.Invoke(selected);
    }

    private void WireDrag(Border grip, string id)
    {
        grip.PointerPressed += (_, e) =>
        {
            if (e.GetCurrentPoint(grip).Properties.IsLeftButtonPressed) e.Pointer.Capture(grip);
        };
        grip.PointerMoved += (_, e) =>
        {
            if (e.Pointer.Captured != grip) return;
            ClearGuide();
            foreach (var (other, box) in boxes)
            {
                if (id == other) continue;
                var p = e.GetPosition(box);
                if (!new Rect(box.Bounds.Size).Contains(p)) continue;
                var rows = session.Design.Rows;
                int row = Array.FindIndex(rows, r => r.Contains(other));
                var fraction = p.Y / box.Bounds.Height;
                bool pair = rows[row].Length == 1 && fraction is > 0.25 and < 0.75;
                target = pair ? (row, 1) : (row + (fraction > 0.5 ? 1 : 0), 0);
                guide = box;
                box.BorderBrush = highlight;
                box.BorderThickness = pair ? new Thickness(2) :
                    fraction <= 0.5 ? new Thickness(0, 3, 0, 0) : new Thickness(0, 0, 0, 3);
                break;
            }
        };
        grip.PointerReleased += (_, e) =>
        {
            if (e.Pointer.Captured != grip) return;
            var destination = target;
            e.Pointer.Capture(null);
            if (destination is not { } drop) return;
            session.Move(id, drop.Row, drop.Column);
            Moved?.Invoke(id);
        };
        grip.PointerCaptureLost += (_, _) => ClearGuide();
    }

    private void ClearGuide()
    {
        if (guide != null)
        {
            guide.BorderThickness = new Thickness(1);
            guide.ClearValue(Border.BorderBrushProperty);
            guide = null;
        }
        target = null;
    }
}
