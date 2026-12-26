using System.Text;
using ConflictResolutionEngine.Core.Model;
using ConflictResolutionEngine.Native.Text;

namespace ConflictResolutionEngine.Formats.Ableton;

/// <summary>
/// Noise-stripped digest of an entity's native XML subtree. The canonical form drops noise
/// elements (<see cref="AlsNoiseFields"/>), elements belonging to lifted child entities (passed as
/// <c>excludedElements</c> so a child edit never flags the parent), sorts attributes by name,
/// collapses inter-element whitespace and keeps text verbatim. This is the coverage-gap detector
/// behind invariant 1: a change that no lifted field explains changes the digest.
/// </summary>
public static class AlsNativeDigest
{
    /// <summary>Computes the digest of the whole subtree with no exclusions.</summary>
    public static ContentHash Compute(XmlElementNode entityNode)
    {
        return Compute(entityNode, excludedElements: null);
    }

    /// <summary>
    /// Computes the digest of <paramref name="entityNode"/> skipping any descendant element in
    /// <paramref name="excludedElements"/> together with its subtree. The root itself is always
    /// included even when it is present in the exclusion set.
    /// </summary>
    public static ContentHash Compute(XmlElementNode entityNode, IReadOnlySet<XmlElementNode>? excludedElements)
    {
        ArgumentNullException.ThrowIfNull(entityNode);
        var builder = new StringBuilder(256);
        WriteElement(builder, entityNode, isRoot: true, excludedElements);
        return ContentHash.OfString(builder.ToString());
    }

    private static void WriteElement(
        StringBuilder builder,
        XmlElementNode element,
        bool isRoot,
        IReadOnlySet<XmlElementNode>? excludedElements)
    {
        if (!isRoot && excludedElements is not null && excludedElements.Contains(element))
        {
            return;
        }

        if (AlsNoiseFields.IsNoise(element.Name))
        {
            return;
        }

        builder.Append('<').Append(element.Name);
        foreach (var attribute in element.Attributes.OrderBy(static attribute => attribute.Name, StringComparer.Ordinal))
        {
            builder.Append(' ')
                .Append(attribute.Name)
                .Append("=\"")
                .Append(XmlTextWriter.EscapeAttribute(attribute.Value))
                .Append('"');
        }

        builder.Append('>');
        var hasElementChild = false;
        foreach (var child in element.Children)
        {
            if (child is XmlElementNode)
            {
                hasElementChild = true;
                break;
            }
        }

        foreach (var child in element.Children)
        {
            switch (child)
            {
                case XmlElementNode childElement:
                    WriteElement(builder, childElement, isRoot: false, excludedElements);
                    break;
                case XmlTextNode text:
                    if (hasElementChild && IsXmlWhitespace(text.Raw))
                    {
                        break;
                    }

                    builder.Append(text.Raw);
                    break;
                case XmlCDataNode cdata:
                    builder.Append("<![CDATA[").Append(cdata.Content).Append("]]>");
                    break;
                case XmlCommentNode comment:
                    builder.Append("<!--").Append(comment.Content).Append("-->");
                    break;
                case XmlProcessingInstructionNode instruction:
                    builder.Append("<?").Append(instruction.Target).Append(' ').Append(instruction.Data).Append("?>");
                    break;
                default:
                    break;
            }
        }

        builder.Append("</").Append(element.Name).Append('>');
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
}
