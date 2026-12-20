using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Frontpanel.Desktop;

internal enum RuleChange { New, Identical, Conflict }

internal sealed record PortableProfile(string Tool, ToolRule[] Rules)
{
    private sealed record Document(string Format, int Version, string Tool, ToolRule[] Rules);
    private const string Format = "frontpanel.tool-profile";
    private const int MaxBytes = 1024 * 1024;
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        RespectRequiredConstructorParameters = true, RespectNullableAnnotations = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow, AllowDuplicateProperties = false
    };

    private void Validate()
    {
        if (Rules.Length is < 1 or > 256)
            throw new FormatException("Share between 1 and 256 rules per file.");
        ToolProfiles.Validate(ToolProfiles.Key(Tool), Rules);
        // Keep all user-controlled text inspectable in the review dialog.
        static bool UnsafeText(string value) => value.Any(c => char.IsControl(c) ||
            c is >= '\u202a' and <= '\u202e' or >= '\u2066' and <= '\u2069' or '\u2028' or '\u2029');
        if (UnsafeText(Tool) || Rules.Any(r => UnsafeText(r.Label) || r.When != null && UnsafeText(r.When) || r.Options?.Any(UnsafeText) == true))
            throw new FormatException("Remove control characters and text direction overrides before sharing.");
    }

    private static void CheckLength(long length)
    {
        if (length > MaxBytes) throw new FormatException("A profile file can be at most 1 MiB.");
    }

    internal byte[] Encode()
    {
        Validate();
        var bytes = JsonSerializer.SerializeToUtf8Bytes(new Document(Format, Rules.Any(r => r.Advanced) ? 2 : 1, Tool, Rules), Options);
        CheckLength(bytes.Length);
        return bytes;
    }

    internal static PortableProfile Decode(ReadOnlySpan<byte> bytes)
    {
        CheckLength(bytes.Length);
        if (bytes.StartsWith(Encoding.UTF8.Preamble)) bytes = bytes[Encoding.UTF8.Preamble.Length..];
        try
        {
            var data = JsonSerializer.Deserialize<Document>(bytes, Options);
            if (data is not { Format: Format, Version: 1 or 2 } || data.Version == 1 && data.Rules.Any(r => r?.Advanced == true))
                throw new FormatException("Choose a Frontpanel tool profile in version 1 or 2 format.");
            var profile = new PortableProfile(data.Tool, data.Rules);
            profile.Validate();
            return profile;
        }
        catch (JsonException ex)
        {
            throw new FormatException("Invalid tool profile. Choose a file exported from Tool profile or Library.", ex);
        }
    }

    public static async Task<PortableProfile> ReadAsync(string path)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, true);
        long length = stream.Length;
        CheckLength(length);
        var bytes = new byte[length];
        await stream.ReadExactlyAsync(bytes);
        return Decode(bytes);
    }

    public Task WriteAsync(string path) => ProjectStore.WriteAsync(path, Encode(), overwrite: false);

    public IEnumerable<(ToolRule Rule, RuleChange Change)> Compare(IReadOnlyDictionary<string, ToolRule> local)
    {
        foreach (var rule in Rules)
        {
            if (!local.TryGetValue(rule.Key, out var saved)) yield return (rule, RuleChange.New);
            else
            {
                bool same = (rule with { Options = null }) == (saved with { Options = null }) &&
                    (rule.Options ?? []).SequenceEqual(saved.Options ?? []);
                yield return (rule, same ? RuleChange.Identical : RuleChange.Conflict);
            }
        }
    }

    public ToolRule[] Merge(IReadOnlyDictionary<string, ToolRule> local, HashSet<string> selected)
    {
        var result = new Dictionary<string, ToolRule>(local, StringComparer.Ordinal);
        foreach (var rule in Rules)
            if (selected.Contains(rule.Key)) result[rule.Key] = rule;
        return result.Values.ToArray();
    }
}
