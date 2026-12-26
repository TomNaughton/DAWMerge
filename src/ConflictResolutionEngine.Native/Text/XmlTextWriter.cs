using System.Text;

namespace ConflictResolutionEngine.Native.Text;

/// <summary>
/// Serialises parsed XML nodes and re-indents donor subtrees. Serialisation never changes text content:
/// mixed content is emitted verbatim, and formatting whitespace between elements is regenerated from
/// the requested indent unit and newline.
/// </summary>
public static class XmlTextWriter
{
    /// <summary>Escapes <c>&amp;</c>, <c>&lt;</c> and <c>&gt;</c> for element text.</summary>
    public static string EscapeText(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (text.IndexOfAny(['&', '<', '>']) < 0)
        {
            return text;
        }

        var builder = new StringBuilder(text.Length + 8);
        foreach (var character in text)
        {
            switch (character)
            {
                case '&':
                    builder.Append("&amp;");
                    break;
                case '<':
                    builder.Append("&lt;");
                    break;
                case '>':
                    builder.Append("&gt;");
                    break;
                default:
                    builder.Append(character);
                    break;
            }
        }

        return builder.ToString();
    }

    /// <summary>Escapes <c>&amp;</c>, <c>&lt;</c>, <c>&gt;</c>, <c>"</c> and <c>'</c> for attribute values.</summary>
    public static string EscapeAttribute(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (value.IndexOfAny(['&', '<', '>', '"', '\'']) < 0)
        {
            return value;
        }

        var builder = new StringBuilder(value.Length + 8);
        foreach (var character in value)
        {
            switch (character)
            {
                case '&':
                    builder.Append("&amp;");
                    break;
                case '<':
                    builder.Append("&lt;");
                    break;
                case '>':
                    builder.Append("&gt;");
                    break;
                case '"':
                    builder.Append("&quot;");
                    break;
                case '\'':
                    builder.Append("&apos;");
                    break;
                default:
                    builder.Append(character);
                    break;
            }
        }

        return builder.ToString();
    }

    /// <summary>
    /// Serialises <paramref name="node"/> beginning with <paramref name="baseIndent"/>. Element-only
    /// content is laid out one child per line using <paramref name="indentUnit"/> and
    /// <paramref name="newLine"/>; mixed content is emitted inline so text is never altered.
    /// </summary>
    public static string SerializeElement(XmlElementNode node, string indentUnit, string baseIndent, string newLine)
    {
        ArgumentNullException.ThrowIfNull(node);
        ArgumentNullException.ThrowIfNull(indentUnit);
        ArgumentNullException.ThrowIfNull(baseIndent);
        ArgumentNullException.ThrowIfNull(newLine);
        var builder = new StringBuilder();
        WriteElement(builder, node, indentUnit, baseIndent, newLine, depth: 0);
        return builder.ToString();
    }

    /// <summary>
    /// Parses <paramref name="rawXml"/> (a single element subtree) and re-serialises it at
    /// <paramref name="baseIndent"/>, discarding its original leading indentation while keeping every
    /// text node verbatim.
    /// </summary>
    public static string Reindent(string rawXml, string indentUnit, string baseIndent, string newLine)
    {
        ArgumentNullException.ThrowIfNull(rawXml);
        ArgumentNullException.ThrowIfNull(indentUnit);
        ArgumentNullException.ThrowIfNull(baseIndent);
        ArgumentNullException.ThrowIfNull(newLine);
        var document = LosslessXmlParser.Parse(rawXml, "reindent");
        return SerializeElement(document.Root, indentUnit, baseIndent, newLine);
    }

    private static void WriteElement(
        StringBuilder builder,
        XmlElementNode node,
        string indentUnit,
        string baseIndent,
        string newLine,
        int depth)
    {
        var indent = BuildIndent(indentUnit, baseIndent, depth);
        builder.Append(indent);

        if (node.IsSelfClosing)
        {
            AppendStartTag(builder, node, selfClosing: true);
            return;
        }

        if (node.Children.Count == 0)
        {
            AppendStartTag(builder, node, selfClosing: false);
            builder.Append("</").Append(node.Name).Append('>');
            return;
        }

        if (!HasOnlyFormattingWhitespace(node))
        {
            AppendStartTag(builder, node, selfClosing: false);
            foreach (var child in node.Children)
            {
                AppendInline(builder, child);
            }

            builder.Append("</").Append(node.Name).Append('>');
            return;
        }

        AppendStartTag(builder, node, selfClosing: false);
        builder.Append(newLine);
        var childIndent = BuildIndent(indentUnit, baseIndent, depth + 1);
        foreach (var child in node.Children)
        {
            if (child is XmlTextNode)
            {
                continue;
            }

            if (child is XmlElementNode childElement)
            {
                WriteElement(builder, childElement, indentUnit, baseIndent, newLine, depth + 1);
                builder.Append(newLine);
                continue;
            }

            builder.Append(childIndent);
            builder.Append(GetRaw(child));
            builder.Append(newLine);
        }

        builder.Append(indent).Append("</").Append(node.Name).Append('>');
    }

    private static void AppendInline(StringBuilder builder, XmlNode node)
    {
        if (node is XmlElementNode element)
        {
            if (element.IsSelfClosing)
            {
                AppendStartTag(builder, element, selfClosing: true);
                return;
            }

            AppendStartTag(builder, element, selfClosing: false);
            foreach (var child in element.Children)
            {
                AppendInline(builder, child);
            }

            builder.Append("</").Append(element.Name).Append('>');
            return;
        }

        builder.Append(GetRaw(node));
    }

    private static string GetRaw(XmlNode node)
    {
        return node switch
        {
            XmlTextNode text => text.Raw,
            XmlCDataNode cdata => cdata.Raw,
            XmlCommentNode comment => comment.Raw,
            XmlProcessingInstructionNode instruction => instruction.Raw,
            XmlDoctypeNode doctype => doctype.Raw,
            _ => string.Empty,
        };
    }

    private static void AppendStartTag(StringBuilder builder, XmlElementNode node, bool selfClosing)
    {
        builder.Append('<').Append(node.Name);
        foreach (var attribute in node.Attributes)
        {
            builder.Append(' ')
                .Append(attribute.Name)
                .Append('=')
                .Append(attribute.Quote)
                .Append(attribute.EffectiveRawValue)
                .Append(attribute.Quote);
        }

        builder.Append(selfClosing ? "/>" : ">");
    }

    private static bool HasOnlyFormattingWhitespace(XmlElementNode node)
    {
        foreach (var child in node.Children)
        {
            switch (child)
            {
                case XmlElementNode:
                case XmlCommentNode:
                case XmlProcessingInstructionNode:
                    continue;
                case XmlTextNode text when IsXmlWhitespace(text.Raw):
                    continue;
                default:
                    return false;
            }
        }

        return true;
    }

    private static bool IsXmlWhitespace(string text)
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

    private static string BuildIndent(string indentUnit, string baseIndent, int depth)
    {
        if (indentUnit.Length == 0 || depth == 0)
        {
            return baseIndent;
        }

        var builder = new StringBuilder(baseIndent.Length + (indentUnit.Length * depth));
        builder.Append(baseIndent);
        for (var level = 0; level < depth; level++)
        {
            builder.Append(indentUnit);
        }

        return builder.ToString();
    }
}
