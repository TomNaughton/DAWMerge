using System.Text.Json;
using System.Text.Json.Serialization;
using ConflictResolutionEngine.Core.Model;

namespace ConflictResolutionEngine.Core.Json;

/// <summary>Serializes <see cref="EntityId"/> as the canonical <c>Kind:LocalId</c> string.</summary>
public sealed class EntityIdJsonConverter : JsonConverter<EntityId>
{
    public override EntityId Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.String)
        {
            throw new JsonException("Expected an entity id string.");
        }

        var text = reader.GetString();
        if (!EntityId.TryParse(text, out var id))
        {
            throw new JsonException($"'{text}' is not a valid entity id.");
        }

        return id;
    }

    public override void Write(Utf8JsonWriter writer, EntityId value, JsonSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(writer);
        writer.WriteStringValue(value.ToString());
    }
}
