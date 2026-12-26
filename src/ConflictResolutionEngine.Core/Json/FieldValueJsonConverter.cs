using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using ConflictResolutionEngine.Core.Model;

namespace ConflictResolutionEngine.Core.Json;

/// <summary>
/// Serializes the closed <see cref="FieldValue"/> hierarchy with a <c>kind</c> discriminator:
/// <c>{ "kind": "number", "value": 0.5, "unit": "linearGain", "raw": "0.5" }</c>.
/// </summary>
public sealed class FieldValueJsonConverter : JsonConverter<FieldValue>
{
    public override FieldValue? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.Null)
        {
            return null;
        }

        using var document = JsonDocument.ParseValue(ref reader);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
        {
            throw new JsonException("A field value must be a JSON object.");
        }

        if (!root.TryGetProperty("kind", out var kindElement) || kindElement.ValueKind != JsonValueKind.String)
        {
            throw new JsonException("A field value is missing its 'kind' discriminator.");
        }

        return kindElement.GetString() switch
        {
            "null" => NullFieldValue.Instance,
            "bool" => new BoolFieldValue(ReadRequiredBool(root, "value")),
            "number" => ReadNumber(root),
            "text" => new TextFieldValue(ReadRequiredString(root, "value")),
            "enum" => new EnumFieldValue(ReadRequiredInt(root, "code"), ReadOptionalString(root, "name")),
            "reference" => ReadReference(root),
            "blob" => ReadBlob(root),
            var other => throw new JsonException($"Unknown field value kind '{other}'."),
        };
    }

    public override void Write(Utf8JsonWriter writer, FieldValue value, JsonSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(value);
        writer.WriteStartObject();
        writer.WriteString("kind", value.Kind);
        switch (value)
        {
            case NullFieldValue:
                break;
            case BoolFieldValue boolean:
                writer.WriteBoolean("value", boolean.Value);
                break;
            case NumberFieldValue number:
                writer.WriteNumber("value", number.Value);
                writer.WriteString("unit", UnitToName(number.Unit));
                writer.WriteString("raw", number.Raw);
                break;
            case TextFieldValue text:
                writer.WriteString("value", text.Value);
                break;
            case EnumFieldValue enumeration:
                writer.WriteNumber("code", enumeration.Code);
                if (enumeration.Name is not null)
                {
                    writer.WriteString("name", enumeration.Name);
                }

                break;
            case ReferenceFieldValue reference:
                writer.WriteString("target", reference.Target.ToString());
                break;
            case BlobFieldValue blob:
                writer.WriteString("hash", blob.Hash.ToString());
                writer.WriteNumber("length", blob.Length);
                writer.WriteString("nativeEncoding", blob.NativeEncoding);
                if (blob.MediaType is not null)
                {
                    writer.WriteString("mediaType", blob.MediaType);
                }

                if (blob.RawText is not null)
                {
                    writer.WriteString("rawText", blob.RawText);
                }

                break;
            default:
                throw new JsonException($"Unsupported field value type '{value.GetType().Name}'.");
        }

        writer.WriteEndObject();
    }
    private static NumberFieldValue ReadNumber(JsonElement root)
    {
        if (!root.TryGetProperty("value", out var valueElement)
            || valueElement.ValueKind != JsonValueKind.Number
            || !valueElement.TryGetDouble(out var value))
        {
            throw new JsonException("A number field value requires a numeric 'value'.");
        }

        var unit = ValueUnit.None;
        if (root.TryGetProperty("unit", out var unitElement) && unitElement.ValueKind != JsonValueKind.Null)
        {
            if (unitElement.ValueKind != JsonValueKind.String)
            {
                throw new JsonException("A number field value 'unit' must be a string.");
            }

            var unitName = unitElement.GetString();
            if (!Enum.TryParse<ValueUnit>(unitName, ignoreCase: true, out unit) || !Enum.IsDefined(unit))
            {
                throw new JsonException($"Unknown value unit '{unitName}'.");
            }
        }

        var raw = ReadOptionalString(root, "raw") ?? value.ToString("R", CultureInfo.InvariantCulture);
        return new NumberFieldValue(value, unit, raw);
    }

    private static ReferenceFieldValue ReadReference(JsonElement root)
    {
        var target = ReadRequiredString(root, "target");
        if (!EntityId.TryParse(target, out var id))
        {
            throw new JsonException($"'{target}' is not a valid reference target entity id.");
        }

        return new ReferenceFieldValue(id);
    }

    private static BlobFieldValue ReadBlob(JsonElement root)
    {
        var hashText = ReadRequiredString(root, "hash");
        if (!ContentHash.TryParseHex(hashText, out var hash))
        {
            throw new JsonException($"'{hashText}' is not a valid blob hash.");
        }

        return new BlobFieldValue(
            hash,
            ReadRequiredLong(root, "length"),
            ReadRequiredString(root, "nativeEncoding"),
            ReadOptionalString(root, "mediaType"),
            ReadOptionalString(root, "rawText"));
    }

    private static bool ReadRequiredBool(JsonElement root, string name)
    {
        if (!root.TryGetProperty(name, out var element))
        {
            throw new JsonException($"Field value property '{name}' is required.");
        }

        return element.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            _ => throw new JsonException($"Field value property '{name}' must be a boolean."),
        };
    }

    private static int ReadRequiredInt(JsonElement root, string name)
    {
        if (!root.TryGetProperty(name, out var element)
            || element.ValueKind != JsonValueKind.Number
            || !element.TryGetInt32(out var value))
        {
            throw new JsonException($"Field value property '{name}' must be a 32-bit integer.");
        }

        return value;
    }

    private static long ReadRequiredLong(JsonElement root, string name)
    {
        if (!root.TryGetProperty(name, out var element)
            || element.ValueKind != JsonValueKind.Number
            || !element.TryGetInt64(out var value))
        {
            throw new JsonException($"Field value property '{name}' must be a 64-bit integer.");
        }

        return value;
    }

    private static string ReadRequiredString(JsonElement root, string name)
    {
        if (!root.TryGetProperty(name, out var element) || element.ValueKind != JsonValueKind.String)
        {
            throw new JsonException($"Field value property '{name}' must be a string.");
        }

        return element.GetString() ?? string.Empty;
    }

    private static string? ReadOptionalString(JsonElement root, string name)
    {
        if (!root.TryGetProperty(name, out var element) || element.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        if (element.ValueKind != JsonValueKind.String)
        {
            throw new JsonException($"Field value property '{name}' must be a string.");
        }

        return element.GetString();
    }

    private static string UnitToName(ValueUnit unit)
    {
        return unit switch
        {
            ValueUnit.None => "none",
            ValueUnit.LinearGain => "linearGain",
            ValueUnit.Decibels => "decibels",
            ValueUnit.Beats => "beats",
            ValueUnit.Seconds => "seconds",
            ValueUnit.Hertz => "hertz",
            ValueUnit.Percent => "percent",
            ValueUnit.Semitones => "semitones",
            ValueUnit.MidiPitch => "midiPitch",
            ValueUnit.Tempo => "tempo",
            ValueUnit.Ratio => "ratio",
            _ => "none",
        };
    }
}
