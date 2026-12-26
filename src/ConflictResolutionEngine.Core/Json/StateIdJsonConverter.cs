using System.Text.Json;
using System.Text.Json.Serialization;
using ConflictResolutionEngine.Core.State;

namespace ConflictResolutionEngine.Core.Json;

/// <summary>Serializes <see cref="StateId"/> as its raw string value.</summary>
public sealed class StateIdJsonConverter : JsonConverter<StateId>
{
    public override StateId Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.String)
        {
            throw new JsonException("Expected a state id string.");
        }

        var text = reader.GetString();
        if (string.IsNullOrEmpty(text))
        {
            throw new JsonException("State id must not be empty.");
        }

        return new StateId(text);
    }

    public override void Write(Utf8JsonWriter writer, StateId value, JsonSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(writer);
        writer.WriteStringValue(value.Value);
    }
}
