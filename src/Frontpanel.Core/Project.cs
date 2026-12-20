using System.Text.Json;
using System.Text.Json.Serialization;

namespace Frontpanel.Core;

public sealed record Project(int Version, string Name, string Icon, string Theme, string Tool,
    Argument[] Arguments, Field[] Fields, string[][] Rows)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Accent { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Preset[]? Presets { get; init; }
}

public sealed record Preset(string Name, Dictionary<string, string> Values);

public abstract record Argument
{
    public sealed record Literal(string Value) : Argument;
    // Prefix keeps an attached option and its editable value in one argv entry.
    public sealed record Reference(string Field, string? Prefix = null) : Argument;
    public sealed record Conditional(string When, string[] Tokens) : Argument;
}

public sealed record Field(string Id, string Kind, string Label, int? Min = null, int? Max = null,
    string[]? Options = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] JsonElement Default = default)
{
    public string? Section { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Wide { get; init; }
    public VisibilityRule? ShowWhen { get; init; }
}

public sealed record VisibilityRule(string Field, string Value, string? Option = null);

public sealed class ProjectValidationException(string location, string message, Exception? inner = null)
    : FormatException($"{location}: {message}", inner)
{
    public string Location { get; } = location;
}
