using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Automation;
using Avalonia.Layout;
using Avalonia.Media;

namespace Frontpanel.Desktop;

public sealed partial class MainWindow
{
    private bool CanEditProfile => active != null && editor.CanUseDesign && !ToolProfiles.BuiltIn(Project.Tool);

    private async void ShowToolProfile()
    {
        string home = Path.GetDirectoryName(library.FileName)!;
        string tool = Project.Tool;
        if (ToolProfiles.BuiltIn(tool))
        {
            ShowHint($"{tool} has a built-in profile. Import a different tool to define custom rules.");
            return;
        }

        ToolProfiles store;
        try { store = new ToolProfiles(home); }
        catch (Exception ex) when (FileError(ex)) { ShowHint(ex.Message, true); return; }
        var rules = store.For(tool).Values.ToList();
        var fields = ToolRule.FromDesign(Project).DistinctBy(r => r.Key).ToArray();
        var body = new StackPanel { Margin = new Thickness(22), Spacing = 14 };
        var dialog = Dialog("Tool profile", body);
        dialog.Width = 680;
        dialog.MinWidth = 540;
        var learn = new Button { Content = "Use design fields" };
        ToolTip.SetTip(learn, "Add missing flags from bound fields. Existing rules stay as they are.");
        var add = new Button { Content = "Add rule…" };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { learn, add } };
        var title = new TextBlock { Text = tool, FontSize = 20, FontWeight = FontWeight.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        ToolTip.SetTip(title, tool);
        body.Children.Add(FormPreview.WithSide(title, buttons));
        body.Children.Add(Note("Studio uses these rules to suggest fields on this PC. Review labels and choices for private data. Preview values and defaults stay out of the profile."));
        var rows = new StackPanel();
        var line = Brush.Parse("#31373f");
        body.Children.Add(new ScrollViewer { MaxHeight = 268, Content = rows,
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled });
        var error = Note("");
        error.IsVisible = false;
        error.Foreground = Brush.Parse("#ff9e99");
        body.Children.Add(error);
        var summary = Note("");
        summary.VerticalAlignment = VerticalAlignment.Center;
        var export = new Button { Content = "Export…" };
        var save = ActionButton("Save profile", Save);
        save.Classes.Add("primary");
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8,
            Children = { export, ActionButton("Cancel", dialog.Close), save } };
        body.Children.Add(FormPreview.WithSide(summary, actions));

        void Refresh()
        {
            error.IsVisible = false;
            rows.Children.Clear();
            if (rules.Count == 0)
                rows.Children.Add(new Border { Padding = new Thickness(12), BorderBrush = line, BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(6), Child = Note("Add a flag such as --quality or a position such as #1. Set a subcommand to limit where the rule applies.") });
            foreach (var rule in rules)
            {
                string type = Labels[Array.IndexOf(Kinds, rule.Kind)];
                string description = rule.Kind switch
                {
                    "integer" => $"{rule.Min} to {rule.Max}",
                    "choice" => string.Join(" · ", rule.Options!),
                    "checkbox" => "No value",
                    _ => "One value"
                };
                var edit = ActionButton("Edit…", () => Edit(rule));
                var remove = ActionButton("Remove", () => { rules.Remove(rule); Refresh(); });
                AutomationProperties.SetName(edit, "Edit " + rule.Key);
                AutomationProperties.SetName(remove, "Remove " + rule.Key);
                remove.Classes.Add("flat");
                var controls = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4,
                    VerticalAlignment = VerticalAlignment.Center, Children = { edit, remove } };
                if (rule.When != null) description = $"Only when {rule.When}  ·  {description}";
                var info = Pair(Detail(rule.Key, rule.Label, mono: true), Detail(type, description));
                rows.Children.Add(new Border { Padding = new Thickness(0, 10), BorderBrush = line,
                    BorderThickness = new Thickness(0, 1, 0, 0), Child = FormPreview.WithSide(info, controls) });
            }
            learn.IsEnabled = fields.Any(f => !rules.Any(r => r.Flag == f.Flag));
            summary.Text = rules.Count == 1 ? "1 rule" : $"{rules.Count} rules";
            save.Content = rules.Count == 0 && store.For(tool).Count > 0 ? "Delete profile" : "Save profile";
            export.IsEnabled = rules.Count > 0;
            save.IsEnabled = rules.Count > 0 || store.For(tool).Count > 0;
        }

        void Learn()
        {
            foreach (var field in fields)
                if (!rules.Any(r => r.Flag == field.Flag)) rules.Add(field);
            Refresh();
        }

        async void Edit(ToolRule? previous)
        {
            var next = await EditToolRule(dialog, previous, rules);
            if (next == null) return;
            if (previous == null) rules.Add(next);
            else rules[rules.IndexOf(previous)] = next;
            Refresh();
        }

        void Save()
        {
            try { store.Save(tool, rules.ToArray()); }
            catch (Exception ex) when (FileError(ex))
            {
                error.Text = ex.Message;
                error.IsVisible = true;
                return;
            }
            dialog.Close();
            ApplyProfiles(store);
            ShowHint(rules.Count == 0 ? "Profile deleted. Standard suggestions restored."
                : $"Profile saved for {tool}. Review suggestions to add matching fields.");
        }

        export.Click += async (_, _) =>
        {
            if (await ReviewProfile(dialog, new(tool, rules.ToArray()))) summary.Text = "Profile exported.";
        };
        learn.Click += (_, _) => Learn();
        add.Click += (_, _) => Edit(null);
        Refresh();
        await dialog.ShowDialog(this);
    }

    private static async Task<ToolRule?> EditToolRule(Window owner, ToolRule? existing, List<ToolRule> rules)
    {
        var body = new StackPanel { Margin = new Thickness(22), Spacing = 12 };
        var dialog = Dialog(existing == null ? "Add rule" : "Edit rule", body);
        dialog.Width = 570;
        var flag = new TextBox { Text = existing?.Flag, PlaceholderText = "--quality", FontFamily = "Consolas" };
        var label = new TextBox { Text = existing?.Label, PlaceholderText = "Quality" };
        var kind = new ComboBox { ItemsSource = Labels, SelectedIndex = Array.IndexOf(Kinds, existing?.Kind ?? "text"),
            HorizontalAlignment = HorizontalAlignment.Stretch };
        var min = new TextBox { Text = (existing?.Min ?? 0).ToString(CultureInfo.InvariantCulture) };
        var max = new TextBox { Text = (existing?.Max ?? 100).ToString(CultureInfo.InvariantCulture) };
        var choices = new TextBox { Text = string.Join(Environment.NewLine, existing?.Options ?? []),
            AcceptsReturn = true, Height = 110, TextWrapping = TextWrapping.Wrap };
        var bounds = Pair(Labeled("Minimum", min), Labeled("Maximum", max));
        var options = Labeled("Options, one per line", choices);
        var note = Note("");
        var error = Note("");
        error.IsVisible = false;
        error.Foreground = Brush.Parse("#ff9e99");
        var scope = new TextBox { Text = existing?.Subcommand, PlaceholderText = "All commands", FontFamily = "Consolas" };
        var condition = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
        var conditionRow = Labeled("Only when", condition);
        string? pending = existing?.When;
        void Conditions()
        {
            var command = scope.Text?.Trim();
            var choices = rules.Where(r => r != existing && r.When == null && (r.Subcommand == null || r.Subcommand == command))
                .SelectMany(r => r.Kind == "checkbox" ? new[] { r.Flag } :
                    r.Kind == "choice" ? r.Options!.Select(v => r.Flag + "=" + v) : [])
                .Distinct().ToList();
            if (pending != null && !choices.Contains(pending)) choices.Add(pending);
            conditionRow.IsVisible = choices.Count > 0;
            condition.ItemsSource = new[] { "Always" }.Concat(choices).ToArray();
            condition.SelectedIndex = pending == null ? 0 : choices.IndexOf(pending) + 1;
        }
        Conditions();
        scope.PropertyChanged += (_, e) =>
        {
            if (e.Property != TextBox.TextProperty) return;
            pending = condition.SelectedIndex > 0 ? (string?)condition.SelectedItem : null;
            Conditions();
        };
        body.Children.Add(Pair(Labeled("Flag or position", flag), Labeled("Subcommand", scope)));
        body.Children.Add(Note("Use #1 for the first value after the subcommand. Options and their values don’t count."));
        body.Children.Add(Labeled("Label", label));
        body.Children.Add(Labeled("Control", kind));
        body.Children.Add(bounds);
        body.Children.Add(options);
        body.Children.Add(conditionRow);
        body.Children.Add(note);
        body.Children.Add(error);
        var apply = ActionButton(existing == null ? "Add rule" : "Update rule", Apply);
        apply.Classes.Add("primary");
        body.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 8, Children = { ActionButton("Cancel", dialog.Close), apply } });

        void Details()
        {
            bounds.IsVisible = Kinds[kind.SelectedIndex] == "integer";
            options.IsVisible = Kinds[kind.SelectedIndex] == "choice";
            note.Text = condition.SelectedIndex > 0 ? "When the condition is false, Studio hides the field and omits the option."
                : Kinds[kind.SelectedIndex] == "checkbox" ? "A switch stands alone and takes no value."
                : "Case-sensitive forms include --flag value, --flag=value and /flag:value.";
        }

        void Apply()
        {
            try
            {
                string type = Kinds[kind.SelectedIndex];
                var next = new ToolRule(flag.Text?.Trim() ?? "", type, label.Text?.Trim() ?? "",
                    type == "integer" ? ParseNumber(min.Text, "Minimum") : null,
                    type == "integer" ? ParseNumber(max.Text, "Maximum") : null,
                    type == "choice" ? (choices.Text ?? "").ReplaceLineEndings("\n").Split('\n') : null,
                    string.IsNullOrWhiteSpace(scope.Text) ? null : scope.Text.Trim(),
                    condition.SelectedIndex > 0 ? (string?)condition.SelectedItem : null);
                if (type == "choice" && string.IsNullOrWhiteSpace(choices.Text))
                    throw new FormatException("Enter at least one choice.");
                next.Validate();
                if (rules.Any(r => r != existing && r.Key == next.Key))
                    throw new FormatException("That flag or position already has a rule for this command.");
                if (next.When != null)
                    ToolProfiles.ValidateRules([.. rules.Where(r => r != existing && r.When == null), next]);
                dialog.Close(next);
            }
            catch (FormatException ex) { error.Text = ex.Message; error.IsVisible = true; }
        }

        condition.SelectionChanged += (_, _) => Details();
        kind.SelectionChanged += (_, _) => Details();
        Details();
        dialog.Opened += (_, _) => flag.Focus();
        return await dialog.ShowDialog<ToolRule?>(owner);
    }
}
