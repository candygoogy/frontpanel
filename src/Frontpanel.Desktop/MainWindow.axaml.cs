using System.Globalization;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Frontpanel.Core;

namespace Frontpanel.Desktop;

public sealed partial class MainWindow : Window
{
    private static readonly string[] Kinds = ["text", "openFile", "saveFile", "integer", "choice", "checkbox"];
    private static readonly string[] Labels = ["Text", "Open file", "Save file", "Integer slider", "Choice", "Checkbox switch"];
    private EditorSession editor => active!.Editor;
    private RunPanel Execution => active!.Execution;
    private FormPreview form = null!;
    private int selected = -1;
    private bool preview;
    private bool showCompactFields;
    private bool showDesktopFields = true;
    private Project Project => editor.Design;
    private string? SelectedId => selected < 0 ? null : EditorSession.Binding(Project.Arguments[selected]);

    public MainWindow()
    {
        InitializeComponent();
        ConfigureAuthoring();
        Start.Import += command =>
        {
            var session = new EditorSession();
            session.Import(command);
            AddDocument(session);
            Start.CommandInput.Text = "";
        };
        Start.Example += LoadExample;
        Start.Open += path => OpenDesign(path);
        Start.Locate += path => OpenDesign(replaceRecent: path);
        Opened += (_, _) => Start.CommandInput.Focus();
        NewCommand.Click += (_, _) => ShowCommand(true);
        SuggestFields.Click += (_, _) => ReviewSuggestions();
        EditCommand.Click += (_, _) => ShowCommand(false);
        NextArgument.Click += (_, _) => SelectNextArgument();
        Tokens.SizeChanged += (_, _) => RevealArgument();
        Example.Click += (_, _) => LoadExample();
        PresetsButton.Click += (_, _) => ShowPresets();
        JsonButton.Click += (_, _) => ShowJson();
        DesignMode.Click += (_, _) => SetMode(false);
        PreviewMode.Click += (_, _) => SetMode(true);
        UndoButton.Click += (_, _) => History(false);
        RedoButton.Click += (_, _) => History(true);
        Wide.Click += (_, _) => Resize(680);
        Compact.Click += (_, _) => Resize(344);
        ToggleFields.Click += (_, _) =>
        {
            if (Bounds.Width < 1070) showCompactFields = !showCompactFields;
            else showDesktopFields = !showDesktopFields;
            UpdateSidebar();
        };
        SizeChanged += (_, _) => UpdateSidebar();
        CanvasScroll.SizeChanged += (_, e) =>
        {
            if (e.NewSize.Height >= e.PreviousSize.Height) return;
            Dispatcher.UIThread.Post(() =>
            {
                if (!preview && Designer.IsVisible) form.RevealSelection();
            }, DispatcherPriority.Loaded);
        };
        Frame.SizeChanged += (_, e) =>
        {
            FormSize.Text = $"{Math.Round(e.NewSize.Width - 2)} px";
            ResizeGrip.RenderTransform = new TranslateTransform(e.NewSize.Width / 2 + 9, 0);
        };
        double start = 0, width = 0;
        ResizeGrip.PointerPressed += (_, e) =>
        {
            start = e.GetPosition(this).X;
            width = Frame.Bounds.Width - 2;
            e.Pointer.Capture(ResizeGrip);
        };
        ResizeGrip.PointerMoved += (_, e) =>
        {
            if (e.Pointer.Captured == ResizeGrip)
                Resize(Math.Clamp(width + 2 * (e.GetPosition(this).X - start), 280, 960));
        };
        ResizeGrip.PointerReleased += (_, e) => e.Pointer.Capture(null);
        AddHandler(KeyDownEvent, Shortcut, RoutingStrategies.Tunnel);
        Resize(680);
    }

    private void LoadExample()
    {
        var session = new EditorSession();
        session.LoadExample();
        AddDocument(session, example: true);
    }

    private void UpdateSidebar()
    {
        bool compact = Bounds.Width < 1070;
        ToggleFields.IsVisible = !preview;
        Sidebar.IsVisible = !preview && (compact ? showCompactFields : showDesktopFields);
        ToggleFields.Classes.Set("active", Sidebar.IsVisible);
    }

    private void Resize(double width)
    {
        Frame.MaxWidth = width + 2;
        Wide.Classes.Set("active", width == 680);
        Compact.Classes.Set("active", width == 344);
    }

    private void Shortcut(object? sender, KeyEventArgs e)
    {
        if (busy || !Toolbar.IsEnabled) return;
        if (e.Key == Key.F1 && e.KeyModifiers == KeyModifiers.None)
        {
            ShowDiagnostics();
            e.Handled = true;
            return;
        }
        bool shift = e.KeyModifiers == (KeyModifiers.Control | KeyModifiers.Shift);
        if (!shift && e.KeyModifiers != KeyModifiers.Control) return;
        if (e.Key == Key.Tab && documents.Count != 0)
        {
            int index = active == null ? (shift ? documents.Count - 1 : 0)
                : (documents.IndexOf(active) + (shift ? -1 : 1) + documents.Count) % documents.Count;
            ActivateDocument(documents[index]);
            e.Handled = true;
            return;
        }
        if (shift && (active == null || e.Key != Key.S)) return;
        if (e.Key is Key.L or Key.K)
        {
            if (e.Key == Key.K) ShowActions();
            else ShowLibrary();
            e.Handled = true;
            return;
        }
        if (Start.IsVisible)
        {
            switch (e.Key)
            {
                case Key.Enter: Start.Submit(); break;
                case Key.O: OpenDesign(); break;
                case Key.N: Start.CommandInput.Focus(); break;
                default: return;
            }
            e.Handled = true;
            return;
        }
        switch (e.Key)
        {
            case Key.N: ShowCommand(true); break;
            case Key.S: SaveDesign(shift); break;
            case Key.T: ActivateDocument(null); break;
            case Key.W: CloseDocuments([active!]); break;
            case Key.O: OpenDesign(); break;
            case Key.P: ShowPresets(); break;
            case Key.E: ShowCommand(false); break;
            case Key.I when suggestions.Count > 0: ReviewSuggestions(); break;
            case Key.Z when e.Source is not TextBox: History(false); break;
            case Key.Y when e.Source is not TextBox: History(true); break;
            default: return;
        }
        e.Handled = true;
    }

    private void History(bool redo)
    {
        if (redo) editor.Redo();
        else editor.Undo();
        RenderEditor();
    }

    private void SetMode(bool testing)
    {
        preview = testing;
        RenderEditor();
    }

    private void RenderEditor()
    {
        if (Start.IsVisible)
        {
            Start.IsVisible = false;
            Designer.IsVisible = true;
        }
        selected = Math.Clamp(selected, -1, Project.Arguments.Length - 1);
        UpdateSidebar();
        Inspector.IsVisible = !preview;
        DesignMode.Classes.Set("active", !preview);
        PreviewMode.Classes.Set("active", preview);
        AppTitle.Text = Project.Name;
        ToolTip.SetTip(AppTitle, Project.Name);
        ToolName.Text = ">_ " + Project.Tool;
        ToolTip.SetTip(ToolName, Project.Tool);
        suggestions = editor.Suggestions().ToDictionary(s => s.Index);
        RefreshForm();

        BuildCommandStrip();
        RefreshLayers();
        Select(selected);
    }

    private void RefreshForm()
    {
        bool dark = ApplyTheme();
        var color = AppAccent.Apply(FormTheme, Project.Accent, dark);
        AppIcon.Foreground = color;
        AppIcon.Data = Geometry.Parse(Icons.GetValueOrDefault(Project.Icon, Icons["terminal"]));
        var prompt = !preview && Project.Fields.Length == 0 && suggestions.Count != 0 ? SuggestionPrompt() : null;
        form = new FormPreview(editor, preview, color, dark, prompt);
        if (preview && Project.Presets is { Length: > 0 } presets)
        {
            var picker = new PresetPicker(editor, presets, ApplyPreset);
            form.Children.Insert(0, picker);
            form.ValuesChanged += picker.Refresh;
        }
        form.SelectToken += Select;
        form.HoverField += HighlightRelated;
        form.ValuesChanged += () =>
        {
            if (editor.Profiles?.For(Project.Tool).Values.Any(r => r.When != null) == true)
            {
                var before = suggestions;
                suggestions = editor.Suggestions().ToDictionary(s => s.Index);
                SuggestFields.IsVisible = suggestions.Count != 0;
                SuggestionCount.Text = $"Suggestions ({suggestions.Count})";
                if (!preview && before.ContainsKey(selected) != suggestions.ContainsKey(selected)) BuildInspector();
            }
            RefreshValues();
        };
        form.Error += message => ShowHint(message, error: true);
        form.Moved += AfterMove;
        PreviewHost.Content = form;
    }

    private void RefreshLayers()
    {
        bool showSuggestions = Project.Fields.Length == 0 && suggestions.Count > 0;
        FieldsHeading.Text = showSuggestions ? "Suggested fields" : "Fields";
        FieldCount.IsVisible = !showSuggestions;
        FieldCount.Text = Project.Fields.Length.ToString(CultureInfo.InvariantCulture);
        Layers.Children.Clear();
        if (Project.Fields.Length == 0)
        {
            if (showSuggestions)
                foreach (var item in suggestions.Values) AddLayer(item.Field, item.Index, suggested: true);
            else Layers.Children.Add(Note("Choose an argument to add a field."));
            return;
        }
        string? section = null;
        foreach (var id in Project.Rows.SelectMany(row => row))
        {
            int index = editor.Position(id);
            var field = Project.Fields.Single(f => f.Id == id);
            if (field.Section != null && field.Section != section)
            {
                var heading = Heading(field.Section);
                heading.Margin = new Thickness(10, 10, 8, 4);
                heading.TextTrimming = TextTrimming.CharacterEllipsis;
                Layers.Children.Add(heading);
            }
            if (section != null && field.Section == null)
                Layers.Children.Add(new Separator { Opacity = 0.45 });
            section = field.Section;
            AddLayer(field, index);
        }
    }

    private void AddLayer(Field field, int index, bool suggested = false)
    {
        var label = new TextBlock { Text = field.Label, FontWeight = FontWeight.Medium, TextTrimming = TextTrimming.CharacterEllipsis };
        var key = new TextBlock { Text = index < 0 ? "Unused" : Flag(index), FontFamily = "Consolas", FontSize = 13,
            VerticalAlignment = VerticalAlignment.Center, MaxWidth = 72, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(6, 0, 0, 0) };
        var content = new Grid { ColumnDefinitions = new ColumnDefinitions("24,*"), Margin = new Thickness(9, 4) };
        content.Children.Add(FieldIcon(field.Kind));
        var type = Labels[Array.IndexOf(Kinds, field.Kind)];
        key.Classes.Add("note");
        var details = new StackPanel { Spacing = 2 };
        details.Children.Add(label);
        details.Children.Add(Note(type));
        var caption = FormPreview.WithSide(details, key);
        Grid.SetColumn(caption, 1);
        content.Children.Add(caption);
        var layer = new Button { Content = FormPreview.WithSelectionRail(content), Tag = index, Classes = { "flat", "layer" },
            VerticalContentAlignment = VerticalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch, HorizontalAlignment = HorizontalAlignment.Stretch };
        ToolTip.SetTip(layer, suggested ? $"Inspect suggestion for {field.Label}" : field.Label);
        Avalonia.Automation.AutomationProperties.SetName(layer, (suggested ? "Suggested " : "") + $"{field.Label}, {type}, {key.Text}");
        layer.Click += (_, _) =>
        {
            Select(index);
            if (!suggested) form.FocusField(field.Id);
        };
        if (index >= 0)
        {
            if (!suggested) LinkHover(layer, field.Id);
            layer.ContextMenu = ArgumentMenu(index);
        }
        Layers.Children.Add(layer);
    }

    private static Control FieldIcon(string kind) => new Avalonia.Controls.Shapes.Path
    {
        Width = 16, Height = 16, StrokeThickness = 1.3, StrokeJoin = PenLineJoin.Round,
        StrokeLineCap = PenLineCap.Round, HorizontalAlignment = HorizontalAlignment.Left,
        VerticalAlignment = VerticalAlignment.Center,
        Data = Geometry.Parse(kind switch
        {
            "choice" => "M3 3H13Q15 3 15 5V11Q15 13 13 13H3Q1 13 1 11V5Q1 3 3 3Z M4 8H7 M10 7L11.5 9 13 7",
            "integer" => "M1 8H4M10 8H15 M4 8A3 3 0 1 1 10 8A3 3 0 1 1 4 8Z",
            "checkbox" => "M2 2H14V14H2Z M5 8L7 10 11 6",
            "openFile" => "M3 1H9L13 5V15H3Z M9 1V5H13",
            "saveFile" => "M2 2H11L14 5V14H2Z M5 14V9H11V14 M5 2V6H10V2",
            _ => "M2 5V2H14V5 M8 2V14 M5 14H11"
        })
    };

    private void RefreshValues()
    {
        var included = editor.ActivePositions().ToHashSet();
        foreach (var token in argumentButtons)
        {
            int index = (int)token.Tag!;
            var text = editor.Token(index);
            bool off = !included.Contains(index);
            var display = Project.Arguments[index] is Argument.Reference reference &&
                Project.Fields.Any(f => f.Id == reference.Field && f.Kind is "openFile" or "saveFile")
                ? reference.Prefix + Path.GetFileName(editor.Value(reference.Field)) : text;
            token.Content = text == "" ? "\"\"" : string.IsNullOrEmpty(display) ? text : display;
            token.Opacity = off ? 0.5 : 1;
            ToolTip.SetTip(token, off ? "Omitted from the command." : $"Argument {index + 1}  {text}");
        }
        UndoButton.IsEnabled = editor.CanUndo;
        RedoButton.IsEnabled = editor.CanRedo;
        ProfileMenu.IsEnabled = editor.CanUseDesign;
        TemplateMenu.IsEnabled = PresetsMenu.IsEnabled = PresetsButton.IsEnabled = editor.CanUseDesign;
        ExportButton.IsEnabled = JsonButton.IsEnabled = SaveButton.IsEnabled = editor.CanUseDesign;
        Execution.Refresh();
        active!.Observe();
        UpdateCaption();
        if (editor.InputError is { } error && Execution.Executable == null) ShowHint(error, error: true);
        else if (preview) ShowHint("Save a preset to reuse these values. File selections stay local.");
        else if (SelectedId == null) ShowHint("Choose a control in the inspector to turn this argument into a field.");
        else ShowHint("Drag to move a field. Alt + ↑ / ↓ reorders. Alt + ← / → splits or pairs.");
    }

    private void ShowHint(string message, bool error = false)
    {
        SaveCopy.IsVisible = false;
        StatusLine.Text = message;
        StatusLine.Classes.Set("error", error);
        ToolTip.SetTip(StatusLine, message);
    }

    private void Select(int index)
    {
        selected = index;
        RefreshSelection();
        if (preview) return;
        BuildInspector();
        RevealArgument();
    }

    private void RefreshSelection()
    {
        int index = selected;
        foreach (var group in Tokens.Children)
            group.Classes.Set("current", !preview && Equals(group.Tag, index));
        foreach (var button in argumentButtons.Concat(Layers.Children.OfType<Button>()))
        {
            int position = (int)button.Tag!;
            button.Classes.Set("active", !preview && position >= 0 && (position == index ||
                (SelectedId != null && EditorSession.Binding(Project.Arguments[position]) == SelectedId)));
        }
        form.Highlight(SelectedId);
        RefreshValues();
    }

    private static TextBlock Note(string message) => new() { Text = message, Classes = { "note" } };
    private static TextBlock Heading(string title) => new() { Text = title, Classes = { "heading" } };
    private static Button ActionButton(string title, Action action)
    {
        var button = new Button { Content = title, HorizontalAlignment = HorizontalAlignment.Stretch };
        button.Click += (_, _) => action();
        return button;
    }

    private void BuildInspector()
    {
        var controls = Settings.Children;
        controls.Clear();
        NextArgument.IsVisible = false;
        if (selected < 0)
        {
            InspectorIcon.Content = null;
            InspectorTitle.Text = "Field settings";
            ArgumentInfo.Text = "";
            controls.Add(Note("Choose an argument in the command strip."));
            return;
        }
        int index = selected;
        var id = SelectedId;
        var field = Project.Fields.FirstOrDefault(f => f.Id == id);
        var hint = suggestions.GetValueOrDefault(index);
        var prefix = hint?.Prefix;
        string CurrentValue() => Project.Arguments[index] is Argument.Reference reference
            ? editor.Value(reference.Field) : editor.Token(index)[(prefix?.Length ?? 0)..];
        var token = CurrentValue();
        bool numeric = int.TryParse(token, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int n);
        var suggested = hint?.Field.Kind ?? (numeric ? "integer" : token.StartsWith('-') ? "checkbox"
            : Path.HasExtension(token) ? "openFile" : "text");
        InspectorIcon.Content = FieldIcon(field?.Kind ?? suggested);
        InspectorTitle.Text = field?.Label ?? "New field";
        ArgumentInfo.Text = $"{Flag(index)}   ·   Argument {index + 1}";
        ShowLinkedArguments(id);
        var kind = new ComboBox { ItemsSource = Labels, SelectedIndex = Array.IndexOf(Kinds, field?.Kind ?? suggested) };
        var label = Input("Label", field?.Label ?? hint?.Field.Label ?? $"Field {index + 1}");
        controls.Add(Labeled("Control", kind));
        var details = new StackPanel { Spacing = 10 };
        controls.Add(details);
        var min = new TextBox { Text = (field?.Min ?? hint?.Field.Min ?? Math.Min(0, n)).ToString(CultureInfo.InvariantCulture) };
        var max = new TextBox { Text = (field?.Max ?? hint?.Field.Max ?? Math.Max(100, n)).ToString(CultureInfo.InvariantCulture) };
        var options = new TextBox { Text = string.Join(Environment.NewLine, field?.Options ?? hint?.Field.Options ?? [token]),
            AcceptsReturn = true, MinHeight = 80, MaxHeight = 150, TextWrapping = TextWrapping.Wrap };
        var initial = new TextBox { Text = field?.Default.ValueKind switch
        {
            JsonValueKind.Undefined or null => "",
            JsonValueKind.String => field.Default.GetString(),
            _ => field.Default.GetRawText()
        }, PlaceholderText = "No default" };
        var error = Note("");
        error.TextWrapping = TextWrapping.Wrap;
        error.Foreground = Brush.Parse("#ff9e99");
        error.IsVisible = false;

        TextBox Input(string name, string text)
        {
            var input = new TextBox { Text = text };
            controls.Add(Labeled(name, input));
            return input;
        }

        void ShowDetails()
        {
            details.Children.Clear();
            switch (Kinds[kind.SelectedIndex])
            {
                case "integer":
                    details.Children.Add(Pair(Labeled("Minimum", min), Labeled("Maximum", max)));
                    break;
                case "choice":
                    details.Children.Add(Labeled("Options, one per line", options));
                    break;
                case "checkbox":
                    details.Children.Add(Note($"Checked adds {token}. Unchecked omits it."));
                    break;
            }
            details.Children.Add(Labeled("Default value", initial));
        }
        kind.SelectionChanged += (_, _) =>
        {
            if (field != null && Kinds[kind.SelectedIndex] == field.Kind)
            {
                // Restore the committed options and default when a conversion is abandoned.
                BuildInspector();
                return;
            }
            initial.Text = "";
            error.IsVisible = false;
            ShowDetails();
        };
        ShowDetails();
        controls.Add(error);
        void Apply(object? edit)
        {
            try
            {
                string type = Kinds[kind.SelectedIndex];
                string name = id ?? NextId();
                bool integer = type == "integer";
                if (string.IsNullOrWhiteSpace(label.Text))
                    throw new FormatException("Enter a label for this control.");
                var defaultText = initial.Text ?? "";
                int? minimum = integer ? ParseNumber(min.Text, "Minimum") : null;
                int? maximum = integer ? ParseNumber(max.Text, "Maximum") : null;
                if (minimum > maximum)
                    throw new FormatException("Set Maximum to at least " + minimum + " or lower Minimum.");
                string[]? choices = type == "choice" ? (options.Text ?? "").ReplaceLineEndings("\n").Split('\n') : null;
                if (choices != null)
                {
                    if (choices.Distinct(StringComparer.Ordinal).Count() != choices.Length)
                        throw new FormatException("Remove duplicate options. Put each choice on its own line.");
                    if (defaultText != "" && !choices.Contains(defaultText))
                        throw new FormatException("Use a listed option as the default or clear the default.");
                    if (!choices.Contains(CurrentValue()))
                        throw new FormatException("Keep the current value in Options or change the preview value first.");
                }
                int? defaultNumber = null;
                if (integer)
                {
                    if (defaultText != "") defaultNumber = ParseNumber(defaultText, "Default value");
                    if (defaultNumber < minimum || defaultNumber > maximum)
                        throw new FormatException($"Set the default between {minimum} and {maximum} or clear it.");
                    int current = ParseNumber(CurrentValue(), "Current value");
                    if (current < minimum || current > maximum)
                        throw new FormatException($"Include the current value ({current}) in the range or change it in the preview.");
                }
                JsonElement defaultValue = defaultText == "" ? default : type switch
                {
                    "integer" => JsonSerializer.SerializeToElement(defaultNumber),
                    "checkbox" when defaultText is "true" or "false" => JsonSerializer.SerializeToElement(defaultText == "true"),
                    "checkbox" => throw new FormatException("Use true or false for the default."),
                    _ => JsonSerializer.SerializeToElement(defaultText)
                };
                var next = new Field(name, type, label.Text, minimum, maximum, choices, defaultValue);
                if (field == null && hint?.Field.ShowWhen is { } condition)
                {
                    if (!Project.Fields.Any(f => f.Id == condition.Field))
                        throw new FormatException("Bind the controlling field first or use Review fields to add both.");
                    next = next with { ShowWhen = condition };
                }
                editor.Bind(index, next, edit, prefix);
                if (edit == null)
                {
                    RenderEditor();
                    return;
                }

                // Preserve the inspector's focus, caret and partially typed values.
                error.IsVisible = false;
                InspectorTitle.Text = next.Label;
                RefreshForm();
                RefreshLayers();
                RefreshSelection();
            }
            catch (FormatException ex)
            {
                error.Text = ex.Message + (field == null ? "" : " The last valid settings still apply.");
                error.IsVisible = true;
            }
        }

        var apply = ActionButton(field == null ? "Bind field" : "Apply type", () => Apply(null));
        apply.Classes.Add("primary");
        if (id == null || field == null)
        {
            controls.Add(apply);
            return;
        }

        // A type conversion can change the argument structure. Commit that explicitly.
        apply.IsVisible = false;
        kind.SelectionChanged += (_, _) => apply.IsVisible = Kinds[kind.SelectedIndex] != field.Kind;
        foreach (var input in new[] { label, min, max, initial, options })
        {
            object group = new();
            input.LostFocus += (_, _) => group = new();
            input.AddHandler(KeyDownEvent, (_, e) =>
            {
                if (e.KeyModifiers != KeyModifiers.Control || e.Key is not (Key.Z or Key.Y) ||
                    error.IsVisible || apply.IsVisible) return;
                History(e.Key == Key.Y);
                e.Handled = true;
            }, RoutingStrategies.Tunnel);
            input.PropertyChanged += (_, e) =>
            {
                if (e.Property == TextBox.TextProperty && Kinds[kind.SelectedIndex] == field.Kind)
                    Apply(group);
            };
        }
        controls.Add(apply);
        controls.Add(new Separator());
        controls.Add(ActionButton("Layout and visibility…", () => ShowLayout(id)));
        var earlier = ActionButton("Earlier", () => { editor.Shift(id, -1); AfterMove(id); });
        var later = ActionButton("Later", () => { editor.Shift(id, 1); AfterMove(id); });
        var rows = Project.Rows;
        earlier.IsEnabled = rows[0][0] != id;
        later.IsEnabled = rows[^1][^1] != id;
        controls.Add(Pair(earlier, later));
        int row = Array.FindIndex(rows, r => r.Contains(id));
        if (rows[row].Length == 2)
            controls.Add(ActionButton("Split row", () => { editor.Move(rows[row][1], row + 1, 0); AfterMove(id); }));
        else if (row > 0 && rows[row - 1].Length == 1)
            controls.Add(ActionButton("Pair with previous", () => { editor.Move(id, row - 1, 1); AfterMove(id); }));
        else if (row + 1 < rows.Length && rows[row + 1].Length == 1)
            controls.Add(ActionButton("Pair with next", () => { editor.Move(rows[row + 1][0], row, 1); AfterMove(id); }));
        controls.Add(new Separator());
        var unbind = ActionButton("Unbind field", () => { editor.Unbind(index); RenderEditor(); });
        unbind.Classes.Add("flat");
        controls.Add(unbind);
    }

    private string NextId()
    {
        int n = 1;
        while (Project.Fields.Any(f => f.Id == $"field{n}")) n++;
        return $"field{n}";
    }

    private static int ParseNumber(string? text, string field) =>
        int.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var n)
            ? n : throw new FormatException($"Enter a whole number for {field}.");

    private static Grid Pair(Control left, Control right)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*") };
        left.Margin = new Thickness(0, 0, 5, 0);
        right.Margin = new Thickness(5, 0, 0, 0);
        Grid.SetColumn(right, 1);
        grid.Children.Add(left);
        grid.Children.Add(right);
        return grid;
    }

    private static StackPanel Labeled(string title, Control input)
    {
        var panel = new StackPanel { Classes = { "labeled" } };
        Avalonia.Automation.AutomationProperties.SetName(input, title);
        panel.Children.Add(Note(title));
        panel.Children.Add(input);
        return panel;
    }

    private void AfterMove(string id)
    {
        selected = editor.Position(id);
        RenderEditor();
        form.FocusField(id);
    }
}
