using Frontpanel.Core;

namespace Frontpanel.Desktop;

public enum DraftStatus { Valid, Invalid, NeedsMapping }

public sealed class EditorSession
{
    // Share unchanged data between revisions. Every edit replaces the affected arrays and values.
    private sealed record Revision(Project Project, Dictionary<string, string> Values, string Tool);
    private readonly Stack<Revision> undo = new();
    private readonly Stack<Revision> redo = new();
    private Revision current = new(new Project(1, "Untitled", "terminal", "system", "tool", [], [], []), new(), "tool");
    private object? lastEdit;

    public Project Design => current.Project;
    public Command? Preview { get; private set; }
    public string? InputError { get; private set; }
    public DraftStatus Status { get; private set; }
    public string? DraftError { get; private set; }
    public Command? Pending { get; private set; }
    public bool CanUndo => undo.Count > 0;
    public bool CanRedo => redo.Count > 0;
    public bool CanUseDesign => Status == DraftStatus.Valid;
    public string Value(string id) => current.Values[id];
    public string CommandText => CommandLine.Format(new(current.Tool, Preview?.Arguments ?? DisplayArguments()));

    public void LoadExample()
    {
        using var resource = typeof(EditorSession).Assembly.GetManifestResourceStream("VideoCompressor")!;
        using var reader = new StreamReader(resource);
        var project = ProjectJson.Read(reader.ReadToEnd());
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
        var project = new Project(1, command.PortableTool, "terminal", "system", command.PortableTool,
            Literals(command), [], []);
        Commit(new(project, new(), command.Tool));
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
        Argument.Reference r => Value(r.Field),
        Argument.Conditional c => c.Tokens.Single(),
        _ => throw new InvalidOperationException()
    };

    private IEnumerable<int> ActivePositions() => Enumerable.Range(0, Design.Arguments.Length)
        .Where(i => Design.Arguments[i] is not Argument.Conditional c || Value(c.When) == "true");

    private string[] DisplayArguments() => ActivePositions().Select(Token).ToArray();

    public void Bind(int argumentIndex, Field field)
    {
        var id = Binding(Design.Arguments[argumentIndex]);
        if (id != null && id != field.Id)
            throw new ArgumentException("Editing a control must preserve its field ID.");
        var token = Token(argumentIndex);
        var args = Design.Arguments.ToArray();
        var values = new Dictionary<string, string>(current.Values);
        if (field.Kind == "checkbox")
        {
            args[argumentIndex] = new Argument.Conditional(field.Id, [token]);
            values[field.Id] = Design.Arguments[argumentIndex] is Argument.Conditional ? Value(field.Id) : "true";
        }
        else
        {
            args[argumentIndex] = new Argument.Reference(field.Id);
            values[field.Id] = token;
        }
        var project = Design with
        {
            Arguments = args,
            Fields = id == null ? [.. Design.Fields, field] : Design.Fields.Select(f => f.Id == id ? field : f).ToArray(),
            Rows = id == null ? [.. Design.Rows, new[] { field.Id }] : Design.Rows
        };
        Commit(new(project, values, current.Tool));
    }

    public void Unbind(int index)
    {
        var id = Binding(Design.Arguments[index])!;
        var args = Design.Arguments.ToArray();
        args[index] = new Argument.Literal(Token(index));
        var values = new Dictionary<string, string>(current.Values);
        values.Remove(id);
        Commit(current with { Project = KeepFields(Design with { Arguments = args }, values), Values = values });
    }

    private static Project KeepFields(Project project, Dictionary<string, string> values) => project with
    {
        Fields = project.Fields.Where(f => values.ContainsKey(f.Id)).ToArray(),
        Rows = project.Rows.Select(r => r.Where(values.ContainsKey).ToArray()).Where(r => r.Length != 0).ToArray()
    };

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
                Import(text);
                return;
            }

            // Only transfer bindings positionally for clear replacements. Insertions, moves,
            // repeated values and changes to a bound option's flag require a user's mapping.
            var active = ActivePositions().ToArray();
            if (RequiresMapping(prior, next.Arguments, active))
            {
                Pending = next;
                Status = DraftStatus.NeedsMapping;
                DraftError = "Choose a destination for each field or remove its binding.";
                return;
            }
            // The command omits unchecked switches. Keep their slots in the design.
            var args = Design.Arguments.ToArray();
            var values = new Dictionary<string, string>(current.Values);
            for (int i = 0; i < active.Length; i++)
            {
                if (prior[i] == next.Arguments[i]) continue;
                if (args[active[i]] is Argument.Reference reference)
                    values[reference.Field] = next.Arguments[i];
                else
                    args[active[i]] = new Argument.Literal(next.Arguments[i]);
            }
            var project = Design with { Tool = next.PortableTool, Arguments = args };
            Commit(new(project, values, next.Tool));
        }
        catch (FormatException error)
        {
            Status = DraftStatus.Invalid;
            DraftError = error.Message;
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
                (prior[i].StartsWith('-') && i + 1 < next.Length && Binding(Design.Arguments[active[i + 1]]) != null))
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
        var values = new Dictionary<string, string>();
        foreach (var field in Design.Fields)
        {
            if (!assignments.TryGetValue(field.Id, out int index) || index < -1 || index >= args.Length)
                throw new ProjectValidationException(field.Id, "Select a destination.");
            if (index == -1) continue;
            if (args[index] is not Argument.Literal literal)
                throw new ProjectValidationException(field.Id, "This argument is already assigned.");
            args[index] = field.Kind == "checkbox"
                ? new Argument.Conditional(field.Id, [literal.Value]) : new Argument.Reference(field.Id);
            values.Add(field.Id, field.Kind == "checkbox" ? "true" : literal.Value);
        }
        var project = KeepFields(Design with { Tool = command.PortableTool, Arguments = args }, values);
        Commit(new(project, values, command.Tool));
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
        SetRows(rows.Where(r => r.Length > 0).ToArray());
    }

    public void Shift(string id, int step)
    {
        var order = Design.Rows.SelectMany(row => row).ToList();
        int index = order.IndexOf(id);
        if (index + step < 0 || index + step >= order.Count) return;
        var other = order[index + step];
        SetRows(Design.Rows.Select(r => r.Select(x => x == id ? other : x == other ? id : x).ToArray()).ToArray());
    }

    private void SetRows(string[][] rows)
    {
        if (Design.Rows.Length == rows.Length && Design.Rows.Zip(rows).All(pair => pair.First.SequenceEqual(pair.Second)))
            return;
        Commit(current with { Project = Design with { Rows = rows } });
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
        current = next;
        Preview = command;
        InputError = error;
        DiscardDraft();
    }

    public void Undo() => Restore(undo, redo);
    public void Redo() => Restore(redo, undo);

    private void Restore(Stack<Revision> source, Stack<Revision> target)
    {
        if (!source.TryPop(out var revision)) return;
        target.Push(current);
        current = revision;
        lastEdit = null;
        DiscardDraft();
        InputError = null;
        try { Preview = ArgumentBuilder.Build(current.Project, current.Values); }
        catch (ProjectValidationException ex) { Preview = null; InputError = ex.Message; }
    }
}
