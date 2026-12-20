using System.Globalization;
using System.Text.Json;
using Frontpanel.Core;

namespace Frontpanel.Desktop;

internal sealed record FieldSuggestion(int Index, string? Option, string? Prefix, string Value,
    Field Field, bool Recommended, string Explanation);

internal static class FieldSuggestions
{
    // Use the example's curated choices, never query an executable or inspect a pasted path.
    private static readonly Lazy<Dictionary<string, Field>> Video = new(() =>
        EditorSession.VideoExample().Fields.ToDictionary(f => f.Id));

    private static bool IsFlag(string token) =>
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

    public static bool Pairs(string tool, string flag, Argument next) =>
        IsFlag(flag) && !Switch(tool, flag) && (next is Argument.Reference { Prefix: null } ||
        next is Argument.Literal literal && literal.Value != "--" && !IsFlag(literal.Value) &&
        CommandLine.OptionPrefix(literal.Value) == null);

    public static List<FieldSuggestion> Find(Project design)
    {
        var result = new List<FieldSuggestion>();
        var args = design.Arguments;
        bool video = IsFfmpeg(design.Tool);
        var ids = design.Fields.Select(f => f.Id).ToHashSet();
        var labels = design.Fields.Select(f => f.Label).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        bool hasInput = false;
        int ordinal = 1;
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] is not Argument.Literal literal) continue;
            string token = literal.Value;
            if (token == "--") break;
            if (CommandLine.OptionPrefix(token) is { } prefix)
            {
                Add(i, prefix[..^1], token[prefix.Length..], prefix);
            }
            else if (IsFlag(token))
            {
                if (video && token == "-i") hasInput = true;
                if (i + 1 < args.Length && Pairs(design.Tool, token, args[i + 1]))
                {
                    if (args[++i] is Argument.Literal value) Add(i, token, value.Value);
                }
                else if (Switch(design.Tool, token) || token.StartsWith("--", StringComparison.Ordinal) ||
                    token.Length == 2 && char.IsAsciiLetter(token[1]))
                    Add(i, token, token, toggle: true);
            }
            else if (FileLike(token)) Add(i, null, token);
        }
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
            bool hidden = key is "password" or "passwd" or "token" or "api-key" or "secret" or "authorization" or "pin" ||
                key.EndsWith("-token", StringComparison.Ordinal) || key.EndsWith("-password", StringComparison.Ordinal);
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

            string basis = label;
            int count = counts.GetValueOrDefault(basis, 1);
            while (!labels.Add(label)) label = $"{basis} {++count}";
            counts[basis] = count;
            while (!ids.Add($"field{ordinal}")) ordinal++;
            var field = new Field($"field{ordinal++}", kind, label, min, max, options, initial);
            result.Add(new(index, option, prefix, hidden ? "••••" : value, field, recommended, explanation));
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
