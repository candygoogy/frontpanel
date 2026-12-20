using System.Globalization;
using System.Text.Json;
using Frontpanel.Core;

namespace Frontpanel.Desktop;

internal sealed record FieldSuggestion(int Index, string? Option, string? Prefix, string Value,
    Field Field, bool Recommended, string Explanation);

internal static partial class FieldSuggestions
{
    // Use the example's curated choices, never query an executable or inspect a pasted path.
    private static readonly Lazy<Dictionary<string, Field>> Video = new(() =>
        EditorSession.VideoExample().Fields.ToDictionary(f => f.Id));

    internal static bool IsFlag(string token) =>
        token.Length > 1 && token[0] == '-' && !char.IsDigit(token[1]) &&
        token[1] != '.' && token != "--" && !token.Contains('=') && !token.Any(char.IsWhiteSpace);

    private static bool IsFfmpeg(string tool) =>
        tool.Equals("ffmpeg", StringComparison.OrdinalIgnoreCase) || tool.Equals("ffmpeg.exe", StringComparison.OrdinalIgnoreCase);

    private static bool Switch(string tool, string flag) => flag is "--verbose" or "--quiet" or "--dry-run" or
        "--recursive" or "--force" or "--debug" or "--help" or "--version" ||
        IsFfmpeg(tool) && flag is "-y" or "-n" or "-vn" or "-an" or "-sn" or "-dn" or "-hide_banner" or "-shortest" or "-nostdin";

    // A numeric stream selector refines the option. Keep the original spelling in the command.
    private static string? VideoOption(string? option)
    {
        if (option == null) return null;
        int split = option.LastIndexOf(':');
        if (split > 0 && int.TryParse(option.AsSpan(split + 1), NumberStyles.None, CultureInfo.InvariantCulture, out _))
            option = option[..split];
        return option switch
        {
            "-preset:v" => "-preset",
            "-crf:v" => "-crf",
            "-filter:v" => "-vf",
            "-filter:a" => "-af",
            _ => option
        };
    }

    internal static bool PrivateOption(string option)
    {
        string key = option.TrimStart('-', '/').ToLowerInvariant().Replace('_', '-');
        return key is "password" or "passwd" or "token" or "api-key" or "secret" or "authorization" or "pin" ||
            key.EndsWith("-token", StringComparison.Ordinal) || key.EndsWith("-password", StringComparison.Ordinal);
    }

    public static bool Pairs(string tool, string flag, Argument next, IReadOnlyDictionary<string, ToolRule>? rules = null)
    {
        if (ProfilePair(tool, flag) is { } known) return known;
        var rule = rules?.GetValueOrDefault(flag);
        bool takesValue = rule != null ? rule.Kind != "checkbox" : IsFlag(flag) && !Switch(tool, flag);
        if (!takesValue) return false;
        return next is Argument.Reference { Prefix: null } ||
            next is Argument.Literal literal && literal.Value != "--" && !IsFlag(literal.Value) &&
            rules?.GetValueOrDefault(literal.Value) is not { Positional: false } && CommandLine.OptionPrefix(literal.Value) == null;
    }

    public static List<FieldSuggestion> Find(Project design, ToolProfiles? profiles = null, Func<string, string>? current = null)
    {
        var result = new List<FieldSuggestion>();
        var args = design.Arguments;
        var match = new ProfileMatch(design, profiles?.For(design.Tool));
        var rules = match.Rules;
        bool video = IsFfmpeg(design.Tool);
        var ids = design.Fields.Select(f => f.Id).ToHashSet();
        var labels = design.Fields.Select(f => f.Label).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        bool hasInput = false;
        int ordinal = 1;
        if (Profile(design) is { } known)
        {
            foreach (var item in known)
            {
                if (args[item.Index] is not Argument.Literal literal) continue;
                string value = literal.Value[(item.Prefix?.Length ?? 0)..];
                if (item.Kind is "openFile" or "saveFile" && !FileCandidate(value)) continue;
                var initial = item.Kind switch
                {
                    "choice" => JsonSerializer.SerializeToElement(value),
                    "checkbox" => JsonSerializer.SerializeToElement(true),
                    _ => default
                };
                string explanation = item.Kind switch
                {
                    "choice" => string.Join(" · ", ZipLevels),
                    "checkbox" => "Off omits this argument",
                    "text" => "Search pattern · no default",
                    _ => "Path stays in preview"
                };
                Append(item.Index, item.Option, item.Prefix, value,
                    new("", item.Kind, item.Label, Options: item.Kind == "choice" ? ZipLevels : null, Default: initial),
                    true, explanation);
            }
            return result;
        }

        bool afterSeparator = false;
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] is not Argument.Literal literal || match.Verbs.Contains(i)) continue;
            string token = literal.Value;
            if (match.Positions.TryGetValue(i, out var positional))
            {
                Add(i, positional.Flag, token);
                continue;
            }
            if (afterSeparator) continue;
            if (token == "--") { afterSeparator = true; continue; }
            if (CommandLine.OptionPrefix(token) is { } prefix)
            {
                Add(i, prefix[..^1], token[prefix.Length..], prefix);
            }
            else if (IsFlag(token) || rules.GetValueOrDefault(token) is { Positional: false })
            {
                if (video && token == "-i") hasInput = true;
                if (i + 1 < args.Length && Pairs(design.Tool, token, args[i + 1], rules))
                {
                    if (args[++i] is Argument.Literal value) Add(i, token, value.Value);
                }
                else if (rules.GetValueOrDefault(token) is { } rule)
                {
                    if (rule.Kind == "checkbox") Add(i, token, token, toggle: true);
                }
                else if (Switch(design.Tool, token) || token.StartsWith("--", StringComparison.Ordinal) ||
                    token.Length == 2 && char.IsAsciiLetter(token[1]))
                    Add(i, token, token, toggle: true);
            }
            else if (FileLike(token)) Add(i, null, token);
        }
        match.LinkConditions(result, current);
        return result;

        void Add(int index, string? option, string value, string? prefix = null, bool toggle = false)
        {
            if (option != null && option.Any(char.IsControl)) return;
            if (prefix == null && (value == "-" || value.StartsWith('@'))) return;
            var name = option?.TrimStart('-', '/') ?? "";
            var words = string.Join(' ', name.Split(['-', '_', ':'], StringSplitOptions.RemoveEmptyEntries));
            string label = words.Length == 0 ? $"Argument {index + 1}" : char.ToUpperInvariant(words[0]) + words[1..];
            var key = name.ToLowerInvariant();
            var videoOption = video ? VideoOption(option) : null;
            bool hidden = option != null && PrivateOption(option);
            if (!hidden && option != null && rules.GetValueOrDefault(option) is { } custom)
            {
                if (toggle != (custom.Kind == "checkbox") ||
                    (custom.Kind is "openFile" or "saveFile" && !FileCandidate(value))) return;
                var field = custom.Field;
                // Keep an incompatible value literal. Never clamp, reformat or substitute it.
                try { if (!toggle && ProjectValidation.Normalize(field, value) != value) return; }
                catch (ProjectValidationException) { return; }
                var saved = custom.Kind switch
                {
                    "integer" => JsonSerializer.SerializeToElement(int.Parse(value, CultureInfo.InvariantCulture)),
                    "choice" => JsonSerializer.SerializeToElement(value),
                    "checkbox" => JsonSerializer.SerializeToElement(true),
                    _ => default
                };
                Append(index, option, prefix, value, field with { Default = saved }, true, custom.Advanced ? custom.Key : "Tool profile");
                return;
            }
            bool recommended = true;
            string kind = "text", explanation = "Option value";
            int? min = null, max = null;
            string[]? options = null;
            JsonElement initial = default;
            if (toggle)
            {
                kind = "checkbox";
                recommended = Switch(design.Tool, option!) && option is not ("--help" or "--version" or "--force" or "-y");
                explanation = "Off omits this argument";
                initial = JsonSerializer.SerializeToElement(true);
            }
            else if (hidden)
            {
                explanation = "Private value · no default";
            }
            else if (videoOption is "-c:v" or "-codec:v" or "-vcodec" or "-preset" &&
                Video.Value[videoOption == "-preset" ? "speed" : "codec"] is { } known && known.Options!.Contains(value))
            {
                label = known.Label;
                kind = "choice";
                options = known.Options!.ToArray();
                explanation = string.Join(" · ", options);
                initial = JsonSerializer.SerializeToElement(value);
            }
            else if (FileKind(key, value, video, option == null, hasInput) is { } fileKind)
            {
                kind = fileKind;
                label = kind == "saveFile" ? "Save as" : video && option == "-i" ? "Video" : "Input file";
                recommended = option != null || kind == "saveFile";
                explanation = recommended ? "Path stays in preview" : "Possible file path";
            }
            else if (int.TryParse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int number) &&
                number.ToString(CultureInfo.InvariantCulture) == value && number is >= -1000000 and <= 1000000)
            {
                kind = "integer";
                min = number < 0 ? Math.Min(-100, number) : 0;
                max = Math.Max(100, number);
                if (videoOption == "-crf" && Video.Value["quality"] is { } quality &&
                    number >= quality.Min && number <= quality.Max)
                {
                    label = quality.Label;
                    min = quality.Min;
                    max = quality.Max;
                }
                explanation = $"Range {min} to {max}";
                initial = JsonSerializer.SerializeToElement(number);
            }
            if (video && kind == "text")
                label = videoOption switch
                {
                    "-map" => "Stream map", "-vf" => "Video filter", "-af" => "Audio filter",
                    "-filter_complex" => "Filter graph", _ => label
                };

            Append(index, option, prefix, hidden ? "••••" : value, new("", kind, label, min, max, options, initial),
                recommended, explanation);
        }

        void Append(int index, string? option, string? prefix, string value, Field field, bool recommended, string explanation)
        {
            string label = field.Label;
            string basis = label;
            int count = counts.GetValueOrDefault(basis, 1);
            while (!labels.Add(label)) label = $"{basis} {++count}";
            counts[basis] = count;
            while (!ids.Add($"field{ordinal}")) ordinal++;
            field = field with { Id = $"field{ordinal++}", Label = label };
            result.Add(new(index, option, prefix, value, field, recommended, explanation));
        }
    }

    private static string? FileKind(string key, string value, bool video, bool positional, bool hasInput)
    {
        if (!LocalPath(value)) return null;
        if (positional) return video && hasInput ? "saveFile" : "openFile";
        return key switch
        {
            "i" when video || FileLike(value) => "openFile",
            "o" when FileLike(value) => "saveFile",
            "in" or "input" or "input-file" or "infile" or "source" or "file" => "openFile",
            "out" or "output" or "output-file" or "outfile" or "destination" => "saveFile",
            _ => null
        };
    }

    private static bool LocalPath(string value) => !string.IsNullOrWhiteSpace(value) && value != "-" &&
        !value.StartsWith('@') && !value.Contains("://") &&
        (!value.Contains(':') || value.Length > 2 && value[1] == ':' && value[2] is '\\' or '/');

    private static bool FileLike(string value) => LocalPath(value) && !value.Contains('=') &&
        (value.IndexOfAny(['/', '\\']) >= 0 || Path.GetExtension(value) is { Length: > 1 and <= 12 } ext &&
            char.IsAsciiLetter(ext[1]));
}
