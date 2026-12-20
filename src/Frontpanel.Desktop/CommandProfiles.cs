using Frontpanel.Core;

namespace Frontpanel.Desktop;

internal static partial class FieldSuggestions
{
    private sealed record Hint(int Index, string Kind, string Label, string? Option = null, string? Prefix = null);

    internal static string[] ZipLevels => ["0", "1", "3", "5", "7", "9"];

    private static string ToolName(string name) =>
        (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? name[..^4] : name).ToLowerInvariant();

    private static bool FileCandidate(string value) => LocalPath(value) && value is not ("." or "..") &&
        !Path.EndsInDirectorySeparator(value) && value.IndexOfAny(['*', '?']) == -1;

    private static bool? ProfilePair(string tool, string flag) => ToolName(tool) switch
    {
        "sort" => SortValue(flag.ToUpperInvariant()),
        "7z" => false,
        "rg" => flag is "-e" or "--regexp" or "-f" or "--file" or "-C" or "--context" or "-m" or "--max-count",
        _ => null
    };

    // Read argument positions even after some of them have been bound. Never probe a
    // pasted executable or interpret arbitrary switches as filenames.
    private static IEnumerable<Hint>? Profile(Project project) => ToolName(project.Tool) switch
    {
        "sort" => Sort(project.Arguments),
        "7z" => Archive(project.Arguments),
        "rg" => Search(project.Arguments),
        _ => null
    };

    private static bool SortValue(string flag) => flag is "/O" or "/OUTPUT" or "/M" or "/MEMORY" or
        "/L" or "/LOCALE" or "/REC" or "/RECORD_MAXIMUM" or "/T" or "/TEMPORARY";

    private static IEnumerable<Hint> Sort(Argument[] args)
    {
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] is not Argument.Literal arg) continue;
            string flag = arg.Value.ToUpperInvariant();
            if (flag is "/R" or "/REVERSE") yield return new(i, "checkbox", "Reverse order", arg.Value);
            else if (flag is "/O" or "/OUTPUT")
            {
                if (++i < args.Length) yield return new(i, "saveFile", "Save sorted text as", arg.Value);
            }
            else if (SortValue(flag)) i++;
            else if (!flag.StartsWith('/') && !flag.StartsWith('-')) yield return new(i, "openFile", "Text file");
        }
    }

    private static IEnumerable<Hint> Archive(Argument[] args)
    {
        if (args.FirstOrDefault() is not Argument.Literal command ||
            !command.Value.Equals("a", StringComparison.OrdinalIgnoreCase)) yield break;
        bool switches = true, archive = true;
        for (int i = 1; i < args.Length; i++)
        {
            if (args[i] is Argument.Conditional) continue;
            if (args[i] is Argument.Reference { Prefix: not null }) continue;
            if (switches && args[i] is Argument.Literal arg)
            {
                if (arg.Value == "--") { switches = false; continue; }
                if (arg.Value.StartsWith('-'))
                {
                    if (arg.Value.StartsWith("-mx=", StringComparison.OrdinalIgnoreCase) && ZipLevels.Contains(arg.Value[4..]))
                        yield return new(i, "choice", "Compression level", arg.Value[..3], arg.Value[..4]);
                    continue;
                }
            }
            yield return archive ? new(i, "saveFile", "Archive") : new(i, "openFile", "Source file");
            archive = false;
        }
    }

    private static IEnumerable<Hint> Search(Argument[] args)
    {
        bool switches = true, hasPattern = false;
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] is Argument.Conditional) continue;
            if (switches && args[i] is Argument.Literal arg && arg.Value.StartsWith('-'))
            {
                var flag = arg.Value;
                if (flag == "--") { switches = false; continue; }
                if (flag is "-e" or "--regexp" or "-f" or "--file")
                {
                    hasPattern = true;
                    if (++i == args.Length) yield break;
                    yield return flag is "-f" or "--file" ? new(i, "openFile", "Pattern file", flag)
                        : new(i, "text", "Search pattern", flag);
                    continue;
                }
                if (flag.StartsWith("--regexp=", StringComparison.Ordinal))
                {
                    hasPattern = true;
                    yield return new(i, "text", "Search pattern", "--regexp", "--regexp=");
                    continue;
                }
                if (flag is "-C" or "--context" or "-m" or "--max-count") { i++; continue; }
                if (flag is "--no-config" or "--color=never") continue;
                string? label = flag switch
                {
                    "-F" or "--fixed-strings" => "Literal search",
                    "-i" or "--ignore-case" => "Ignore case",
                    "-n" or "--line-number" => "Line numbers",
                    "-w" or "--word-regexp" => "Whole words",
                    "-c" or "--count" => "Count matches",
                    _ => null
                };
                if (label == null) yield break;
                yield return new(i, "checkbox", label, flag);
                continue;
            }
            yield return hasPattern ? new(i, "openFile", "Text file") : new(i, "text", "Search pattern");
            hasPattern = true;
        }
    }
}
