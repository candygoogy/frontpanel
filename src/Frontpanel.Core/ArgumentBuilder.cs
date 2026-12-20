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
        foreach (var argument in project.Arguments)
        {
            switch (argument)
            {
                case Argument.Literal literal:
                    args.Add(literal.Value);
                    break;
                case Argument.Reference reference:
                    args.Add(reference.Prefix + resolved[reference.Field]);
                    break;
                case Argument.Conditional group when resolved[group.When] == "true":
                    args.AddRange(group.Tokens);
                    break;
            }
        }
        return new Command(project.Tool, args.ToArray());
    }
}
