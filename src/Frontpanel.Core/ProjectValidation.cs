using System.Globalization;
using System.Text.Json;

namespace Frontpanel.Core;

public static class ProjectValidation
{
    public static Dictionary<string, Field> Validate(Project project)
    {
        if (project.Version != 1)
            throw new ProjectValidationException("$.version", "Only version 1 is supported.");
        RequireName(project.Name, "$.name");
        RequireName(project.Icon, "$.icon");
        if (project.Theme is not ("system" or "light" or "dark"))
            throw new ProjectValidationException("$.theme", "Expected system, light or dark.");
        AccentPalette.Get(project.Accent);
        RequireName(project.Tool, "$.tool");
        if (project.Tool.IndexOfAny("\\/:*?\"<>|".ToCharArray()) >= 0 ||
            project.Tool.EndsWith('.') || project.Tool.EndsWith(' '))
            throw new ProjectValidationException("$.tool", "Use a portable executable name without a path.");

        var fields = new Dictionary<string, Field>(StringComparer.Ordinal);
        for (int i = 0; i < project.Fields.Length; i++)
        {
            var field = project.Fields[i] ?? throw new ProjectValidationException($"$.fields[{i}]", "Expected a field.");
            RequireName(field.Id, $"$.fields[{i}].id");
            if (!fields.TryAdd(field.Id, field))
                throw new ProjectValidationException($"$.fields[{i}].id", "Duplicate field ID.");
            ValidateField(field);
        }

        foreach (var field in fields.Values)
        {
            if (field.Section != null) RequireName(field.Section, field.Id + ".section");
            if (field.ShowWhen is not { } rule) continue;
            if (field.Kind is "openFile" or "saveFile")
                throw new ProjectValidationException(field.Id, "File pickers must stay visible. Clear the visibility rule first.");
            if (rule.Field == null || !fields.TryGetValue(rule.Field, out var source) ||
                source.ShowWhen != null || source.Kind is not ("checkbox" or "choice") ||
                !(source.Kind == "checkbox" ? rule.Value is "true" or "false" : source.Options!.Contains(rule.Value)))
                throw new ProjectValidationException(field.Id,
                    $"Check the visibility rule for {field.Label}. Choose an always-visible checkbox or choice and a valid value.");
        }

        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var preset in project.Presets ?? [])
        {
            if (preset == null) throw new ProjectValidationException("$.presets", "Expected a preset.");
            RequireName(preset.Name, "$.presets");
            if (!names.Add(preset.Name.Trim()))
                throw new ProjectValidationException("$.presets", "Choose a unique preset name.");
            if (preset.Values is not { Count: > 0 })
                throw new ProjectValidationException(preset.Name, "Include at least one setting.");
            foreach (var (id, value) in preset.Values)
            {
                if (!fields.TryGetValue(id, out var field) || field.Kind is "openFile" or "saveFile")
                    throw new ProjectValidationException(preset.Name, "Choose an existing field other than a file picker.");
                try { Normalize(field, value); }
                catch (ProjectValidationException ex)
                {
                    throw new ProjectValidationException(preset.Name, $"Update the preset value for {field.Label}. {ex.Message}", ex);
                }
            }
        }

        var remaining = new HashSet<string>(fields.Keys, StringComparer.Ordinal);
        for (int i = 0; i < project.Rows.Length; i++)
        {
            var row = project.Rows[i];
            if (row is not { Length: 1 or 2 })
                throw new ProjectValidationException($"$.rows[{i}]", "Expected one or two controls.");
            foreach (string id in row)
                if (!remaining.Remove(id))
                    throw new ProjectValidationException($"$.rows[{i}]", "Unknown or repeated field.");
            if (row.All(id => fields[id].Wide))
                throw new ProjectValidationException($"$.rows[{i}]", "Only one control in a pair can be wider.");
            if (row.Length == 2 && fields[row[0]].Section != fields[row[1]].Section)
                throw new ProjectValidationException($"$.rows[{i}]", "Paired controls must share a section.");
        }
        if (remaining.Count > 0)
            throw new ProjectValidationException(remaining.First(), "Field is missing from the layout.");

        for (int i = 0; i < project.Arguments.Length; i++)
        {
            bool valid = project.Arguments[i] switch
            {
                Argument.Literal literal => IsToken(literal.Value),
                Argument.Reference reference => reference.Field != null && fields.ContainsKey(reference.Field) &&
                    (reference.Prefix == null || CommandLine.OptionPrefix(reference.Prefix) == reference.Prefix),
                Argument.Conditional group => group.When != null && fields.TryGetValue(group.When, out var field) &&
                    field.Kind == "checkbox" && group.Tokens is { Length: > 0 } && group.Tokens.All(IsToken),
                _ => false
            };
            string? id = project.Arguments[i] switch
            {
                Argument.Reference r => r.Field,
                Argument.Conditional c => c.When,
                _ => null
            };
            if (valid && id != null && fields[id].ShowWhen?.Option is { } flag)
            {
                string prefix = flag + (flag.StartsWith('/') ? ":" : "=");
                valid = CommandLine.OptionPrefix(prefix) == prefix && (project.Arguments[i] switch
                {
                    Argument.Reference { Prefix: null } => i > 0 && project.Arguments[i - 1] is Argument.Literal prior && prior.Value == flag,
                    Argument.Reference r => r.Prefix == prefix,
                    Argument.Conditional c => c.Tokens.Length == 1 && c.Tokens[0] == flag,
                    _ => false
                });
                if (!valid) throw new ProjectValidationException(id, $"Keep conditional option {flag} with its field or clear its visibility rule.");
            }
            if (!valid)
                throw new ProjectValidationException($"$.arguments[{i}]", "Invalid argument or field reference.");
        }
        return fields;
    }

    private static void RequireName(string value, string location)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Any(char.IsControl))
            throw new ProjectValidationException(location, "Expected a nonempty name without control characters.");
    }

    private static bool IsToken(string value) => value != null && value.IndexOfAny(['\0', '\r', '\n']) < 0;

    public static void ValidateField(Field field)
    {
        RequireName(field.Label, field.Id);
        if (field.Kind is not ("integer" or "choice" or "text" or "checkbox" or "openFile" or "saveFile"))
            throw new ProjectValidationException(field.Id, "Unknown field kind.");
        if (field.Kind == "integer" ? field.Min is null || field.Max is null || field.Min > field.Max
                                    : field.Min != null || field.Max != null)
            throw new ProjectValidationException(field.Id, "Only integers require ordered minimum and maximum bounds.");
        if (field.Kind == "choice")
        {
            if (field.Options is not { Length: > 0 } || !field.Options.All(IsToken) ||
                field.Options.Distinct(StringComparer.Ordinal).Count() != field.Options.Length)
                throw new ProjectValidationException(field.Id, "Expected a nonempty list of distinct choices.");
        }
        else if (field.Options != null)
            throw new ProjectValidationException(field.Id, "Only choices accept options.");

        if (field.Default.ValueKind == JsonValueKind.Undefined)
            return;

        string value;
        try
        {
            value = DefaultValue(field)!;
        }
        catch (InvalidOperationException error)
        {
            // JsonElement unescapes string defaults lazily, after deserialization.
            throw new ProjectValidationException(field.Id, "Invalid JSON default.", error);
        }
        Normalize(field, value);
        if (field.Kind is "openFile" or "saveFile" &&
            (value.StartsWith('/') || value.StartsWith('\\') || value.Contains(':') ||
             value.Split('/', '\\').Contains("..")))
            throw new ProjectValidationException(field.Id, "File defaults must be portable relative paths.");
    }

    internal static string? DefaultValue(Field field) => (field.Kind, field.Default.ValueKind) switch
    {
        ("checkbox", JsonValueKind.Undefined or JsonValueKind.False) => "false",
        ("checkbox", JsonValueKind.True) => "true",
        (_, JsonValueKind.Undefined) => null,
        ("integer", JsonValueKind.Number) => field.Default.GetRawText(),
        (not ("integer" or "checkbox"), JsonValueKind.String) => field.Default.GetString(),
        _ => throw new ProjectValidationException(field.Id, "Default does not match the field type.")
    };

    public static string Normalize(Field field, string? value)
    {
        if (value is null || !IsToken(value))
            throw new ProjectValidationException(field.Id, "Supply a value without newlines or NUL.");
        switch (field.Kind)
        {
            case "integer":
                if (!int.TryParse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int number) ||
                    number < field.Min || number > field.Max)
                    throw new ProjectValidationException(field.Id, $"Expected an integer from {field.Min} to {field.Max}.");
                return number.ToString(CultureInfo.InvariantCulture);
            case "checkbox" when value is not ("true" or "false"):
                throw new ProjectValidationException(field.Id, "Expected true or false.");
            case "choice" when !field.Options!.Contains(value):
                throw new ProjectValidationException(field.Id, "Select a listed option.");
            case "openFile" or "saveFile" when string.IsNullOrWhiteSpace(value):
                throw new ProjectValidationException(field.Id, "Choose a file.");
            default:
                return value;
        }
    }
}
