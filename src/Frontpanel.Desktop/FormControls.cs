using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using PathShape = Avalonia.Controls.Shapes.Path;

namespace Frontpanel.Desktop;

// Shared by Studio and generated apps. The menu, slider and path remain the value sources.
internal static class FormControls
{
    public static void ConnectChoice(Grid host, ComboBox menu, string[] options, string label,
        Action<Control>? focusTarget = null)
    {
        if (options.Length is not (2 or 3) || options.Any(s => string.IsNullOrWhiteSpace(s) || s.Length > 20))
            return;

        var choices = new UniformGrid { Rows = 1, Columns = options.Length, ColumnSpacing = 3 };
        var frame = new Border { Child = choices, Classes = { "segments" }, IsVisible = false };
        host.Children.Add(frame);
        var buttons = new RadioButton[options.Length];
        for (int i = 0; i < options.Length; i++)
        {
            int index = i;
            var button = new RadioButton { Content = options[i], Classes = { "segment" } };
            AutomationProperties.SetName(button, $"{label}, {options[i]}");
            button.IsCheckedChanged += (_, _) =>
            {
                if (button.IsChecked == true) menu.SelectedIndex = index;
            };
            button.KeyDown += (_, e) =>
            {
                if (e.KeyModifiers != KeyModifiers.None) return;
                int next = e.Key switch
                {
                    Key.Left or Key.Up => (index + options.Length - 1) % options.Length,
                    Key.Right or Key.Down => (index + 1) % options.Length,
                    Key.Home => 0,
                    Key.End => options.Length - 1,
                    _ => -1
                };
                if (next < 0) return;
                buttons[next].Focus();
                menu.SelectedIndex = next;
                e.Handled = true;
            };
            choices.Children.Add(button);
            buttons[i] = button;
        }

        void Sync()
        {
            if (menu.SelectedIndex < 0) return;
            var selected = buttons[menu.SelectedIndex];
            selected.IsChecked = true;
            focusTarget?.Invoke(frame.IsVisible ? selected : menu);
        }

        menu.SelectionChanged += (_, _) => Sync();
        double required = 0;
        host.SizeChanged += (_, e) =>
        {
            if (required == 0)
            {
                var face = new Typeface(menu.FontFamily, weight: FontWeight.Medium);
                double widest = options.Max(s => new FormattedText(s, CultureInfo.CurrentCulture,
                    FlowDirection.LeftToRight, face, 13, Brushes.Black).WidthIncludingTrailingWhitespace);
                required = 8 + (options.Length - 1) * 3 + options.Length * Math.Max(62, Math.Ceiling(widest) + 22);
            }
            bool fits = e.NewSize.Width >= required;
            if (frame.IsVisible == fits) return;
            bool focused = host.IsKeyboardFocusWithin;
            frame.IsVisible = fits;
            menu.IsVisible = !fits;
            Sync();
            if (focused && menu.SelectedIndex >= 0)
            {
                Control target = fits ? buttons[menu.SelectedIndex] : menu;
                target.Focus();
            }
        };
        Sync();
    }

    public static void ConnectSlider(Slider slider, TextBox number, StackPanel scale, StackPanel stepper, string label)
    {
        slider.Classes.Add("precision");
        scale.Children.Insert(1, new ScaleTicks(slider.Maximum - slider.Minimum));
        number.Classes.Add("stepValue");
        int digits = Math.Max(slider.Minimum.ToString(CultureInfo.InvariantCulture).Length,
            slider.Maximum.ToString(CultureInfo.InvariantCulture).Length);
        number.Width = Math.Max(50, digits * 8 + 8);
        AutomationProperties.SetName(number, label + " value");
        var less = Step("−", "Decrease", -1);
        var more = Step("+", "Increase", 1);
        stepper.Children.Insert(0, less);
        stepper.Children.Add(more);
        slider.ValueChanged += (_, _) => UpdateLimits();
        UpdateLimits();

        Button Step(string symbol, string action, int delta)
        {
            var button = new Button { Content = symbol, Classes = { "step", action.ToLowerInvariant() } };
            AutomationProperties.SetName(button, $"{action} {label}");
            ToolTip.SetTip(button, $"{action} by one");
            button.Click += (_, _) => slider.Value += delta;
            return button;
        }

        void UpdateLimits()
        {
            less.IsEnabled = slider.Value > slider.Minimum;
            more.IsEnabled = slider.Value < slider.Maximum;
        }
    }

    // Thin out visual ticks without changing the one-unit keyboard and drag increment.
    private sealed class ScaleTicks(double range) : Control
    {
        private static readonly Pen Mark = new(Brush.Parse("#8594a3"), 1);

        protected override Size MeasureOverride(Size availableSize) => new(0, 5);

        public override void Render(DrawingContext context)
        {
            if (range <= 0 || Bounds.Width <= 20) return;
            double width = Bounds.Width - 20;
            double step = Math.Ceiling(range / Math.Max(1, Math.Floor(width / 24)));
            for (double offset = 0; offset < range - step / 2; offset += step)
                Draw(10 + width * offset / range);
            Draw(10 + width);
            void Draw(double x) => context.DrawLine(Mark, new Point(x, 0), new Point(x, 5));
        }
    }

    public static void ConnectPath(TextBox path, Button browse, string label, bool output)
    {
        path.Classes.Add("filePath");
        path.PlaceholderText = output ? "Choose a new file" : "Drop a file or browse";
        path.InnerLeftContent = Icon(output
            ? "M1 1H11L15 5V15H1Z M4 1V6H11V1 M4 15V9H12V15"
            : "M3 1H9L13 5V15H3Z M9 1V5H13");
        browse.Classes.Add("browseFile");
        browse.Content = Icon("M1 14V2H7L9 5H14V7 M3 7H16L14 14H1Z");
        AutomationProperties.SetName(browse, $"Browse for {label}");
        ToolTip.SetTip(browse, $"Browse for {label}");
        ToolTip.SetTip(path, path.Text);
        path.PropertyChanged += (_, e) =>
        {
            if (e.Property == TextBox.TextProperty) ToolTip.SetTip(path, path.Text);
        };
    }

    private static PathShape Icon(string data) => new()
    {
        Data = Geometry.Parse(data), Classes = { "fileIcon" }, Width = 17, Height = 17,
        StrokeThickness = 1.3, StrokeJoin = PenLineJoin.Round, VerticalAlignment = VerticalAlignment.Center,
        IsHitTestVisible = false
    };
}
