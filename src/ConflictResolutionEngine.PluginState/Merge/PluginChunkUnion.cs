using ConflictResolutionEngine.Core.Abstractions;
using ConflictResolutionEngine.PluginState.Diff;
using ConflictResolutionEngine.PluginState.Vst3;

namespace ConflictResolutionEngine.PluginState.Merge;

/// <summary>
/// Merger-facing VST3 chunk union: either the merged container or an explicit issue code plus the
/// change summaries used as evidence.
/// </summary>
public sealed record PluginChunkUnionResult(
    Vst3PresetContainer? Merged,
    IReadOnlyList<string> ConflictingChunkIds,
    string? IssueCode,
    string? IssueMessage,
    ChunkDeltaSummary BaseToOurs,
    ChunkDeltaSummary BaseToTheirs);

/// <summary>Runs the per-chunk VST3 union merge and maps failures to explicit issue codes.</summary>
public static class PluginChunkUnion
{
    public const string BothChangedSameChunk = "opaque.both-changed-same-chunk";
    public const string IncompatibleContainer = "opaque.incompatible-container";

    public static PluginChunkUnionResult TryMerge(
        Vst3PresetContainer baseContainer,
        Vst3PresetContainer ours,
        Vst3PresetContainer theirs)
    {
        ArgumentNullException.ThrowIfNull(baseContainer);
        ArgumentNullException.ThrowIfNull(ours);
        ArgumentNullException.ThrowIfNull(theirs);
        var union = Vst3ChunkUnionMerger.TryMerge(baseContainer, ours, theirs);
        var baseToOurs = PluginStateDiffer.SummarizeChunks(PluginStateDiffer.DiffChunks(baseContainer, ours));
        var baseToTheirs = PluginStateDiffer.SummarizeChunks(PluginStateDiffer.DiffChunks(baseContainer, theirs));
        if (union.Success && union.Merged is not null)
        {
            return new PluginChunkUnionResult(union.Merged, [], null, null, baseToOurs, baseToTheirs);
        }

        if (union.ConflictingChunkIds.Count > 0)
        {
            return new PluginChunkUnionResult(
                null,
                union.ConflictingChunkIds,
                BothChangedSameChunk,
                $"Both sides changed the same opaque VST3 chunk(s): {string.Join(", ", union.ConflictingChunkIds)}.",
                baseToOurs,
                baseToTheirs);
        }

        return new PluginChunkUnionResult(
            null,
            [],
            IncompatibleContainer,
            union.Reason ?? "VST3 preset containers cannot be union-merged.",
            baseToOurs,
            baseToTheirs);
    }
}
