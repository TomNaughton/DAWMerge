using System.Globalization;
using System.Text;
using ConflictResolutionEngine.Core.Model;
using ConflictResolutionEngine.Native.Codecs;
using ConflictResolutionEngine.Native.Text;

namespace ConflictResolutionEngine.Formats.Ableton;

/// <summary>Resolves <see cref="AlsFieldLocator"/> rows against the lossless XML tree.</summary>
public static class AlsFieldLocatorResolver
{
    public static bool TryResolve(
        XmlElementNode entityElement,
        XmlElementNode documentRoot,
        AlsFieldLocator locator,
        out FieldValue? value,
        out string? error)
    {
        ArgumentNullException.ThrowIfNull(entityElement);
        ArgumentNullException.ThrowIfNull(documentRoot);
        ArgumentNullException.ThrowIfNull(locator);
        value = null;
        error = null;
        var target = ResolveElement(entityElement, documentRoot, locator.Path);
        if (target is null)
        {
            error = $"element path '{locator.Path}' was not found";
            return false;
        }

        switch (locator.Kind)
        {
            case AlsLocatorKind.BlobHex:
                return TryReadBlob(target, out value, out error);
            case AlsLocatorKind.TextElement:
                return TryReadText(target, locator, out value, out error);
            case AlsLocatorKind.ElementValue:
            case AlsLocatorKind.AttributeValue:
                var attributeName = locator.AttributeName
                    ?? (locator.Kind == AlsLocatorKind.ElementValue ? "Value" : null);
                if (attributeName is null)
                {
                    error = "attribute name is required";
                    return false;
                }

                var rawAttribute = target.GetAttribute(attributeName);
                if (rawAttribute is null)
                {
                    error = $"attribute '{attributeName}' is missing on element '{target.Name}'";
                    return false;
                }

                return TryConvertScalar(rawAttribute, locator, out value, out error);
            default:
                error = $"unsupported locator kind '{locator.Kind}'";
                return false;
        }
    }

    /// <summary>
    /// Resolves a relative element path (<c>""</c> = <paramref name="entityElement"/>, a leading
    /// <c>/</c> = <paramref name="documentRoot"/>).
    /// </summary>
    public static XmlElementNode? ResolveElement(XmlElementNode entityElement, XmlElementNode documentRoot, string path)
    {
        ArgumentNullException.ThrowIfNull(entityElement);
        ArgumentNullException.ThrowIfNull(documentRoot);
        ArgumentNullException.ThrowIfNull(path);
        var rooted = path.StartsWith('/');
        var current = rooted ? documentRoot : entityElement;
        var remaining = rooted ? path[1..] : path;
        if (remaining.Length == 0)
        {
            return current;
        }

        foreach (var segment in remaining.Split('/'))
        {
            if (segment.Length == 0)
            {
                continue;
            }

            current = SelectChild(current, segment);
            if (current is null)
            {
                return null;
            }
        }

        return current;
    }

    /// <summary>Concatenates the decoded text and CDATA content of an element.</summary>
    public static string GetTextContent(XmlElementNode element)
    {
        ArgumentNullException.ThrowIfNull(element);
        var builder = new StringBuilder();
        foreach (var child in element.Children)
        {
            switch (child)
            {
                case XmlTextNode text:
                    builder.Append(text.Text);
                    break;
                case XmlCDataNode cdata:
                    builder.Append(cdata.Content);
                    break;
                default:
                    break;
            }
        }

        return builder.ToString();
    }

    private static XmlElementNode? SelectChild(XmlElementNode parent, string segment)
    {
        var bracket = segment.IndexOf('[');
        var name = segment;
        string? selector = null;
        if (bracket >= 0)
        {
            if (!segment.EndsWith(']'))
            {
                return null;
            }

            name = segment[..bracket];
            selector = segment[(bracket + 1)..^1];
        }

        if (selector is null)
        {
            foreach (var child in parent.ChildElements)
            {
                if (string.Equals(child.Name, name, StringComparison.Ordinal))
                {
                    return child;
                }
            }

            return null;
        }

        if (selector.StartsWith("Id=", StringComparison.Ordinal))
        {
            var id = selector[3..];
            foreach (var child in parent.ChildElements)
            {
                if (string.Equals(child.Name, name, StringComparison.Ordinal)
                    && string.Equals(child.GetAttribute("Id"), id, StringComparison.Ordinal))
                {
                    return child;
                }
            }

            return null;
        }

        if (int.TryParse(selector, NumberStyles.None, CultureInfo.InvariantCulture, out var position))
        {
            var index = 0;
            foreach (var child in parent.ChildElements)
            {
                if (!string.Equals(child.Name, name, StringComparison.Ordinal))
                {
                    continue;
                }

                if (index == position)
                {
                    return child;
                }

                index++;
            }
        }

        return null;
    }

    private static bool TryReadText(
        XmlElementNode target,
        AlsFieldLocator locator,
        out FieldValue? value,
        out string? error)
    {
        var raw = GetTextContent(target).Trim();
        if (raw.Length == 0)
        {
            value = null;
            error = $"element '{target.Name}' has no text";
            return false;
        }

        return TryConvertScalar(raw, locator, out value, out error);
    }

    private static bool TryReadBlob(XmlElementNode target, out FieldValue? value, out string? error)
    {
        var raw = GetTextContent(target);
        if (string.IsNullOrWhiteSpace(raw))
        {
            value = null;
            error = $"element '{target.Name}' has no hex text";
            return false;
        }

        byte[] bytes;
        try
        {
            bytes = HexLinesCodec.Decode(raw);
        }
        catch (FormatException exception)
        {
            value = null;
            error = exception.Message;
            return false;
        }

        value = new BlobFieldValue(ContentHash.Of(bytes), bytes.LongLength, "hex", "plugin-state", raw);
        error = null;
        return true;
    }

    private static bool TryConvertScalar(string raw, AlsFieldLocator locator, out FieldValue? value, out string? error)
    {
        error = null;
        switch (locator.ValueType)
        {
            case AlsFieldValueType.Text:
                value = new TextFieldValue(raw);
                return true;
            case AlsFieldValueType.Bool:
                if (bool.TryParse(raw, out var boolean))
                {
                    value = new BoolFieldValue(boolean);
                    return true;
                }

                if (string.Equals(raw, "1", StringComparison.Ordinal))
                {
                    value = new BoolFieldValue(true);
                    return true;
                }

                if (string.Equals(raw, "0", StringComparison.Ordinal))
                {
                    value = new BoolFieldValue(false);
                    return true;
                }

                value = null;
                error = $"'{raw}' is not a boolean";
                return false;
            case AlsFieldValueType.Number:
                if (double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var number))
                {
                    value = new NumberFieldValue(number, locator.Unit, raw);
                    return true;
                }

                value = null;
                error = $"'{raw}' is not a number";
                return false;
            case AlsFieldValueType.Blob:
                value = null;
                error = "blob values require a BlobHex locator";
                return false;
            default:
                value = null;
                error = $"unsupported value type '{locator.ValueType}'";
                return false;
        }
    }
}
