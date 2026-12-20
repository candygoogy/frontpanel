using System.Text;

namespace Frontpanel.Core;

public sealed record Command(string Tool, string[] Arguments)
{
    public string PortableTool => Tool[(Tool.LastIndexOfAny(['\\', '/']) + 1)..];
    public Range ToolRange { get; internal init; }
    public IReadOnlyList<Range> ArgumentRanges { get; internal init; } = [];
}

public sealed class CommandSyntaxException(string message, int offset)
    : FormatException($"{message} (offset {offset})")
{
    public int Offset { get; } = offset;
}

public static class CommandLine
{
    private const string Operators = "|&<>;^()`";

    public static string? OptionPrefix(string token)
    {
        int start = token.StartsWith("--", StringComparison.Ordinal) ? 2 : 1;
        if (token.Length <= start || token[0] is not ('-' or '/') || !char.IsAsciiLetter(token[start])) return null;
        int split = token.IndexOf(token[0] == '/' ? ':' : '=');
        if (split <= start) return null;
        for (int i = start + 1; i < split; i++)
            if (!char.IsAsciiLetterOrDigit(token[i]) && token[i] is not ('-' or '_' or '.' or ':')) return null;
        return token[..(split + 1)];
    }

    public static Command Parse(string text)
    {
        int position = 0;
        var arguments = new List<string>();
        var ranges = new List<Range>();
        var token = new StringBuilder();
        SkipSpaces();
        int toolStart = position;
        string tool = ReadToken(isTool: true);
        int toolEnd = position;
        if (string.IsNullOrWhiteSpace(tool) || tool.EndsWith('\\') || tool.EndsWith('/'))
            throw new CommandSyntaxException("Expected an executable name", toolStart);

        SkipSpaces();
        while (position < text.Length)
        {
            int start = position;
            arguments.Add(ReadToken(isTool: false));
            ranges.Add(start..position);
            SkipSpaces();
        }
        return new Command(tool, arguments.ToArray())
        {
            ToolRange = toolStart..toolEnd,
            ArgumentRanges = ranges.AsReadOnly()
        };

        void SkipSpaces()
        {
            while (position < text.Length && text[position] is ' ' or '\t')
                position++;
        }

        string ReadToken(bool isTool)
        {
            token.Clear();
            int opening = -1;
            while (position < text.Length)
            {
                char c = text[position];
                if (c is '\r' or '\n' or '\0')
                    throw new CommandSyntaxException("Commands cannot contain newlines or NUL", position);
                if (opening < 0 && c is ' ' or '\t')
                    break;
                if (opening < 0 && Operators.Contains(c))
                    throw new CommandSyntaxException("Quote literal shell operators", position);

                // Windows treats argv[0] as a path. Backslashes there never escape quotes.
                if (!isTool && c == '\\')
                {
                    int start = position;
                    while (position < text.Length && text[position] == '\\')
                        position++;
                    int count = position - start;
                    if (position == text.Length || text[position] != '"')
                    {
                        token.Append('\\', count);
                        continue;
                    }
                    token.Append('\\', count / 2);
                    if (count % 2 == 1)
                    {
                        token.Append('"');
                        position++;
                        continue;
                    }
                    c = '"';
                }

                if (c != '"')
                    token.Append(c);
                else if (opening < 0)
                    opening = position;
                else if (!isTool && position + 1 < text.Length && text[position + 1] == '"')
                {
                    token.Append('"');
                    position++;
                }
                else
                    opening = -1;
                position++;
            }
            if (opening >= 0)
                throw new CommandSyntaxException("Unclosed double quote", opening);
            return token.ToString();
        }
    }

    public static string Format(Command command)
    {
        if (string.IsNullOrWhiteSpace(command.Tool) || command.Tool.Contains('"') ||
            command.Tool.EndsWith('\\') || command.Tool.EndsWith('/'))
            throw new ArgumentException("Expected an executable name.", nameof(command));

        var result = new StringBuilder();
        AppendToken(command.Tool);
        foreach (var argument in command.Arguments)
        {
            result.Append(' ');
            AppendToken(argument);
        }
        return result.ToString();

        void AppendToken(string value)
        {
            if (value.IndexOfAny(['\r', '\n', '\0']) >= 0)
                throw new ArgumentException("Commands cannot contain newlines or NUL.", nameof(command));
            if (value.Length > 0 && !value.Any(c => c is ' ' or '\t' or '"' || Operators.Contains(c)))
            {
                result.Append(value);
                return;
            }

            result.Append('"');
            int slashes = 0;
            foreach (char c in value)
            {
                if (c == '\\')
                {
                    slashes++;
                    continue;
                }
                result.Append('\\', c == '"' ? 2 * slashes + 1 : slashes);
                result.Append(c);
                slashes = 0;
            }
            result.Append('\\', 2 * slashes).Append('"');
        }
    }
}
