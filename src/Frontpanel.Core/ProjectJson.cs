using System.Text.Json;
using System.Text.Json.Serialization;

namespace Frontpanel.Core;

public static class ProjectJson
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties = false,
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true,
        Converters = { new ArgumentConverter() }
    };

    public static Project Read(string json)
    {
        try
        {
            var project = JsonSerializer.Deserialize<Project>(json, Options)
                ?? throw new ProjectValidationException("$", "Expected a project.");
            ProjectValidation.Validate(project);
            return project;
        }
        catch (JsonException error)
        {
            throw new ProjectValidationException(error.Path ?? "$", error.Message, error);
        }
    }

    public static string Write(Project project)
    {
        ProjectValidation.Validate(project);
        return JsonSerializer.Serialize(project, Options);
    }

    private sealed class ArgumentConverter : JsonConverter<Argument>
    {
        public override Argument Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
        {
            if (reader.TokenType == JsonTokenType.String)
                return new Argument.Literal(reader.GetString()!);
            if (reader.TokenType != JsonTokenType.StartObject)
                throw new JsonException("Expected a literal, field reference or conditional group.");

            string? field = null, prefix = null, when = null;
            string[]? tokens = null;
            while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
            {
                string key = reader.GetString()!;
                reader.Read();
                switch (key)
                {
                    case "field" when field is null && reader.TokenType == JsonTokenType.String:
                        field = reader.GetString();
                        break;
                    case "prefix" when prefix is null && reader.TokenType == JsonTokenType.String:
                        prefix = reader.GetString();
                        break;
                    case "when" when when is null && reader.TokenType == JsonTokenType.String:
                        when = reader.GetString();
                        break;
                    case "tokens" when tokens is null && reader.TokenType == JsonTokenType.StartArray:
                        tokens = JsonSerializer.Deserialize<string[]>(ref reader, options);
                        break;
                    default:
                        throw new JsonException("Invalid or duplicate argument property.");
                }
            }

            return (field, when, tokens) switch
            {
                (not null, null, null) => new Argument.Reference(field, prefix),
                (null, not null, not null) when prefix == null => new Argument.Conditional(when, tokens),
                _ => throw new JsonException("Expected a field reference or conditional group.")
            };
        }

        public override void Write(Utf8JsonWriter writer, Argument value, JsonSerializerOptions options)
        {
            switch (value)
            {
                case Argument.Literal literal:
                    writer.WriteStringValue(literal.Value);
                    break;
                case Argument.Reference reference:
                    writer.WriteStartObject();
                    writer.WriteString("field", reference.Field);
                    if (reference.Prefix != null) writer.WriteString("prefix", reference.Prefix);
                    writer.WriteEndObject();
                    break;
                case Argument.Conditional group:
                    writer.WriteStartObject();
                    writer.WriteString("when", group.When);
                    writer.WritePropertyName("tokens");
                    JsonSerializer.Serialize(writer, group.Tokens, options);
                    writer.WriteEndObject();
                    break;
                default:
                    throw new JsonException("Unknown argument type.");
            }
        }
    }
}
