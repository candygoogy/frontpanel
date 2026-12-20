using System.Globalization;
using System.Text.Json;
using Frontpanel.Core;

namespace Frontpanel.Desktop;

public enum DraftStatus { Valid, Invalid, NeedsMapping }

public sealed class EditorSession : RunSource
{
    // Share unchanged data between revisions. Every edit replaces the affected arrays and values.
    private sealed record Revision(Project Project, Dictionary<string, string> Values, string Tool);
    private readonly Stack<Revision> undo = new();
    private readonly Stack<Revision> redo = new();
    private Revision current = new(new Project(1, "Untitled", "terminal", "dark", "tool", [], [], []), new(), "tool");
    private object? lastEdit;

    public override Project Design => current.Project;
    public override string Tool => current.Tool;

    public void Open(Project project)
    {
        ProjectValidation.Validate(project);
        var values = project.Fields.ToDictionary(f => f.Id, f => f.Default.ValueKind switch
        {
            JsonValueKind.String => f.Default.GetString()!,
            JsonValueKind.Undefined => f.Kind switch
            {
                "choice" => f.Options![0],
                "integer" => Math.Clamp(0, f.Min!.Value, f.Max!.Value).ToString(CultureInfo.InvariantCulture),
                "checkbox" => "false",
                _ => ""
            },
            _ => f.Default.GetRawText()
        });
        Commit(new(project, values, project.Tool));
    }

    public void SetAppearance(string name, string icon, string theme) =>
        SetAppearance(name, icon, theme, Design.Accent);

    public void SetAppearance(string name, string icon, string theme, string? accent) =>
        Commit(current with { Project = Design with { Name = name, Icon = icon, Theme = theme, Accent = accent } });

    public void SavePreset(string name, IEnumerable<string> ids, string? replace = null)
    {
        var presets = (Design.Presets ?? []).ToList();
        var values = ids.Distinct().ToDictionary(id => id, id => current.Values.TryGetValue(id, out var value)
            ? value : throw new FormatException("Select an existing field."));
        var preset = new Preset(name.Trim(), values);
        if (replace == null) presets.Add(preset);
        else presets[PresetIndex(replace)] = preset;
        Commit(current with { Project = Design with { Presets = presets.ToArray() } });
    }

    private int PresetIndex(string name)
    {
        int index = Array.FindIndex(Design.Presets ?? [], p => p.Name == name);
        return index >= 0 ? index : throw new FormatException("Preset not found.");
    }

    public void RemovePreset(string name)
    {
        var presets = (Design.Presets ?? []).ToList();
        presets.RemoveAt(PresetIndex(name));
        Commit(current with { Project = Design with { Presets = presets.Count == 0 ? null : presets.ToArray() } });
    }

    public void ApplyPreset(string name)
    {
        int index = PresetIndex(name);
        var preset = Design.Presets![index];
        var values = new Dictionary<string, string>(current.Values);
        foreach (var (id, value) in preset.Values) values[id] = value;
        if (preset.Values.Any(pair => Value(pair.Key) != pair.Value))
            Commit(current with { Values = values });
    }

    public void SetFile(string id, string path)
    {
        var field = Design.Fields.Single(f => f.Id == id);
        if (field.Kind == "openFile" && !File.Exists(path))
            throw new ArgumentException("Choose an existing input file.");
        if (field.Kind == "saveFile" && Path.Exists(path))
            throw new ArgumentException("Choose a new output file.");
        SetValue(id, path);
    }

    public DraftStatus Status { get; private set; }
    public string? DraftError { get; private set; }
    internal int? DraftErrorOffset { get; private set; }
    public Command? Pending { get; private set; }
    public bool CanUndo => undo.Count > 0;
    public bool CanRedo => redo.Count > 0;
    public override bool CanUseDesign => Status == DraftStatus.Valid;
    public override string Value(string id) => current.Values[id];
    public string CommandText => CommandLine.Format(new(current.Tool, Preview?.Arguments ?? DisplayArguments()));

    internal static Project VideoExample()
    {
        using var resource = typeof(EditorSession).Assembly.GetManifestResourceStream("VideoCompressor")!;
        using var reader = new StreamReader(resource);
        return ProjectJson.Read(reader.ReadToEnd()) with { Theme = "dark" };
    }

    public void LoadExample()
    {
        var project = VideoExample();
        var values = project.Fields.ToDictionary(f => f.Id, f => f.Default.ToString());
        values["input"] = "input.mp4";
        values["output"] = "output.mp4";
        Commit(new(project, values, project.Tool));
    }

    private static Argument[] Literals(Command command) =>
        command.Arguments.Select(x => (Argument)new Argument.Literal(x)).ToArray();

    public void Import(string text)
    {
        var command = CommandLine.Parse(text);
        Commit(new(ImportedDesign(command), new(), command.Tool));
    }

    internal static Project ImportedDesign(Command command) =>
        new(1, command.PortableTool, "terminal", "dark", command.PortableTool, Literals(command), [], []);

    internal ToolProfiles? Profiles { get; set; }
    internal List<FieldSuggestion> Suggestions() => FieldSuggestions.Find(Design, Profiles, Value);

    internal void ApplySuggestions(IEnumerable<int> selected, bool keepDefaults)
    {
        var indexes = selected.ToHashSet();
        if (indexes.Count == 0) return;
        var suggestions = Suggestions().Where(s => indexes.Contains(s.Index)).ToArray();
        if (suggestions.Length != indexes.Count)
            throw new FormatException("The arguments changed. Review suggestions again.");

        foreach (var item in suggestions)
            if (item.Field.ShowWhen is { } rule && !current.Values.ContainsKey(rule.Field) &&
                !suggestions.Any(s => s.Field.Id == rule.Field))
                throw new FormatException($"Also select the controlling field for {item.Field.Label}.");
        var args = Design.Arguments.ToArray();
        var values = new Dictionary<string, string>(current.Values);
        var fields = Design.Fields.ToList();
        var rows = Design.Rows.ToList();
        foreach (var item in suggestions)
        {
            var field = keepDefaults ? item.Field : item.Field with { Default = default };
            string token = ((Argument.Literal)args[item.Index]).Value;
            bool toggle = field.Kind == "checkbox";
            args[item.Index] = toggle ? new Argument.Conditional(field.Id, [token])
                : new Argument.Reference(field.Id, item.Prefix);
            values.Add(field.Id, toggle ? "true" : token[(item.Prefix?.Length ?? 0)..]);
            fields.Add(field);
            rows.Add([field.Id]);
        }
        var project = Design with { Arguments = args, Fields = fields.ToArray(), Rows = rows.ToArray() };
        Commit(new(project, values, current.Tool));
    }

    public static string? Binding(Argument argument) => argument switch
    {
        Argument.Reference r => r.Field,
        Argument.Conditional c => c.When,
        _ => null
    };

    public int Position(string id) => Array.FindIndex(Design.Arguments, a => Binding(a) == id);

    public string Token(int index) => Design.Arguments[index] switch
    {
        Argument.Literal literal => literal.Value,
        Argument.Reference r => r.Prefix + Value(r.Field),
        Argument.Conditional c => string.Join(" ", c.Tokens),
        _ => throw new InvalidOperationException()
    };

    internal IEnumerable<int> ActivePositions() => ArgumentBuilder.ActivePositions(Design, current.Values);

    private string[] DisplayArguments() => ActivePositions().SelectMany(i =>
        Design.Arguments[i] is Argument.Conditional c ? c.Tokens : new[] { Token(i) }).ToArray();

    private bool IsShared(string id) => Design.Arguments.Count(a => Binding(a) == id) > 1;

    public void Bind(int argumentIndex, Field field, object? edit = null, string? prefix = null)
    {
        var id = Binding(Design.Arguments[argumentIndex]);
        if (id != null && id != field.Id)
            throw new ArgumentException("Editing a control must preserve its field ID.");
        var token = Token(argumentIndex);
        if (Design.Arguments[argumentIndex] is Argument.Reference reference) prefix = reference.Prefix;
        if (prefix != null)
        {
            if (field.Kind == "checkbox" || !token.StartsWith(prefix, StringComparison.Ordinal))
                throw new FormatException("Unbind this option before turning the whole argument into a switch.");
            token = token[prefix.Length..];
        }
        var args = Design.Arguments.ToArray();
        var values = new Dictionary<string, string>(current.Values);
        var previous = id == null ? null : Design.Fields.Single(f => f.Id == id);
        var previousKind = previous?.Kind;
        if (previous != null)
            field = field with { Section = previous.Section, Wide = previous.Wide, ShowWhen = previous.ShowWhen };
        if (id != null && previousKind != field.Kind &&
            (IsShared(id) || args[argumentIndex] is Argument.Conditional { Tokens.Length: > 1 }))
            throw new FormatException("Unbind shared or grouped arguments before changing the control type.");
        if (previous != null && previousKind != field.Kind &&
            Design.Presets?.FirstOrDefault(p => p.Values.ContainsKey(previous.Id)) is { } preset)
            throw new FormatException($"Remove {previous.Label} from preset {preset.Name} before changing its type.");
        // Preserve the original argument group when updating a checkbox label or default.
        if (field.Kind == "checkbox" && previousKind != "checkbox")
        {
            args[argumentIndex] = new Argument.Conditional(field.Id, [token]);
            values[field.Id] = "true";
        }
        else if (field.Kind != "checkbox")
        {
            args[argumentIndex] = new Argument.Reference(field.Id, prefix);
            values[field.Id] = token;
        }
        var project = Design with
        {
            Arguments = args,
            Fields = id == null ? [.. Design.Fields, field] : Design.Fields.Select(f => f.Id == id ? field : f).ToArray(),
            Rows = id == null ? [.. Design.Rows, new[] { field.Id }] : Design.Rows
        };
        Commit(new(project, values, current.Tool), edit);
    }

    public void Unbind(int index)
    {
        var id = Binding(Design.Arguments[index])!;
        var args = Design.Arguments.ToArray();
        if (args[index] is Argument.Conditional c)
            args = [.. args.Take(index), .. c.Tokens.Select(t => new Argument.Literal(t)), .. args.Skip(index + 1)];
        else
            args[index] = new Argument.Literal(Token(index));
        var values = new Dictionary<string, string>(current.Values);
        if (!IsShared(id)) values.Remove(id);
        Commit(current with { Project = KeepFields(Design with { Arguments = args }, values), Values = values });
    }

    private static Project KeepFields(Project project, Dictionary<string, string> values)
    {
        var rows = project.Rows.Select(r => r.Where(values.ContainsKey).ToArray()).Where(r => r.Length != 0).ToArray();
        var fields = project.Fields.Where(f => values.ContainsKey(f.Id))
            .Select(f => f.ShowWhen is { } rule && !values.ContainsKey(rule.Field) ? f with { ShowWhen = null } : f);
        var presets = project.Presets?.Select(p => p with
        {
            Values = p.Values.Where(pair => values.ContainsKey(pair.Key)).ToDictionary()
        }).Where(p => p.Values.Count > 0).ToArray();
        return project with { Fields = ClearSingleWidths(rows, fields), Rows = rows,
            Presets = presets is { Length: > 0 } ? presets : null };
    }

    private static Field[] ClearSingleWidths(string[][] rows, IEnumerable<Field> fields)
    {
        var singles = rows.Where(r => r.Length == 1).Select(r => r[0]).ToHashSet();
        return fields.Select(f => f.Wide && singles.Contains(f.Id) ? f with { Wide = false } : f).ToArray();
    }

    public void SetValue(string fieldId, string value, object? edit = null)
    {
        if (Value(fieldId) == value) return;
        var values = new Dictionary<string, string>(current.Values) { [fieldId] = value };
        Commit(current with { Values = values }, edit);
    }

    public void DiscardDraft()
    {
        Status = DraftStatus.Valid;
        Pending = null;
        DraftError = null;
        DraftErrorOffset = null;
    }

    public void ApplyDraft(string text)
    {
        DiscardDraft();
        try
        {
            var next = CommandLine.Parse(text);
            var prior = Preview?.Arguments ?? DisplayArguments();
            if (next.Tool == current.Tool && prior.SequenceEqual(next.Arguments)) return;
            if (Design.Fields.Length == 0)
            {
                Commit(new(Design with { Tool = next.PortableTool, Arguments = Literals(next) }, new(), next.Tool));
                return;
            }

            // Only transfer bindings positionally for clear replacements. Insertions, moves,
            // repeated values and changes to a bound option's flag require a user's mapping.
            var active = ActivePositions().ToArray();
            var expanded = active.SelectMany(i => Enumerable.Repeat(i,
                Design.Arguments[i] is Argument.Conditional c ? c.Tokens.Length : 1)).ToArray();
            if (RequiresMapping(prior, next.Arguments, expanded))
            {
                if (Design.Fields.Any(f => IsShared(f.Id) || Position(f.Id) < 0) ||
                    Design.Arguments.Any(a => a is Argument.Conditional { Tokens.Length: > 1 }))
                    throw new FormatException("Edit shared values and grouped switches in the form. Unbind them before remapping.");
                Pending = next;
                Status = DraftStatus.NeedsMapping;
                DraftError = "Choose a destination for each field or remove its binding.";
                return;
            }
            // The command omits unchecked switches. Keep their slots in the design.
            var args = Design.Arguments.ToArray();
            var values = new Dictionary<string, string>(current.Values);
            for (int i = 0; i < expanded.Length; i++)
            {
                if (prior[i] == next.Arguments[i]) continue;
                if (args[expanded[i]] is Argument.Reference reference)
                    values[reference.Field] = next.Arguments[i][(reference.Prefix?.Length ?? 0)..];
                else
                    args[expanded[i]] = new Argument.Literal(next.Arguments[i]);
            }
            var project = Design with { Tool = next.PortableTool, Arguments = args };
            CommitDraft(project, values, next);
        }
        catch (FormatException error)
        {
            Status = DraftStatus.Invalid;
            DraftError = error.Message;
            DraftErrorOffset = (error as CommandSyntaxException)?.Offset;
        }
    }

    private bool RequiresMapping(string[] prior, string[] next, int[] active)
    {
        if (prior.Length != next.Length) return true;
        var oldValues = prior.CountBy(value => value).ToDictionary();
        var newValues = next.CountBy(value => value).ToDictionary();
        for (int i = 0; i < next.Length; i++)
        {
            if (prior[i] == next[i]) continue;
            if (oldValues.ContainsKey(next[i]) || newValues.ContainsKey(prior[i]) ||
                oldValues[prior[i]] > 1 || newValues[next[i]] > 1 ||
                Design.Arguments[active[i]] is Argument.Conditional ||
                (Design.Arguments[active[i]] is Argument.Reference { Prefix: { } prefix } &&
                    !next[i].StartsWith(prefix, StringComparison.Ordinal)) ||
                (Design.Arguments[active[i]] is Argument.Literal && prior[i].StartsWith('-') && i + 1 < next.Length &&
                    Binding(Design.Arguments[active[i + 1]]) != null))
                return true;
        }
        return false;
    }

    // -1 explicitly removes a binding. Never infer one from a missing selection.
    public void ResolveDraft(Dictionary<string, int> assignments)
    {
        if (Pending == null) throw new InvalidOperationException("No mapping is pending.");
        try { ApplyMapping(Pending, assignments); }
        catch (ProjectValidationException error) { DraftError = error.Message; }
    }

    private void ApplyMapping(Command command, Dictionary<string, int> assignments)
    {
        var args = Literals(command);
        int separator = Array.IndexOf(command.Arguments, "--");
        var values = new Dictionary<string, string>();
        foreach (var field in Design.Fields)
        {
            if (!assignments.TryGetValue(field.Id, out int index) || index < -1 || index >= args.Length)
                throw new ProjectValidationException(field.Id, "Select a destination.");
            if (index == -1) continue;
            if (args[index] is not Argument.Literal literal)
                throw new ProjectValidationException(field.Id, "This argument is already assigned.");
            var original = Design.Arguments[Position(field.Id)];
            bool conditional = original is Argument.Conditional;
            // An explicit remap may change --size 10 into --size=10 or the reverse.
            var prefix = !conditional && (separator < 0 || index < separator)
                ? CommandLine.OptionPrefix(literal.Value) : null;
            args[index] = conditional
                ? new Argument.Conditional(field.Id, [literal.Value]) : new Argument.Reference(field.Id, prefix);
            values.Add(field.Id, conditional ? "true" : literal.Value[(prefix?.Length ?? 0)..]);
        }
        var project = KeepFields(Design with { Tool = command.PortableTool, Arguments = args }, values);
        CommitDraft(project, values, command);
    }

    private void CommitDraft(Project project, Dictionary<string, string> values, Command command)
    {
        if (project.Fields.Any(f => f.ShowWhen?.Option != null) &&
            !ArgumentBuilder.Build(project, values).Arguments.SequenceEqual(command.Arguments))
            throw new ProjectValidationException("command", "The edited command conflicts with a conditional option. Change its controlling field in the form.");
        Commit(new(project, values, command.Tool));
    }

    // The section spans an inclusive range. Width applies only to the selected pair, and -1 means equal.
    public void SetLayout(string id, int first, int last, string? section, int wideColumn, VisibilityRule? rule)
    {
        var rows = Design.Rows;
        int index = Array.FindIndex(rows, row => row.Contains(id));
        if (index < 0) throw new ArgumentException("Unknown field.", nameof(id));
        if (first < 0 || index < first) throw new ArgumentOutOfRangeException(nameof(first));
        if (last >= rows.Length || index > last) throw new ArgumentOutOfRangeException(nameof(last));
        if (wideColumn is < -1 or > 1 || (rows[index].Length == 1 && wideColumn != -1))
            throw new ArgumentOutOfRangeException(nameof(wideColumn));

        var members = rows[first..(last + 1)].SelectMany(row => row).ToHashSet();
        var title = string.IsNullOrWhiteSpace(section) ? null : section.Trim();
        var fields = Design.Fields.Select(field =>
        {
            if (!members.Contains(field.Id)) return field;
            int column = Array.IndexOf(rows[index], field.Id);
            return field with
            {
                Section = title,
                Wide = column < 0 || rows[index].Length == 1 ? field.Wide : column == wideColumn,
                ShowWhen = field.Id == id ? rule : field.ShowWhen
            };
        }).ToArray();
        if (!fields.SequenceEqual(Design.Fields))
            Commit(current with { Project = Design with { Fields = fields } });
    }

    // Row is an index in the original layout. Column zero inserts before it, one joins it.
    public void Move(string fieldId, int row, int column)
    {
        var rows = Design.Rows.ToList();
        int source = rows.FindIndex(r => r.Contains(fieldId));
        if (source < 0 || row < 0 || row > rows.Count || column is < 0 or > 1)
            throw new ArgumentOutOfRangeException(nameof(row));
        if (column == 1 && (row == rows.Count || source == row || rows[row].Length != 1)) return;
        rows[source] = rows[source].Where(id => id != fieldId).ToArray();
        if (column == 1) rows[row] = [rows[row][0], fieldId];
        else rows.Insert(row, [fieldId]);
        var fields = Design.Fields;
        if (column == 1)
        {
            var section = fields.Single(f => f.Id == rows[row][0]).Section;
            fields = fields.Select(f => f.Id == fieldId ? f with { Section = section } : f).ToArray();
        }
        var result = rows.Where(r => r.Length > 0).ToArray();
        SetRows(result, ClearSingleWidths(result, fields));
    }

    public void Shift(string id, int step)
    {
        var order = Design.Rows.SelectMany(row => row).ToList();
        int index = order.IndexOf(id);
        if (index + step < 0 || index + step >= order.Count) return;
        var other = order[index + step];
        // Swapping controls keeps the section and width of each layout slot.
        var left = Design.Fields.Single(f => f.Id == id);
        var right = Design.Fields.Single(f => f.Id == other);
        var fields = Design.Fields.Select(f => f.Id == id ? f with { Section = right.Section, Wide = right.Wide }
            : f.Id == other ? f with { Section = left.Section, Wide = left.Wide } : f).ToArray();
        SetRows(Design.Rows.Select(r => r.Select(x => x == id ? other : x == other ? id : x).ToArray()).ToArray(), fields);
    }

    private void SetRows(string[][] rows, Field[] fields)
    {
        if (Design.Rows.Length == rows.Length && Design.Rows.Zip(rows).All(pair => pair.First.SequenceEqual(pair.Second)))
            return;
        Commit(current with { Project = Design with { Rows = rows, Fields = fields } });
    }

    private void Commit(Revision next, object? edit = null)
    {
        Command? command = null;
        string? error = null;
        try { command = ArgumentBuilder.Build(next.Project, next.Values); }
        catch (ProjectValidationException)
        {
            // An empty picker blocks the preview, but the rest of the form must stay editable.
            // Check every other value so a missing file cannot mask a bad slider or option.
            var fields = ProjectValidation.Validate(next.Project);
            foreach (var (id, value) in next.Values)
            {
                var field = fields[id];
                if (field.Kind is "openFile" or "saveFile" && string.IsNullOrWhiteSpace(value))
                    error ??= $"Choose a file for {field.Label}.";
                else
                    ProjectValidation.Normalize(field, value);
            }
            if (error == null) throw;
        }
        if ((Preview != null || InputError != null) && (edit == null || !ReferenceEquals(edit, lastEdit)))
            undo.Push(current);
        lastEdit = edit;
        redo.Clear();
        ChangingTool(next.Tool);
        current = next;
        Preview = command;
        InputError = error;
        DiscardDraft();
    }

    internal void EndEdit() => lastEdit = null;

    public void Undo() => Restore(undo, redo);
    public void Redo() => Restore(redo, undo);

    private void Restore(Stack<Revision> source, Stack<Revision> target)
    {
        if (!source.TryPop(out var revision)) return;
        target.Push(current);
        ChangingTool(revision.Tool);
        current = revision;
        lastEdit = null;
        DiscardDraft();
        InputError = null;
        try { Preview = ArgumentBuilder.Build(current.Project, current.Values); }
        catch (ProjectValidationException ex) { Preview = null; InputError = ex.Message; }
    }
}
