using System.Globalization;
using System.Text;
using ConflictResolutionEngine.Core.Abstractions;
using ConflictResolutionEngine.Core.Model;
using ConflictResolutionEngine.Native.Text;

namespace ConflictResolutionEngine.PluginState.Text;

/// <summary>
/// Parameter codec for self-describing XML state (<c>xml.elements</c>). Every element attribute and
/// every non-whitespace text of a leaf element becomes a parameter addressed by element index path
/// plus <c>@attribute</c> or <c>#text</c> (for example <c>0/1@value</c>, <c>0#text</c>). Documents
/// with comments, processing instructions, CDATA or mixed content decode with
/// <c>IsComplete = false</c>. <see cref="TryApply"/> edits spans only, leaving all other bytes exact,
/// and verifies the round trip by re-decoding.
/// </summary>
public sealed class XmlStateCodec : IParameterMapCodec
{
    public const string MethodName = "xml.elements";
    public const string RoundtripUnsafe = "codec.roundtrip-unsafe";
    private const string StreamId = "plugin-state";

    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    public string Method => MethodName;

    public bool TryDecode(byte[] payload, out ParameterSnapshot? snapshot, out string? reason)
    {
        ArgumentNullException.ThrowIfNull(payload);
        return TryDecodePayload(payload, out _, out _, out snapshot, out reason);
    }

    private static bool TryDecodePayload(
        byte[] payload,
        out LosslessXmlDocument? document,
        out List<XmlLeaf>? leaves,
        out ParameterSnapshot? snapshot,
        out string? reason)
    {
        document = null;
        leaves = null;
        snapshot = null;
        reason = null;
        string text;
        try
        {
            text = StrictUtf8.GetString(payload);
        }
        catch (DecoderFallbackException)
        {
            reason = "xml.invalid-utf8";
            return false;
        }

        LosslessXmlDocument parsed;
        try
        {
            parsed = LosslessXmlParser.Parse(text, StreamId);
        }
        catch (FormatException exception)
        {
            reason = "xml.invalid: " + exception.Message;
            return false;
        }

        var collected = new List<XmlLeaf>();
        var complete = true;
        Visit(parsed.Root, string.Empty, collected, ref complete);
        var parameters = new PluginParameterValue[collected.Count];
        for (var index = 0; index < collected.Count; index++)
        {
            parameters[index] = collected[index].Value;
        }

        document = parsed;
        leaves = collected;
        snapshot = new ParameterSnapshot(MethodName, parameters, complete, ContentHash.Of(payload));
        return true;
    }

    public bool TryApply(byte[] payload, IReadOnlyList<ParameterEdit> edits, out byte[]? result, out string? reason)
    {
        ArgumentNullException.ThrowIfNull(payload);
        ArgumentNullException.ThrowIfNull(edits);
        result = null;
        if (!TryDecodePayload(payload, out var document, out var leaves, out var original, out reason)
            || document is null
            || leaves is null
            || original is null)
        {
            return false;
        }

        if (edits.Count == 0)
        {
            result = [.. payload];
            return true;
        }

        var leafById = new Dictionary<string, XmlLeaf>(leaves.Count, StringComparer.Ordinal);
        foreach (var leaf in leaves)
        {
            leafById[leaf.Value.Id] = leaf;
        }

        var splices = new List<TextSplice>();
        var edited = new Dictionary<string, ParameterEdit>(StringComparer.Ordinal);
        foreach (var edit in edits)
        {
            ArgumentNullException.ThrowIfNull(edit);
            if (!leafById.TryGetValue(edit.Id, out var leaf))
            {
                reason = $"xml.leaf-missing: '{edit.Id}'";
                return false;
            }

            if (!edited.TryAdd(edit.Id, edit))
            {
                reason = $"xml.duplicate-edit: '{edit.Id}'";
                return false;
            }

            var newText = edit.Display
                ?? (edit.Normalized is { } numeric ? ParameterSnapshotComparer.FormatNumber(numeric) : string.Empty);
            if (leaf.IsText)
            {
                if (!TryTextSplice(leaf, newText, edit.Id, splices, out reason))
                {
                    return false;
                }
            }
            else if (!string.Equals(leaf.Text, newText, StringComparison.Ordinal))
            {
                var attribute = leaf.Attribute!;
                splices.Add(new TextSplice(
                    StreamId,
                    attribute.ValueStart,
                    attribute.ValueLength,
                    XmlTextWriter.EscapeAttribute(newText)));
            }
        }

        if (splices.Count == 0)
        {
            result = [.. payload];
            return true;
        }

        byte[] serialized;
        try
        {
            serialized = document.Apply(splices).Encode();
        }
        catch (Exception exception) when (exception is ArgumentException or FormatException)
        {
            reason = $"{RoundtripUnsafe}: applying splices failed ({exception.Message})";
            return false;
        }

        if (!TryDecodePayload(serialized, out _, out _, out var redecoded, out var decodeReason) || redecoded is null)
        {
            reason = $"{RoundtripUnsafe}: re-decoded payload is invalid ({decodeReason})";
            return false;
        }

        if (!Verify(original, redecoded, edited))
        {
            reason = $"{RoundtripUnsafe}: re-decoded snapshot differs from the original outside the edited parameters";
            return false;
        }

        result = serialized;
        return true;
    }

    private static bool TryTextSplice(XmlLeaf leaf, string newText, string id, List<TextSplice> splices, out string? reason)
    {
        reason = null;
        var element = leaf.Element;
        if (element.Children.Count == 1 && element.Children[0] is XmlTextNode textNode)
        {
            if (!string.Equals(textNode.Text, newText, StringComparison.Ordinal))
            {
                splices.Add(new TextSplice(StreamId, textNode.Start, textNode.Length, XmlTextWriter.EscapeText(newText)));
            }

            return true;
        }

        if (element.Children.Count == 0 && element.ContentStart == element.ContentEnd)
        {
            if (newText.Length > 0)
            {
                splices.Add(new TextSplice(StreamId, element.ContentStart, 0, XmlTextWriter.EscapeText(newText)));
            }

            return true;
        }

        reason = $"xml.text-unsupported: '{id}'";
        return false;
    }

    private static bool Verify(ParameterSnapshot original, ParameterSnapshot redecoded, Dictionary<string, ParameterEdit> edited)
    {
        if (redecoded.Parameters.Count != original.Parameters.Count)
        {
            return false;
        }

        for (var index = 0; index < original.Parameters.Count; index++)
        {
            var originalValue = original.Parameters[index];
            var redecodedValue = redecoded.Parameters[index];
            if (!string.Equals(originalValue.Id, redecodedValue.Id, StringComparison.Ordinal))
            {
                return false;
            }

            var expected = edited.TryGetValue(originalValue.Id, out var edit)
                ? ParameterSnapshotComparer.ExpectedFromEdit(edit)
                : originalValue;
            if (!ParameterSnapshotComparer.ValuesEquivalent(redecodedValue, expected))
            {
                return false;
            }
        }

        return true;
    }

    private static void Visit(XmlElementNode element, string path, List<XmlLeaf> leaves, ref bool complete)
    {
        var module = path.Length == 0 ? null : path;
        foreach (var attribute in element.Attributes)
        {
            leaves.Add(CreateLeaf(
                path + "@" + attribute.Name,
                module,
                attribute.Name,
                attribute.Value,
                element,
                attribute,
                isText: false));
        }

        var hasChildElements = false;
        var hasOtherNodes = false;
        var textNodes = 0;
        XmlTextNode? singleText = null;
        foreach (var child in element.Children)
        {
            switch (child)
            {
                case XmlElementNode:
                    hasChildElements = true;
                    break;
                case XmlTextNode text:
                    textNodes++;
                    singleText = text;
                    break;
                default:
                    hasOtherNodes = true;
                    break;
            }
        }

        if (hasOtherNodes)
        {
            complete = false;
        }

        if (hasChildElements)
        {
            foreach (var child in element.Children)
            {
                if (child is XmlTextNode text && !IsWhitespace(text.Text))
                {
                    complete = false;
                    break;
                }
            }
        }
        else if (textNodes == 1 && singleText is not null)
        {
            if (!IsWhitespace(singleText.Text))
            {
                leaves.Add(CreateLeaf(
                    path + "#text",
                    module,
                    "#text",
                    singleText.Text,
                    element,
                    attribute: null,
                    isText: true));
            }
        }
        else if (textNodes > 1)
        {
            complete = false;
        }

        var index = 0;
        foreach (var child in element.ChildElements)
        {
            var childPath = path.Length == 0
                ? index.ToString(CultureInfo.InvariantCulture)
                : path + "/" + index.ToString(CultureInfo.InvariantCulture);
            Visit(child, childPath, leaves, ref complete);
            index++;
        }
    }

    private static XmlLeaf CreateLeaf(
        string id,
        string? module,
        string name,
        string text,
        XmlElementNode element,
        XmlAttributeNode? attribute,
        bool isText)
    {
        var numeric = TryNumber(text);
        var value = new PluginParameterValue(id, module, name, numeric, numeric, text);
        return new XmlLeaf(value, element, attribute, isText, text);
    }

    private static double? TryNumber(string text)
    {
        return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value : null;
    }

    private static bool IsWhitespace(string text)
    {
        foreach (var character in text)
        {
            if (character is not (' ' or '\t' or '\r' or '\n'))
            {
                return false;
            }
        }

        return true;
    }

    private sealed record XmlLeaf(
        PluginParameterValue Value,
        XmlElementNode Element,
        XmlAttributeNode? Attribute,
        bool IsText,
        string Text);
}
