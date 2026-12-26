using System.Text;
using ConflictResolutionEngine.Core.Model;
using ConflictResolutionEngine.Native.Text;

namespace ConflictResolutionEngine.Formats.DawProject;

/// <summary>
/// Noise- and cosmetic-stripped digest of an entity's native XML subtree in <c>project.xml</c>.
/// Canonicalisation drops noise elements and attributes (<see cref="DawProjectNoiseFields"/>),
/// drops cosmetic attributes (<c>color</c>) when the owning entity lifts them, skips elements that
/// belong to lifted child entities (passed by the lifter so a child edit never flags its parent),
/// sorts attributes by name, collapses inter-element whitespace and keeps text verbatim.
/// </summary>
public static class DawProjectNativeDigest
{
    /// <summary>Computes the digest of the whole subtree with no exclusions.</summary>
    public static ContentHash Compute(XmlElementNode entityNode)
    {
        return Compute(entityNode, excludedElements: null, dropCosmeticAttributes: false);
    }

    /// <summary>
    /// Computes the digest of <paramref name="entityNode"/> skipping any descendant element in
    /// <paramref name="excludedElements"/> together with its subtree. The root itself is always
    /// included even when it is present in the exclusion set.
    /// </summary>
    public static ContentHash Compute(
        XmlElementNode entityNode,
        IReadOnlySet<XmlElementNode>? excludedElements,
        bool dropCosmeticAttributes = false)
    {
        ArgumentNullException.ThrowIfNull(entityNode);
        var builder = new StringBuilder(256);
        WriteElement(builder, entityNode, isRoot: true, excludedElements, dropCosmeticAttributes);
        return ContentHash.OfString(builder.ToString());
    }

    private static void WriteElement(
        StringBuilder builder,
        XmlElementNode element,
        bool isRoot,
        IReadOnlySet<XmlElementNode>? excludedElements,
        bool dropCosmeticAttributes)
    {
        if (!isRoot && excludedElements is not null && excludedElements.Contains(element))
        {
            return;
        }

        if (DawProjectNoiseFields.IsNoiseElement(element.Name))
        {
            return;
        }

        builder.Append('<').Append(element.Name);
        foreach (var attribute in element.Attributes.OrderBy(static attribute => attribute.Name, StringComparer.Ordinal))
        {
            if (DawProjectNoiseFields.IsNoiseAttribute(attribute.Name)
                || (dropCosmeticAttributes && string.Equals(attribute.Name, "color", StringComparison.Ordinal)))
            {
                continue;
            }

            builder.Append(' ')
                .Append(attribute.Name)
                .Append("=\"")
                .Append(XmlTextWriter.EscapeAttribute(attribute.Value))
                .Append('"');
        }

        builder.Append('>');
        var hasElementChild = element.Children.Any(static child => child is XmlElementNode);
        foreach (var child in element.Children)
        {
            switch (child)
            {
                case XmlElementNode childElement:
                    WriteElement(builder, childElement, isRoot: false, excludedElements, dropCosmeticAttributes);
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
