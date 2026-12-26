using ConflictResolutionEngine.Core.Model;

namespace ConflictResolutionEngine.Formats.Ableton;

/// <summary>How a field value is read from an XML element.</summary>
public enum AlsLocatorKind
{
    /// <summary>The value of <c>AttributeName</c> (defaults to <c>Value</c>) on the element at <see cref="AlsFieldLocator.Path"/>.</summary>
    ElementValue,
    /// <summary>The value of <c>AttributeName</c> on the element at <see cref="AlsFieldLocator.Path"/>.</summary>
    AttributeValue,
    /// <summary>The text content of the element at <see cref="AlsFieldLocator.Path"/>.</summary>
    TextElement,
    /// <summary>Hex text (whitespace ignored) stored as a <see cref="BlobFieldValue"/>; no interpretation.</summary>
    BlobHex,
}

/// <summary>Interpretation of the raw text read by a locator.</summary>
public enum AlsFieldValueType
{
    Text,
    Number,
    Bool,
    Blob,
}

/// <summary>
/// Where one lifted field lives relative to its owning entity element. A path without a leading
/// <c>/</c> is relative to the entity element; a path starting with <c>/</c> is relative to the
/// document root (<c>&lt;Ableton&gt;</c>). An empty path selects the entity element itself. Path
/// segments are element names, optionally followed by <c>[Id=…]</c> or a zero-based same-name index.
/// </summary>
public sealed record AlsFieldLocator(
    AlsLocatorKind Kind,
    string Path,
    string? AttributeName = null,
    AlsFieldValueType ValueType = AlsFieldValueType.Text,
    ValueUnit Unit = ValueUnit.None,
    bool Optional = false)
{
    public static AlsFieldLocator ElementValue(
        string path,
        string attributeName = "Value",
        AlsFieldValueType valueType = AlsFieldValueType.Text,
        ValueUnit unit = ValueUnit.None,
        bool optional = false)
    {
        return new AlsFieldLocator(AlsLocatorKind.ElementValue, path, attributeName, valueType, unit, optional);
    }

    public static AlsFieldLocator AttributeValue(
        string path,
        string attributeName,
        AlsFieldValueType valueType = AlsFieldValueType.Text,
        ValueUnit unit = ValueUnit.None,
        bool optional = false)
    {
        return new AlsFieldLocator(AlsLocatorKind.AttributeValue, path, attributeName, valueType, unit, optional);
    }

    public static AlsFieldLocator TextElement(
        string path,
        AlsFieldValueType valueType = AlsFieldValueType.Text,
        ValueUnit unit = ValueUnit.None,
        bool optional = false)
    {
        return new AlsFieldLocator(AlsLocatorKind.TextElement, path, null, valueType, unit, optional);
    }

    public static AlsFieldLocator BlobHex(string path, bool optional = false)
    {
        return new AlsFieldLocator(AlsLocatorKind.BlobHex, path, null, AlsFieldValueType.Blob, ValueUnit.None, optional);
    }
}
