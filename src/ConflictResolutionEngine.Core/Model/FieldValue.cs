using System.Text.Json.Serialization;
using ConflictResolutionEngine.Core.Json;

namespace ConflictResolutionEngine.Core.Model;

/// <summary>
/// Closed hierarchy of format-independent field values.
/// </summary>
[JsonConverter(typeof(FieldValueJsonConverter))]
public abstract record FieldValue
{
    /// <summary>The discriminator written to JSON (<c>null</c>, <c>bool</c>, <c>number</c>, <c>text</c>, <c>enum</c>, <c>reference</c>, <c>blob</c>).</summary>
    public abstract string Kind { get; }
}

public sealed record NullFieldValue : FieldValue
{
    public static NullFieldValue Instance { get; } = new();

    public override string Kind => "null";
}

public sealed record BoolFieldValue(bool Value) : FieldValue
{
    public override string Kind => "bool";
}

/// <summary>
/// Numeric value. <see cref="Raw"/> preserves the source text so patching can write donor text verbatim,
/// while <see cref="Value"/> is the invariant-parsed double.
/// </summary>
public sealed record NumberFieldValue(double Value, ValueUnit Unit, string Raw) : FieldValue
{
    public override string Kind => "number";
}

public sealed record TextFieldValue(string Value) : FieldValue
{
    public override string Kind => "text";
}

public sealed record EnumFieldValue(int Code, string? Name) : FieldValue
{
    public override string Kind => "enum";
}

public sealed record ReferenceFieldValue(EntityId Target) : FieldValue
{
    public override string Kind => "reference";
}

/// <summary>
/// Opaque native bytes (plugin state, base64/hex payloads). Formats lift blobs but never interpret them.
/// <see cref="Bytes"/> optionally carries the raw bytes (for example a merged plugin-state blob whose
/// native encoding has no textual form); it is never part of equality.
/// </summary>
public sealed record BlobFieldValue(
    ContentHash Hash,
    long Length,
    string NativeEncoding,
    string? MediaType,
    string? RawText,
    byte[]? Bytes = null) : FieldValue
{
    public override string Kind => "blob";
}
