using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Threading;
using Frontpanel.Core;

namespace Frontpanel.Desktop;

public sealed partial class MainWindow
{
    private readonly List<Button> argumentButtons = new();
    private readonly Dictionary<int, string> flags = new();
    private int[] linkedArguments = [];
    private Dictionary<int, FieldSuggestion> suggestions = [];

    private string Flag(int index) => flags.GetValueOrDefault(index, $"#{index + 1}");

    private void BuildCommandStrip()
    {
        CommandTool.Text = Project.Tool;
        ToolTip.SetTip(CommandTool, Project.Tool);
        Tokens.Children.Clear();
        argumentButtons.Clear();
        flags.Clear();
        SuggestFields.IsVisible = suggestions.Count != 0;
        SuggestionCount.Text = $"Suggestions ({suggestions.Count})";
        var args = Project.Arguments;
        var rules = new ProfileMatch(Project, editor.Profiles?.For(Project.Tool)).Rules;
        bool positional = false;
        for (int i = 0; i < args.Length; i++)
        {
            // Group only for layout. Each argument keeps its own index, focus and click target.
            var group = new StackPanel { Orientation = Orientation.Horizontal };
            if (args[i] is Argument.Literal { Value: "--" }) positional = true;
            if (!positional && i + 1 < args.Length && args[i] is Argument.Literal flag &&
                FieldSuggestions.Pairs(Project.Tool, flag.Value, args[i + 1], rules))
            {
                group.Children.Add(CreateToken(i));
                i++;
                flags[i] = flag.Value;
            }

            if (args[i] is Argument.Reference { Prefix: { } prefix }) flags[i] = prefix;
            if (args[i] is Argument.Conditional { Tokens: [var option] } && FieldSuggestions.IsFlag(option))
                flags[i] = option;
            if (suggestions.TryGetValue(i, out var suggestion))
            {
                if (suggestion.Prefix != null) flags[i] = suggestion.Prefix;
                else if (suggestion.Field.Kind == "checkbox" && suggestion.Option != null) flags[i] = suggestion.Option;
            }
            var value = CreateToken(i);
            group.Children.Add(value);
            var box = new Border { Child = group, Tag = i, Classes = { "argumentGroup" } };
            if (EditorSession.Binding(args[i]) is { } id)
            {
                box.Classes.Add("linked");
                if (group.Children.Count == 2) value.Classes.Add("paired");
                LinkHover(box, id);
            }
            Tokens.Children.Add(box);
        }
    }

    private void RevealArgument()
    {
        if (preview || selected < 0 || selected >= argumentButtons.Count) return;
        var token = argumentButtons[selected];
        Dispatcher.UIThread.Post(() => token.BringIntoView(), DispatcherPriority.Loaded);
    }

    private Button CreateToken(int index)
    {
        var button = new Button { Classes = { "token" }, Tag = index };
        button.Classes.Set("bound", EditorSession.Binding(Project.Arguments[index]) != null);
        button.Click += (_, _) => GoToArgument(index);
        button.ContextMenu = ArgumentMenu(index);
        argumentButtons.Add(button);
        return button;
    }

    private void GoToArgument(int index)
    {
        if (preview) SetMode(false);
        Select(index);
        if (SelectedId is { } id) form.FocusField(id);
        Layers.Children.OfType<Button>().FirstOrDefault(b => b.Classes.Contains("active"))?.BringIntoView();
    }

    private void LinkHover(Control control, string id)
    {
        if (preview) return;
        control.PointerEntered += (_, _) => HighlightRelated(id);
        control.PointerExited += (_, _) => HighlightRelated(null);
    }

    private void HighlightRelated(string? id)
    {
        if (active == null) return;
        foreach (var button in argumentButtons.Concat(Layers.Children.OfType<Button>()))
        {
            int position = (int)button.Tag!;
            button.Classes.Set("related", id != null && position >= 0 &&
                EditorSession.Binding(Project.Arguments[position]) == id);
        }
        form.HighlightRelated(id);
    }

    private void ShowLinkedArguments(string? id)
    {
        linkedArguments = id == null ? [] : Enumerable.Range(0, Project.Arguments.Length)
            .Where(i => EditorSession.Binding(Project.Arguments[i]) == id).ToArray();
        if (linkedArguments.Length < 2) return;
        int current = Array.IndexOf(linkedArguments, selected);
        NextArgument.Content = $"Use {current + 1} of {linkedArguments.Length}  →";
        NextArgument.IsVisible = true;
    }

    private void SelectNextArgument()
    {
        int current = Array.IndexOf(linkedArguments, selected);
        if (current >= 0) Select(linkedArguments[(current + 1) % linkedArguments.Length]);
    }
}
