using System.Text.Json;
using System.Text.Json.Serialization;
using Frontpanel.Core;

namespace Frontpanel.Desktop;

// Keep the local format separate from a design. A rule has no value, default,
// executable path, project reference or command to run.
internal sealed record ToolRule(string Flag, string Kind, string Label, int? Min = null, int? Max = null,
    string[]? Options = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Subcommand = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? When = null)
{
    internal string Key => Subcommand == null ? Flag : Subcommand + " " + Flag;
    internal bool Positional => Flag.StartsWith('#');
    internal string? Driver => When?.Split('=', 2)[0];
    internal string Expected => When?.Split('=', 2) is [_, var expected] ? expected : "true";
    internal bool Advanced => Positional || Subcommand != null || When != null;

    internal Field Field => new(Flag, Kind, Label, Min, Max, Options);

    private static bool Supported(string flag)
    {
        if (string.IsNullOrEmpty(flag) || FieldSuggestions.PrivateOption(flag)) return false;
        string prefix = flag + (flag.StartsWith('/') ? ":" : "=");
        return CommandLine.OptionPrefix(prefix) == prefix;
    }

    internal void Validate()
    {
        if (Subcommand != null && Subcommand.Split(' ').Any(word => word.Length == 0 ||
            !char.IsAsciiLetterOrDigit(word[0]) || word.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('-' or '_' or '.'))))
            throw new FormatException("Enter a subcommand such as convert or remote add.");
        if (Positional)
        {
            if (!int.TryParse(Flag.AsSpan(1), out int number) || number < 1 || Flag != $"#{number}" || Kind == "checkbox")
                throw new FormatException("Use #1, #2 and so on for positional values. Switches require a flag.");
        }
        else if (!Supported(Flag))
            throw new FormatException("Enter a flag such as --size, -q or /out. Private options cannot be saved.");
        if (When != null && (Positional || Kind is "openFile" or "saveFile" || !Supported(Driver!) || When.Any(char.IsControl)))
            throw new FormatException("Only named, non-file options can depend on a switch or choice.");
        ProjectValidation.ValidateField(Field);
    }

    internal static IEnumerable<ToolRule> FromDesign(Project design)
    {
        var fields = design.Fields.ToDictionary(f => f.Id);
        var bindings = new List<(string Flag, Field Field)>();
        for (int i = 0; i < design.Arguments.Length; i++)
        {
            var arg = design.Arguments[i];
            if (arg is Argument.Literal { Value: "--" }) break;
            string? flag = arg switch
            {
                Argument.Conditional { Tokens: [var token] } => token,
                Argument.Reference { Prefix: { } prefix } => prefix[..^1],
                Argument.Reference when i > 0 && design.Arguments[i - 1] is Argument.Literal previous => previous.Value,
                _ => null
            };
            if (flag == null || !Supported(flag)) continue;
            bindings.Add((flag, fields[EditorSession.Binding(arg)!]));
        }
        foreach (var (flag, field) in bindings)
        {
            string? when = null;
            if (field.ShowWhen is { Option: not null } condition)
            {
                var sources = bindings.Where(b => b.Field.Id == condition.Field).ToArray();
                if (sources.Length != 1) continue;
                var source = sources[0];
                if (source.Field.Kind == "checkbox" && condition.Value != "true") continue;
                when = source.Field.Kind == "checkbox" ? source.Flag : source.Flag + "=" + condition.Value;
            }
            yield return new(flag, field.Kind, field.Label, field.Min, field.Max, field.Options, When: when);
        }
    }
}

internal sealed class ToolProfiles
{
    private sealed record Profile(string Key, ToolRule[] Rules);
    private sealed record Collection(int Version, Profile[] Profiles);
    private static readonly JsonSerializerOptions Options = new()
    {
        RespectRequiredConstructorParameters = true, RespectNullableAnnotations = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow, AllowDuplicateProperties = false
    };
    public string FileName { get; }
    private Dictionary<string, Dictionary<string, ToolRule>> profiles;

    public ToolProfiles(string home)
    {
        FileName = Path.GetFullPath(Path.Combine(home, "profiles.json"));
        profiles = Read();
    }

    internal static string Key(string tool) =>
        tool.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? tool[..^4] : tool;

    public static bool BuiltIn(string tool) => BuiltInKey(Key(tool));
    private static bool BuiltInKey(string key) => key.ToLowerInvariant() is "7z" or "sort" or "rg" or "ffmpeg";

    private static readonly Dictionary<string, ToolRule> Empty = new();
    public IReadOnlyDictionary<string, ToolRule> For(string tool) => profiles.GetValueOrDefault(Key(tool), Empty);

    public IEnumerable<string> Tools => profiles.Keys.Select(key => key.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
        ? key + ".exe" : key).Order(StringComparer.OrdinalIgnoreCase);

    internal static Dictionary<string, ToolRule> Validate(string tool, ToolRule[] rules)
    {
        if (string.IsNullOrWhiteSpace(tool) || BuiltInKey(tool) ||
            tool.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || tool.Any(char.IsControl) ||
            tool.EndsWith('.') || tool.EndsWith(' '))
            throw new FormatException("Use the name of a tool without a built-in profile.");
        return ValidateRules(rules);
    }

    internal static Dictionary<string, ToolRule> ValidateRules(ToolRule[] rules)
    {
        var result = new Dictionary<string, ToolRule>(StringComparer.Ordinal);
        foreach (var rule in rules)
        {
            if (rule == null) throw new FormatException("Missing profile rule.");
            rule.Validate();
            if (!result.TryAdd(rule.Key, rule)) throw new FormatException("Each subcommand can have only one rule per flag or position.");
        }
        foreach (var rule in rules.Where(r => r.When != null))
        {
            var driver = (rule.Subcommand == null ? null : result.GetValueOrDefault(rule.Subcommand + " " + rule.Driver))
                ?? result.GetValueOrDefault(rule.Driver!);
            if (driver == null || driver.When != null || !(driver.Kind == "checkbox" && rule.When == driver.Flag ||
                driver.Kind == "choice" && rule.When!.Contains('=') && driver.Options!.Contains(rule.Expected)))
                throw new FormatException($"{rule.Key} needs a matching switch or choice rule for {rule.When}.");
        }
        foreach (var rule in rules.Where(r => r.When != null && r.Subcommand == null))
        {
            if (rules.Any(r => r.Subcommand != null && r.Flag == rule.Driver))
                throw new FormatException($"Use a subcommand for {rule.Flag} because {rule.Driver} varies by subcommand.");
        }
        return result;
    }

    private Dictionary<string, Dictionary<string, ToolRule>> Read()
    {
        var result = new Dictionary<string, Dictionary<string, ToolRule>>(StringComparer.OrdinalIgnoreCase);
        try
        {
            var data = JsonSerializer.Deserialize<Collection>(File.ReadAllBytes(FileName), Options);
            if (data is not { Version: 1 }) throw new JsonException();
            foreach (var item in data.Profiles)
            {
                if (string.IsNullOrWhiteSpace(item?.Key) || !result.TryAdd(item.Key, Validate(item.Key, item.Rules)))
                    throw new JsonException();
            }
            return result;
        }
        catch (FileNotFoundException) { return result; }
        catch (DirectoryNotFoundException) { return result; }
        catch (Exception ex) when (ex is JsonException or FormatException)
        {
            throw new FormatException("Cannot read profiles.json. Studio preserved the file and will use standard suggestions.", ex);
        }
    }

    public void Save(string tool, ToolRule[] rules)
    {
        string key = Key(tool);
        var checkedRules = Validate(key, rules);
        string home = Path.GetDirectoryName(FileName)!;
        Directory.CreateDirectory(home);
        using var lease = new FileStream(FileName + ".lock", FileMode.OpenOrCreate, FileAccess.Write,
            FileShare.None, 1, FileOptions.DeleteOnClose);
        var next = Read();
        if (JsonSerializer.Serialize(For(tool)) != JsonSerializer.Serialize(next.GetValueOrDefault(key, Empty)))
            throw new FormatException("This profile changed in another window. Reopen Tool profile and review its rules.");
        if (rules.Length == 0) next.Remove(key);
        else next[key] = checkedRules;
        var data = new Collection(1, next.Select(pair => new Profile(pair.Key, pair.Value.Values.ToArray())).ToArray());
        var temp = Path.Combine(home, $"{Guid.NewGuid():N}.tmp");
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                JsonSerializer.Serialize(stream, data, Options);
            File.Move(temp, FileName, overwrite: true);
            profiles = next;
        }
        finally { File.Delete(temp); }
    }
}
