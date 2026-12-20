namespace Frontpanel.Core;

public static class ArgumentBuilder
{
    public static Command Build(Project project, IReadOnlyDictionary<string, string> values)
    {
        var fields = ProjectValidation.Validate(project);
        // A caller's dictionary may ignore case. Match only the IDs actually supplied.
        var resolved = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (id, value) in values)
        {
            if (!fields.TryGetValue(id, out var field))
                throw new ProjectValidationException(id, "Unknown field.");
            resolved.Add(id, ProjectValidation.Normalize(field, value));
        }

        foreach (var field in project.Fields)
        {
            if (!resolved.ContainsKey(field.Id))
                resolved.Add(field.Id, ProjectValidation.Normalize(field, ProjectValidation.DefaultValue(field)));
        }

        var args = new List<string>();
        foreach (int i in ActivePositions(project, resolved))
        {
            switch (project.Arguments[i])
            {
                case Argument.Literal literal:
                    args.Add(literal.Value);
                    break;
                case Argument.Reference reference:
                    args.Add(reference.Prefix + resolved[reference.Field]);
                    break;
                case Argument.Conditional group:
                    args.AddRange(group.Tokens);
                    break;
            }
        }
        return new Command(project.Tool, args.ToArray());
    }

    // Ordinary visibility is cosmetic. Only explicit conditional options omit argv entries.
    public static IEnumerable<int> ActivePositions(Project project, IReadOnlyDictionary<string, string> values)
    {
        var omitted = project.Fields.Where(f => f.ShowWhen is { Option: not null } rule &&
            values[rule.Field] != rule.Value).Select(f => f.Id).ToHashSet();
        var args = project.Arguments;
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] is Argument.Conditional group && (values[group.When] != "true" || omitted.Contains(group.When)))
                continue;
            if (args[i] is Argument.Reference reference && omitted.Contains(reference.Field)) continue;
            if (args[i] is Argument.Literal && i + 1 < args.Length &&
                args[i + 1] is Argument.Reference { Prefix: null } next && omitted.Contains(next.Field)) continue;
            yield return i;
        }
    }
}
