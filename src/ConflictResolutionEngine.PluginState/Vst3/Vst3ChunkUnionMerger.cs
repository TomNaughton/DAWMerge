namespace ConflictResolutionEngine.PluginState.Vst3;

/// <summary>Result of a per-chunk union merge: the merged container, or the ids that conflict plus a reason.</summary>
public sealed record Vst3ChunkUnionResult(
    bool Success,
    Vst3PresetContainer? Merged,
    IReadOnlyList<string> ConflictingChunkIds,
    string? Reason);

/// <summary>
/// Union-merges three parsed VST3 preset containers per documented chunk id. Chunks are independent
/// documented sections whose contents are never interpreted: ours==base → theirs, theirs==base →
/// ours, ours==theirs → ours, otherwise the chunk id conflicts. Chunk order: base order, then new
/// chunks (ours first, then theirs, each ordered by id).
/// </summary>
public static class Vst3ChunkUnionMerger
{
    public static Vst3ChunkUnionResult TryMerge(
        Vst3PresetContainer baseContainer,
        Vst3PresetContainer ours,
        Vst3PresetContainer theirs)
    {
        ArgumentNullException.ThrowIfNull(baseContainer);
        ArgumentNullException.ThrowIfNull(ours);
        ArgumentNullException.ThrowIfNull(theirs);
        if (!string.Equals(ours.ClassId, baseContainer.ClassId, StringComparison.Ordinal)
            || !string.Equals(theirs.ClassId, baseContainer.ClassId, StringComparison.Ordinal)
            || ours.Version != baseContainer.Version
            || theirs.Version != baseContainer.Version)
        {
            return new Vst3ChunkUnionResult(false, null, [], "VST3 preset containers disagree on class id or version");
        }

        var baseById = Index(baseContainer);
        var oursById = Index(ours);
        var theirsById = Index(theirs);
        var ids = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var chunk in baseContainer.Chunks)
        {
            if (seen.Add(chunk.Id))
            {
                ids.Add(chunk.Id);
            }
        }

        foreach (var id in oursById.Keys.OrderBy(static id => id, StringComparer.Ordinal))
        {
            if (seen.Add(id))
            {
                ids.Add(id);
            }
        }

        foreach (var id in theirsById.Keys.OrderBy(static id => id, StringComparer.Ordinal))
        {
            if (seen.Add(id))
            {
                ids.Add(id);
            }
        }

        var mergedChunks = new List<Vst3Chunk>(ids.Count);
        var conflicts = new List<string>();
        foreach (var id in ids)
        {
            baseById.TryGetValue(id, out var baseChunk);
            oursById.TryGetValue(id, out var oursChunk);
            theirsById.TryGetValue(id, out var theirsChunk);
            byte[]? data;
            if (ChunkEquals(oursChunk, baseChunk))
            {
                data = theirsChunk?.Data;
            }
            else if (ChunkEquals(theirsChunk, baseChunk))
            {
                data = oursChunk?.Data;
            }
            else if (ChunkEquals(oursChunk, theirsChunk))
            {
                data = oursChunk?.Data;
            }
            else
            {
                conflicts.Add(id);
                continue;
            }

            if (data is not null)
            {
                mergedChunks.Add(new Vst3Chunk(id, [.. data]));
            }
        }

        if (conflicts.Count > 0)
        {
            return new Vst3ChunkUnionResult(
                false,
                null,
                conflicts,
                $"both sides changed the same chunk(s): {string.Join(", ", conflicts)}");
        }

        return new Vst3ChunkUnionResult(
            true,
            new Vst3PresetContainer(baseContainer.Version, baseContainer.ClassId, mergedChunks),
            [],
            null);
    }

    private static Dictionary<string, Vst3Chunk> Index(Vst3PresetContainer container)
    {
        var index = new Dictionary<string, Vst3Chunk>(container.Chunks.Count, StringComparer.Ordinal);
        foreach (var chunk in container.Chunks)
        {
            index[chunk.Id] = chunk;
        }

        return index;
    }

    private static bool ChunkEquals(Vst3Chunk? left, Vst3Chunk? right)
    {
        if (ReferenceEquals(left, right))
        {
            return true;
        }

        if (left is null || right is null)
        {
            return false;
        }

        return left.Data.AsSpan().SequenceEqual(right.Data);
    }
}
