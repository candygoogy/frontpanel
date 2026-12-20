using Frontpanel.Core;

namespace Frontpanel.Desktop;

// Parse slots, not preview strings. References keep their position even after
// only some of the proposed fields have been applied.
internal sealed class ProfileMatch
{
    internal Dictionary<string, ToolRule> Rules { get; } = new(StringComparer.Ordinal);
    internal Dictionary<int, ToolRule> Positions { get; } = [];
    internal HashSet<int> Verbs { get; } = [];
    private readonly Dictionary<string, List<int>> occurrences = new(StringComparer.Ordinal);
    private readonly Project project;

    internal ProfileMatch(Project project, IReadOnlyDictionary<string, ToolRule>? saved)
    {
        this.project = project;
        if (saved == null || saved.Count == 0) return;
        foreach (var rule in saved.Values)
            if (rule.Subcommand == null) Rules.Add(rule.Flag, rule);
        var args = project.Arguments;
        int first = 0;
        // A declared global switch or value may precede the verb.
        for (; first < args.Length; first++)
        {
            if (args[first] is Argument.Conditional or Argument.Reference { Prefix: not null }) continue;
            if (args[first] is not Argument.Literal lit || lit.Value == "--") break;
            if (CommandLine.OptionPrefix(lit.Value) != null) continue;
            if (!Rules.TryGetValue(lit.Value, out var rule) || rule.Positional) break;
            if (rule.Kind == "checkbox") continue;
            if (first + 1 >= args.Length || !FieldSuggestions.Pairs(project.Tool, lit.Value, args[first + 1], Rules)) break;
            first++;
        }

        foreach (var scope in saved.Values.Select(r => r.Subcommand).OfType<string>().Distinct().OrderByDescending(s => s.Length))
        {
            var words = scope.Split(' ');
            if (first + words.Length > args.Length ||
                !words.Select((word, i) => args[first + i] is Argument.Literal l && l.Value == word).All(x => x)) continue;
            foreach (var rule in saved.Values.Where(r => r.Subcommand == scope)) Rules[rule.Flag] = rule;
            for (int i = first; i < first + words.Length; i++) Verbs.Add(i);
            break;
        }

        int position = 0;
        bool options = true, ambiguous = false;
        for (int i = 0; i < args.Length; i++)
        {
            if (Verbs.Contains(i)) continue;
            if (options)
            {
                if (args[i] is Argument.Conditional group)
                {
                    if (group.Tokens.Length == 1) Record(group.Tokens[0], i);
                    continue;
                }
                if (args[i] is Argument.Reference { Prefix: { } attached }) { Record(attached[..^1], i); continue; }
                if (args[i] is Argument.Literal lit)
                {
                    string token = lit.Value;
                    if (token == "--") { options = false; continue; }
                    if (CommandLine.OptionPrefix(token) is { } prefix) { Record(prefix[..^1], i); continue; }
                    if (Rules.TryGetValue(token, out var rule) && !rule.Positional)
                    {
                        if (rule.Kind == "checkbox") Record(token, i);
                        else if (i + 1 < args.Length && FieldSuggestions.Pairs(project.Tool, token, args[i + 1], Rules))
                            Record(token, ++i);
                        else ambiguous = true;
                        continue;
                    }
                    // Unknown option arity makes subsequent positional numbers unreliable.
                    if (FieldSuggestions.IsFlag(token)) { ambiguous = true; continue; }
                }
            }
            if (!ambiguous && Rules.TryGetValue($"#{++position}", out var positional)) Positions.Add(i, positional);
        }
    }

    private void Record(string flag, int index)
    {
        if (!occurrences.TryGetValue(flag, out var indexes)) occurrences[flag] = indexes = [];
        indexes.Add(index);
    }

    internal void LinkConditions(List<FieldSuggestion> suggestions, Func<string, string>? value)
    {
        for (int index = suggestions.Count - 1; index >= 0; index--)
        {
            var item = suggestions[index];
            if (item.Option == null || !Rules.TryGetValue(item.Option, out var rule) || rule.Driver is not { } driver)
                continue;
            var controller = Controller(driver, rule.Expected, suggestions, value);
            if (controller == null) suggestions.RemoveAt(index);
            else suggestions[index] = item with
            {
                Field = item.Field with { ShowWhen = new(controller.Id, rule.Expected, rule.Flag) },
                Explanation = $"Only when {rule.When}"
            };
        }
    }

    private Field? Controller(string flag, string expected, List<FieldSuggestion> suggestions, Func<string, string>? value)
    {
        if (!occurrences.TryGetValue(flag, out var indexes) || indexes.Count != 1) return null;
        int index = indexes[0];
        if (EditorSession.Binding(project.Arguments[index]) is { } id)
        {
            var field = project.Fields.Single(f => f.Id == id);
            return field.ShowWhen == null && field.Kind == Rules[flag].Kind && value?.Invoke(id) == expected ? field : null;
        }
        var hint = suggestions.FirstOrDefault(s => s.Index == index && s.Option == flag);
        return hint != null && (hint.Field.Kind == "checkbox" || hint.Value == expected) ? hint.Field : null;
    }
}
