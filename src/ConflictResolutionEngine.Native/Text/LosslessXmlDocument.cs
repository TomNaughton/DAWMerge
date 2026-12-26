using System.Text;
using ConflictResolutionEngine.Core.Abstractions;

namespace ConflictResolutionEngine.Native.Text;

/// <summary>
/// A byte-faithful XML document: the original text plus the parsed spans. A no-op <see cref="Encode"/>
/// reproduces the input exactly; edits are validated, non-overlapping <see cref="TextSplice"/> values
/// applied to the original text and re-parsed.
/// </summary>
public sealed class LosslessXmlDocument : NativeDocument
{
    public const string DefaultFormatId = "xml";
    public const string DefaultContainerKind = "xml";

    private readonly NativeTextStream[] _streams;

    public LosslessXmlDocument(
        string streamId,
        string text,
        XmlElementNode root,
        string formatId = DefaultFormatId,
        string containerKind = DefaultContainerKind)
    {
        ArgumentException.ThrowIfNullOrEmpty(streamId);
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(root);
        ArgumentException.ThrowIfNullOrEmpty(formatId);
        ArgumentException.ThrowIfNullOrEmpty(containerKind);
        StreamId = streamId;
        Text = text;
        Root = root;
        FormatId = formatId;
        ContainerKind = containerKind;
        _streams = [new NativeTextStream(streamId, text)];
    }

    /// <summary>Identifier of the single text stream this document exposes.</summary>
    public string StreamId { get; }

    /// <summary>The verbatim XML text.</summary>
    public string Text { get; }

    /// <summary>Root element of the parsed tree.</summary>
    public XmlElementNode Root { get; }

    public override string FormatId { get; }

    public override string ContainerKind { get; }

    public override IReadOnlyList<NativeTextStream> Streams => _streams;

    public override LosslessXmlDocument Apply(IReadOnlyList<TextSplice> splices)
    {
        ArgumentNullException.ThrowIfNull(splices);
        if (splices.Count == 0)
        {
            return this;
        }

        var updated = TextSplicing.Apply(Text, splices, StreamId);
        return LosslessXmlParser.Parse(updated, StreamId, FormatId, ContainerKind);
    }

    /// <inheritdoc />
    public override byte[] Encode()
    {
        return Encoding.UTF8.GetBytes(Text);
    }

    /// <summary>Returns a copy of this document tagged with a different format id and container kind.</summary>
    public LosslessXmlDocument WithFormat(string formatId, string containerKind)
    {
        ArgumentException.ThrowIfNullOrEmpty(formatId);
        ArgumentException.ThrowIfNullOrEmpty(containerKind);
        return new LosslessXmlDocument(StreamId, Text, Root, formatId, containerKind);
    }

    /// <summary>
    /// Resolves child-element indices from <see cref="Root"/> (text, comments, PIs and CDATA are ignored at
    /// every step). An empty path selects <see cref="Root"/>. Returns <c>null</c> when the path is malformed
    /// or does not exist.
    /// </summary>
    public XmlElementNode? TryFindByIndexPath(string? indexPath)
    {
        int[] indices;
        try
        {
            indices = TextSplicing.ParseIndexPath(indexPath, nameof(indexPath));
        }
        catch (FormatException)
        {
            return null;
        }

        var current = Root;
        foreach (var index in indices)
        {
            XmlElementNode? next = null;
            var position = 0;
            foreach (var child in current.ChildElements)
            {
                if (position == index)
                {
                    next = child;
                    break;
                }

                position++;
            }

            if (next is null)
            {
                return null;
            }

            current = next;
        }

        return current;
    }

    /// <summary>Resolves an index path, throwing <see cref="FormatException"/> when malformed and <see cref="KeyNotFoundException"/> when absent.</summary>
    public XmlElementNode FindByIndexPath(string indexPath)
    {
        ArgumentNullException.ThrowIfNull(indexPath);
        var indices = TextSplicing.ParseIndexPath(indexPath, nameof(indexPath));
        var current = Root;
        foreach (var index in indices)
        {
            XmlElementNode? next = null;
            var position = 0;
            foreach (var child in current.ChildElements)
            {
                if (position == index)
                {
                    next = child;
                    break;
                }

                position++;
            }

            if (next is null)
            {
                throw new KeyNotFoundException($"Index path '{indexPath}' does not resolve to an element under '{Root.Name}'.");
            }

            current = next;
        }

        return current;
    }

    /// <summary>Returns the span of the raw value of an attribute on the given element.</summary>
    public bool TryGetAttributeSpan(XmlElementNode element, string attributeName, out int valueStart, out int valueLength)
    {
        ArgumentNullException.ThrowIfNull(element);
        ArgumentNullException.ThrowIfNull(attributeName);
        if (element.Start < 0 || element.End > Text.Length)
        {
            throw new ArgumentException("Element does not belong to this document's text.", nameof(element));
        }

        return element.TryGetAttributeSpan(attributeName, out valueStart, out valueLength);
    }
}
