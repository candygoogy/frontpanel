using System.Text.Json;
using System.Text.Json.Serialization;
using Frontpanel.Core;

namespace Frontpanel.Desktop;

// Keep the local format separate from a design. A rule has no value, default,
// executable path, project reference or command to run.
internal sealed record ToolRule(string Flag, string Kind, string Label, int? Min = null, int? Max = null,
    string[]? Options = null)
{
    internal Field Field => new(Flag, Kind, Label, Min, Max, Options);

    private static bool Supported(string flag)
    {
        if (string.IsNullOrEmpty(flag) || FieldSuggestions.PrivateOption(flag)) return false;
        string prefix = flag + (flag.StartsWith('/') ? ":" : "=");
        return CommandLine.OptionPrefix(prefix) == prefix;
    }

    internal void Validate()
    {
        if (!Supported(Flag))
            throw new FormatException("Enter a flag such as --size, -q or /out. Private options cannot be saved.");
        ProjectValidation.ValidateField(Field);
    }

    internal static IEnumerable<ToolRule> FromDesign(Project design)
    {
        var fields = design.Fields.ToDictionary(f => f.Id);
        for (int i = 0; i < design.Arguments.Length; i++)
        {
            var arg = design.Arguments[i];
            if (arg is Argument.Literal { Value: "--" }) yield break;
            string? flag = arg switch
            {
                Argument.Conditional { Tokens: [var token] } => token,
                Argument.Reference { Prefix: { } prefix } => prefix[..^1],
                Argument.Reference when i > 0 && design.Arguments[i - 1] is Argument.Literal previous => previous.Value,
                _ => null
            };
            if (flag == null || !Supported(flag)) continue;
            var field = fields[EditorSession.Binding(arg)!];
            yield return new(flag, field.Kind, field.Label, field.Min, field.Max, field.Options);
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
        var result = new Dictionary<string, ToolRule>(StringComparer.Ordinal);
        foreach (var rule in rules)
        {
            if (rule == null) throw new FormatException("Missing profile rule.");
            rule.Validate();
            if (!result.TryAdd(rule.Flag, rule)) throw new FormatException("Each flag can have only one rule.");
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
