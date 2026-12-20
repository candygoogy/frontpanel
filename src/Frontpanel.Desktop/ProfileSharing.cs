using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;

namespace Frontpanel.Desktop;

public sealed partial class MainWindow
{
    private static readonly FilePickerFileType ProfileFile = new("Frontpanel tool profile")
        { Patterns = ["*.frontpanel-profile.json"] };

    internal Func<Window, string?, Task<string?>> PickProfilePath { get; set; } = ChooseProfileFile;

    private static async Task<string?> ChooseProfileFile(Window owner, string? suggested)
    {
        if (suggested == null)
        {
            using var source = (await owner.StorageProvider.OpenFilePickerAsync(new()
            {
                Title = "Import tool profile", FileTypeFilter = [ProfileFile, new("JSON") { Patterns = ["*.json"] }]
            })).FirstOrDefault();
            return source?.TryGetLocalPath();
        }
        using var target = await owner.StorageProvider.SaveFilePickerAsync(new()
        {
            Title = "Export tool profile", SuggestedFileName = suggested, DefaultExtension = "json",
            FileTypeChoices = [ProfileFile], ShowOverwritePrompt = false
        });
        return target?.TryGetLocalPath();
    }

    private void ApplyProfiles(ToolProfiles store)
    {
        Start.Profiles = store;
        Start.CountArguments();
        foreach (var doc in documents) doc.Editor.Profiles = store;
        if (active != null) RenderEditor();
    }

    private static string RuleDescription(ToolRule rule)
    {
        string type = Labels[Array.IndexOf(Kinds, rule.Kind)];
        var description = rule.Kind switch
        {
            "integer" => $"{type}  ·  {rule.Min} to {rule.Max}",
            "choice" => type + "  ·  " + string.Join(", ", rule.Options!.Select(s => $"“{s}”")),
            _ => type
        };
        return rule.When == null ? description : $"{description}  ·  Only when {rule.When}";
    }

    private async Task<bool> ReviewProfile(Window owner, PortableProfile profile, ToolProfiles? store = null)
    {
        bool importing = store != null;
        var local = store?.For(profile.Tool) ?? new Dictionary<string, ToolRule>();
        var changes = profile.Compare(local).ToArray();
        bool identicalProfile = importing && changes.All(c => c.Change == RuleChange.Identical);
        var body = new StackPanel { Margin = new Thickness(22), Spacing = 14 };
        var dialog = Dialog(importing ? "Import tool profile" : "Export tool profile", body);
        dialog.Width = 740;
        dialog.MinWidth = 540;
        var title = new TextBlock { Text = profile.Tool, FontSize = 20, FontWeight = FontWeight.SemiBold,
            TextWrapping = TextWrapping.Wrap };
        body.Children.Add(title);
        body.Children.Add(Note(!importing
            ? "Review labels and choices before sharing. Only the tool name and selected rules go into the file."
            : identicalProfile ? "All these rules already match your local profile. No changes are needed."
            : changes.Any(c => c.Change == RuleChange.Conflict)
                ? "New rules are selected. Check Replace to use an incoming rule instead of your local one."
                : "Select the rules Studio should use to suggest fields. Importing a profile won’t run the tool."));
        var rows = new StackPanel();
        body.Children.Add(new ScrollViewer { MaxHeight = 340, Content = rows,
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled });
        var error = Note("");
        error.IsVisible = false;
        error.Foreground = Brush.Parse("#ff9e99");
        body.Children.Add(error);
        var summary = Note("");
        summary.VerticalAlignment = VerticalAlignment.Center;
        var apply = new Button { Content = importing ? "Import selected" : "Export selected…", Classes = { "primary" } };
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8,
            Children = { ActionButton(identicalProfile ? "Close" : "Cancel", dialog.Close), apply } };
        body.Children.Add(FormPreview.WithSide(summary, actions));
        var selected = new HashSet<string>(StringComparer.Ordinal);
        var conflicts = new HashSet<string>(StringComparer.Ordinal);
        var line = Brush.Parse("#31373f");

        static StackPanel Definition(ToolRule rule, string prefix = "")
        {
            var label = new TextBlock { Text = prefix + rule.Label, TextWrapping = TextWrapping.Wrap };
            var description = Note(RuleDescription(rule));
            description.TextWrapping = TextWrapping.Wrap;
            return new StackPanel { Spacing = 3, Children = { label, description } };
        }

        void Update()
        {
            int replace = selected.Count(conflicts.Contains);
            summary.Text = $"{selected.Count} of {profile.Rules.Length} selected" +
                (replace > 0 ? $"  ·  {replace} to replace" : "");
            apply.IsEnabled = selected.Count != 0;
            error.IsVisible = false;
            if (!apply.IsEnabled || !profile.Rules.Any(r => r.When != null) && !local.Values.Any(r => r.When != null)) return;
            try
            {
                var rules = importing ? profile.Merge(local, selected)
                    : profile.Rules.Where(r => selected.Contains(r.Key)).ToArray();
                ToolProfiles.ValidateRules(rules);
            }
            catch (FormatException ex)
            {
                error.Text = ex.Message;
                error.IsVisible = true;
                apply.IsEnabled = false;
            }
        }

        foreach (var (rule, change) in changes)
        {
            bool conflict = change == RuleChange.Conflict;
            bool identical = change == RuleChange.Identical;
            if (change == RuleChange.New) selected.Add(rule.Key);
            if (conflict) conflicts.Add(rule.Key);
            var state = !importing ? "Share" : conflict ? "Replace" : identical ? "Identical" : "New";
            var flag = new TextBlock { Text = rule.Key, FontFamily = "Consolas", TextWrapping = TextWrapping.Wrap,
                Foreground = Brush.Parse(conflict ? "#f8c083" : "#78e7c4") };
            var info = new Grid { ColumnDefinitions = new ColumnDefinitions("140,*"), ColumnSpacing = 12 };
            info.Children.Add(new StackPanel { Spacing = 3, Children = { flag, Note(state) } });
            Control definition = conflict
                ? Pair(Definition(local[rule.Key], "Local · "), Definition(rule, "Incoming · "))
                : Definition(rule);
            Grid.SetColumn(definition, 1);
            info.Children.Add(definition);
            var check = new CheckBox { Content = info, Tag = rule.Key, IsChecked = selected.Contains(rule.Key),
                IsEnabled = !identical, HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch };
            AutomationProperties.SetName(check, $"{state} {rule.Key}, {rule.Label}, {RuleDescription(rule)}" +
                (conflict ? $". Local rule, {local[rule.Key].Label}, {RuleDescription(local[rule.Key])}" : ""));
            check.IsCheckedChanged += (_, _) =>
            {
                if (check.IsChecked == true) selected.Add(rule.Key);
                else selected.Remove(rule.Key);
                Update();
            };
            rows.Children.Add(new Border { BorderBrush = line, BorderThickness = new Thickness(0, 1, 0, 0),
                Padding = new Thickness(0, 9), Child = check });
        }
        Update();
        apply.Click += async (_, _) =>
        {
            error.IsVisible = false;
            body.IsEnabled = false;
            try
            {
                if (store != null)
                {
                    store.Save(profile.Tool, profile.Merge(local, selected));
                    ApplyProfiles(store);
                }
                else
                {
                    string name = ToolProfiles.Key(profile.Tool) + ".frontpanel-profile.json";
                    if (await PickProfilePath(dialog, name) is not string path || !dialog.IsVisible) return;
                    path = DesignPath(path);
                    if (!path.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                        throw new IOException("Choose a filename ending in .json.");
                    if (FindOpen(path) != null || Path.Exists(path)) throw new IOException("That file already exists. Choose a new name.");
                    var share = profile with { Rules = profile.Rules.Where(r => selected.Contains(r.Key)).ToArray() };
                    await share.WriteAsync(path);
                }
                if (dialog.IsVisible) dialog.Close(true);
            }
            catch (Exception ex) when (FileError(ex))
            {
                error.Text = ex.Message;
                error.IsVisible = true;
            }
            finally { body.IsEnabled = true; }
        };
        return await dialog.ShowDialog<bool>(owner);
    }
}
