using System.Text;
using ConflictResolutionEngine.Core.Abstractions;

namespace ConflictResolutionEngine.Native.Text;

/// <summary>
/// A byte-faithful REAPER chunk document: the original text plus the parsed tree. A no-op
/// <see cref="Encode"/> reproduces the input exactly; edits are validated, non-overlapping
/// <see cref="TextSplice"/> values applied to the original text and re-parsed.
/// </summary>
public sealed class LosslessChunkDocument : NativeDocument
{
    public const string DefaultFormatId = "rpp";
    public const string DefaultContainerKind = "chunk";

    private readonly NativeTextStream[] _streams;

    public LosslessChunkDocument(
        string streamId,
        string text,
        IReadOnlyList<RppNode> nodes,
        string formatId = DefaultFormatId,
        string containerKind = DefaultContainerKind)
    {
        ArgumentException.ThrowIfNullOrEmpty(streamId);
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(nodes);
        ArgumentException.ThrowIfNullOrEmpty(formatId);
        ArgumentException.ThrowIfNullOrEmpty(containerKind);
        StreamId = streamId;
        Text = text;
        Nodes = nodes;
        FormatId = formatId;
        ContainerKind = containerKind;
        _streams = [new NativeTextStream(streamId, text)];
    }

    /// <summary>Identifier of the single text stream this document exposes.</summary>
    public string StreamId { get; }

    /// <summary>The verbatim chunk text.</summary>
    public string Text { get; }

    /// <summary>Top-level nodes in document order.</summary>
    public IReadOnlyList<RppNode> Nodes { get; }

    public override string FormatId { get; }

    public override string ContainerKind { get; }

    public override IReadOnlyList<NativeTextStream> Streams => _streams;

    public override LosslessChunkDocument Apply(IReadOnlyList<TextSplice> splices)
    {
        ArgumentNullException.ThrowIfNull(splices);
        if (splices.Count == 0)
        {
            return this;
        }

        var updated = TextSplicing.Apply(Text, splices, StreamId);
        return LosslessChunkParser.Parse(updated, StreamId, FormatId, ContainerKind);
    }

    /// <inheritdoc />
    public override byte[] Encode()
    {
        return Encoding.UTF8.GetBytes(Text);
    }

    /// <summary>Returns a copy of this document tagged with a different format id and container kind.</summary>
    public LosslessChunkDocument WithFormat(string formatId, string containerKind)
    {
        ArgumentException.ThrowIfNullOrEmpty(formatId);
        ArgumentException.ThrowIfNullOrEmpty(containerKind);
        return new LosslessChunkDocument(StreamId, Text, Nodes, formatId, containerKind);
    }

    /// <summary>
    /// Resolves a node path such as <c>"0/3/1"</c>: each segment indexes nodes (chunks, structs and raw
    /// lines, in document order) of the current container — <see cref="Nodes"/> for the first segment,
    /// then the chunk children. Returns <c>null</c> when malformed or absent.
    /// </summary>
    public RppNode? TryFindByPath(string? path)
    {
        if (string.IsNullOrEmpty(path))
        {
            return null;
        }

        int[] indices;
        try
        {
            indices = TextSplicing.ParseIndexPath(path, nameof(path));
        }
        catch (FormatException)
        {
            return null;
        }

        return Resolve(indices, path, throwOnMissing: false);
    }

    /// <summary>Resolves a node path, throwing <see cref="FormatException"/> when malformed and <see cref="KeyNotFoundException"/> when absent.</summary>
    public RppNode FindByPath(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        var indices = TextSplicing.ParseIndexPath(path, nameof(path));
        if (indices.Length == 0)
        {
            throw new KeyNotFoundException("An empty path does not select a chunk node.");
        }

        return Resolve(indices, path, throwOnMissing: true)!;
    }

    private RppNode? Resolve(int[] indices, string path, bool throwOnMissing)
    {
        IReadOnlyList<RppNode> current = Nodes;
        RppNode? node = null;
        foreach (var index in indices)
        {
            if (index < 0 || index >= current.Count)
            {
                if (throwOnMissing)
                {
                    throw new KeyNotFoundException($"Chunk path '{path}' does not resolve to a node.");
                }

                return null;
            }

            node = current[index];
            current = node is RppChunkNode chunk ? chunk.Children : [];
        }

        return node;
    }
}
