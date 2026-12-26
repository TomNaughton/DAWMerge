using System.Text;
using ConflictResolutionEngine.Core.Model;
using ConflictResolutionEngine.Native.Text;

namespace ConflictResolutionEngine.Formats.Reaper;

/// <summary>
/// Noise-stripped digest of an entity's native RPP subtree (or plugin-slot region). Canonicalisation
/// drops noise structs (<see cref="RppNoiseFields"/>), excludes nodes that belong to lifted child
/// entities (passed by the lifter so a child edit never flags its parent), and trims raw-line
/// indentation. Envelope <c>PT</c> structs can mask the per-point <c>selected</c> flag.
/// </summary>
public static class RppNativeDigest
{
    /// <summary>Digest of a single node and its subtree.</summary>
    public static ContentHash Compute(RppNode node, IReadOnlySet<RppNode>? excludedNodes = null, bool maskPtSelected = false)
    {
        ArgumentNullException.ThrowIfNull(node);
        return ComputeRegion([node], excludedNodes, maskPtSelected);
    }

    /// <summary>Digest of an ordered region of sibling nodes (for example a plugin FX slot).</summary>
    public static ContentHash ComputeRegion(
        IReadOnlyList<RppNode> nodes,
        IReadOnlySet<RppNode>? excludedNodes = null,
        bool maskPtSelected = false)
    {
        ArgumentNullException.ThrowIfNull(nodes);
        var builder = new StringBuilder(256);
        foreach (var node in nodes)
        {
            WriteNode(builder, node, excludedNodes, maskPtSelected);
        }

        return ContentHash.OfString(builder.ToString());
    }

    private static void WriteNode(StringBuilder builder, RppNode node, IReadOnlySet<RppNode>? excluded, bool maskPtSelected)
    {
        if (excluded is not null && excluded.Contains(node))
        {
            return;
        }

        switch (node)
        {
            case RppStructNode structure:
                WriteStruct(builder, structure, maskPtSelected);
                break;
            case RppChunkNode chunk:
                builder.Append("C:").Append(chunk.Token);
                foreach (var parameter in chunk.HeaderParams)
                {
                    builder.Append('\t').Append(parameter);
                }

                if (chunk.TrailingMarker is { } marker)
                {
                    builder.Append('\t').Append(marker);
                }

                builder.Append('\n');
                foreach (var child in chunk.Children)
                {
                    WriteNode(builder, child, excluded, maskPtSelected);
                }

                builder.Append("E:").Append(chunk.Token).Append('\n');
                break;
            case RppRawLineNode raw:
                var trimmed = raw.RawLine.Trim();
                if (trimmed.Length > 0)
                {
                    builder.Append("R:").Append(trimmed).Append('\n');
                }

                break;
            default:
                break;
        }
    }

    private static void WriteStruct(StringBuilder builder, RppStructNode structure, bool maskPtSelected)
    {
        if (RppNoiseFields.IsNoise(structure.Token))
        {
            return;
        }

        builder.Append("S:").Append(structure.Token);
        var isEnvelopePoint = maskPtSelected && string.Equals(structure.Token, "PT", StringComparison.Ordinal);
        for (var index = 0; index < structure.Params.Count; index++)
        {
            if (isEnvelopePoint && index == RppNoiseFields.PtSelectedParamIndex)
            {
                continue;
            }

            builder.Append('\t').Append(structure.Params[index]);
        }

        builder.Append('\n');
    }
}
