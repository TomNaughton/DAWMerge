using System.Text.Json;
using System.Text.Json.Serialization;
using ConflictResolutionEngine.Core.Model;

namespace ConflictResolutionEngine.Core.Json;

/// <summary>Serializes <see cref="ContentHash"/> as lower-case hexadecimal text.</summary>
public sealed class ContentHashJsonConverter : JsonConverter<ContentHash>
{
    public override ContentHash Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.String)
        {
            throw new JsonException("Expected a hexadecimal SHA-256 string.");
        }

        var text = reader.GetString();
        if (!ContentHash.TryParseHex(text, out var hash))
        {
            throw new JsonException($"'{text}' is not a valid 64-character SHA-256 hex string.");
        }

        return hash;
    }

    public override void Write(Utf8JsonWriter writer, ContentHash value, JsonSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(writer);
        writer.WriteStringValue(value.ToString());
    }
}
