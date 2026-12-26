namespace ConflictResolutionEngine.Native.Text;

/// <summary>
/// An XML attribute with its decoded <see cref="Value"/>, the verbatim raw text between the quotes
/// (<see cref="RawValue"/>) and the exact span of that raw text in the stream (<see cref="ValueStart"/>,
/// <see cref="ValueLength"/>). Attribute order is preserved by the owning element.
/// </summary>
public sealed record XmlAttributeNode(
    string Name,
    string Value,
    string? RawValue = null,
    int ValueStart = 0,
    int ValueLength = 0,
    char Quote = '"')
{
    /// <summary>The raw value text used when serialising: <see cref="RawValue"/> when present, else the escaped value.</summary>
    public string EffectiveRawValue => RawValue ?? XmlTextWriter.EscapeAttribute(Value);
}
