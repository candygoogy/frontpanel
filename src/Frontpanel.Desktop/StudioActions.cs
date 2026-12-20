using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace Frontpanel.Desktop;

public sealed partial class MainWindow
{
    private sealed record StudioAction(string Group, string Title, string Hint, Action Invoke, string Keywords = "");

    private IEnumerable<StudioAction> AvailableActions()
    {
        if (active != null)
        {
            yield return new("Design", "Edit command…", "Ctrl+E", () => ShowCommand(false));
            if (suggestions.Count > 0)
                yield return new("Design", "Review suggested fields…", "Ctrl+I", ReviewSuggestions, "suggestions");
            if (CanEditProfile)
                yield return new("Design", "Edit tool profile…", "", ShowToolProfile, "rules");
            yield return new("Design", preview ? "Back to design" : "Preview form", "", () => SetMode(!preview));
            yield return new("Design", "Appearance…", "", EditAppearance, "theme color icon");
            if (editor.CanUseDesign)
            {
                yield return new("Design", "Presets…", "Ctrl+P", ShowPresets);
                yield return new("Design", "Export app…", "", ShowExport, "zip folder");
                yield return new("Design", "Save design", "Ctrl+S", () => SaveDesign());
                yield return new("Design", "Save as…", "Ctrl+Shift+S", () => SaveDesign(true));
                yield return new("Design", "Save as template…", "", async () => await SaveTemplate(this, Project));
                yield return new("Design", "View design JSON…", "", ShowJson);
            }
            yield return new("Studio", "Start screen", "Ctrl+T", () => ActivateDocument(null));
            yield return new("Studio", "New command…", "Ctrl+N", () => ShowCommand(true));
        }
        else yield return new("Studio", "Focus command input", "Ctrl+N", () => Start.CommandInput.Focus(), "new paste");

        yield return new("Studio", "Open design…", "Ctrl+O", () => OpenDesign());
        yield return new("Studio", "Project library…", "Ctrl+L", () => ShowLibrary(), "recent pinned");
        yield return new("Studio", "Browse templates…", "", () => ShowLibrary(LibrarySection.Templates));
        yield return new("Studio", "Manage tool profiles…", "", () => ShowLibrary(LibrarySection.Profiles), "import export rules");
        yield return new("Studio", "Load Video Compressor example", "", LoadExample, "ffmpeg");
        yield return new("Studio", "Diagnostics…", "F1", ShowDiagnostics);
        foreach (var doc in documents.Where(d => d != active))
            yield return new("Switch tab", doc.Caption, doc.Editor.Design.Tool, () => ActivateDocument(doc));

        if (active == null) yield break;
        var fields = Project.Fields.ToDictionary(f => f.Id);
        foreach (var index in Enumerable.Range(0, Project.Arguments.Length))
        {
            if (EditorSession.Binding(Project.Arguments[index]) is not { } id) continue;
            var field = fields[id];
            yield return new("Go to field", field.Label, Flag(index), () => GoToArgument(index), $"{field.Section} #{index + 1}");
        }
        foreach (var item in suggestions.Values)
            yield return new("Inspect suggestion", item.Field.Label, Flag(item.Index), () => GoToArgument(item.Index));
    }

    private async void ShowActions()
    {
        var previous = FocusManager?.GetFocusedElement();
        var body = new StackPanel { Margin = new Thickness(18), Spacing = 12 };
        var dialog = Dialog("Studio actions", body);
        var results = new SearchResults(active == null ? "Find an action or tab" : "Find an action, tab, field or flag", 336);
        body.Children.Add(results.Search);
        body.Children.Add(results.View);
        body.Children.Add(FormPreview.WithSide(Note("↑ ↓  Navigate     Enter  Select"), Note("Esc  Close")));
        var actions = AvailableActions().ToArray();

        void Filter()
        {
            results.Clear();
            var words = (results.Search.Text ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries);
            string? group = null;
            foreach (var action in actions)
            {
                string text = $"{action.Title} {action.Hint} {action.Group} {action.Keywords}";
                if (!words.All(w => text.Contains(w, StringComparison.OrdinalIgnoreCase))) continue;
                if (group != action.Group)
                {
                    group = action.Group;
                    var heading = Heading(group);
                    heading.Margin = new Thickness(10, 6, 0, 3);
                    results.Rows.Children.Add(heading);
                }
                var title = new TextBlock { Text = action.Title, TextTrimming = TextTrimming.CharacterEllipsis };
                var hint = Note(action.Hint);
                hint.FontFamily = "Consolas";
                hint.Margin = new Thickness(12, 0, 0, 0);
                hint.MaxWidth = 140;
                hint.TextWrapping = TextWrapping.NoWrap;
                hint.TextTrimming = TextTrimming.CharacterEllipsis;
                var row = new Button { Content = FormPreview.WithSide(title, hint), Classes = { "flat" },
                    HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch };
                AutomationProperties.SetName(row, $"{action.Group}, {action.Title} {action.Hint}".TrimEnd());
                void Choose() => dialog.Close(action);
                results.Register(row, Choose);
                results.Rows.Children.Add(row);
            }
            if (results.Rows.Children.Count == 0) results.Rows.Children.Add(Note("No matches. Try a shorter search."));
        }

        results.Search.PropertyChanged += (_, e) => { if (e.Property == TextBox.TextProperty) Filter(); };
        Filter();
        dialog.Opened += (_, _) => results.Search.Focus();
        var choice = await dialog.ShowDialog<StudioAction?>(this);
        if (choice == null) previous?.Focus();
        else choice.Invoke();
    }
}
