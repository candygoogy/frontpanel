namespace Frontpanel.Core;

public static class ArgumentBuilder
{
    public static Command Build(Project project, IReadOnlyDictionary<string, string> values)
    {
        var fields = ProjectValidation.Validate(project);
        foreach (var id in values.Keys)
            if (!fields.ContainsKey(id))
                throw new ProjectValidationException(id, "Unknown field.");

        var resolved = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var field in project.Fields)
        {
            string? value = values.TryGetValue(field.Id, out var supplied)
                ? supplied : ProjectValidation.DefaultValue(field);
            resolved.Add(field.Id, ProjectValidation.Normalize(field, value));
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
                    args.Add(resolved[reference.Field]);
                    break;
                case Argument.Conditional group when resolved[group.When] == "true":
                    args.AddRange(group.Tokens);
                    break;
            }
        }
        return new Command(project.Tool, args.ToArray());
    }
}
