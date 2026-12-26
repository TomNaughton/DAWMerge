using ConflictResolutionEngine.Core.Abstractions;
using ConflictResolutionEngine.Core.Model;
using ConflictResolutionEngine.PluginState.Text;
using ConflictResolutionEngine.PluginState.Vst3;

namespace ConflictResolutionEngine.PluginState.Diff;

/// <summary>
/// Diffs plugin-state blobs and parameter snapshots only through documented structures: VST3 preset
/// chunks, JSON leaves and XML element text/attributes. Unknown payloads produce no deltas and are
/// reported as not fully explained.
/// </summary>
public static class PluginStateDiffer
{
    /// <summary>
    /// Joins two snapshots by parameter id and reports changed values: a numeric difference beyond
    /// <c>max(1e-9, 1e-7 * max(|a|, |b|))</c> or differing display text counts as a change.
    /// </summary>
    public static IReadOnlyList<ParameterDelta> DiffSnapshots(ParameterSnapshot baseSnapshot, ParameterSnapshot otherSnapshot)
    {
        ArgumentNullException.ThrowIfNull(baseSnapshot);
        ArgumentNullException.ThrowIfNull(otherSnapshot);
        var otherById = new Dictionary<string, PluginParameterValue>(otherSnapshot.Parameters.Count, StringComparer.Ordinal);
        foreach (var value in otherSnapshot.Parameters)
        {
            otherById[value.Id] = value;
        }

        var deltas = new List<ParameterDelta>();
        var visited = new HashSet<string>(StringComparer.Ordinal);
        foreach (var baseValue in baseSnapshot.Parameters)
        {
            visited.Add(baseValue.Id);
            if (!otherById.TryGetValue(baseValue.Id, out var otherValue))
            {
                deltas.Add(CreateDelta(baseValue, null, ParameterDeltaKind.Removed));
            }
            else if (!ParameterSnapshotComparer.ValuesEquivalent(baseValue, otherValue))
            {
                deltas.Add(CreateDelta(baseValue, otherValue, ParameterDeltaKind.Changed));
            }
        }

        foreach (var otherValue in otherSnapshot.Parameters)
        {
            if (visited.Add(otherValue.Id))
            {
                deltas.Add(CreateDelta(null, otherValue, ParameterDeltaKind.Added));
            }
        }

        return deltas;
    }

    /// <summary>
    /// Interprets a base→other plugin-state change: VST3 preset containers yield chunk deltas
    /// (never fully explained), matching text codecs yield parameter deltas, equal parameters with
    /// different bytes yield <see cref="StateDiff.NonParameterChanged"/> and anything else stays
    /// unexplained with no method.
    /// </summary>
    public static StateDiff Diff(
        byte[]? baseBlob,
        byte[]? otherBlob,
        PluginStatePipeline? pipeline = null,
        string nativeEncoding = "binary")
    {
        pipeline ??= PluginStatePipeline.Default;
        if (PluginStateBytes.Equal(baseBlob, otherBlob))
        {
            return new StateDiff(false, [], [], false, null, true);
        }

        var baseAnalysis = baseBlob is null ? null : pipeline.Analyze(baseBlob, nativeEncoding);
        var otherAnalysis = otherBlob is null ? null : pipeline.Analyze(otherBlob, nativeEncoding);
        var basePreset = baseAnalysis?.Vst3Preset;
        var otherPreset = otherAnalysis?.Vst3Preset;
        if ((baseAnalysis is null || basePreset is not null)
            && (otherAnalysis is null || otherPreset is not null)
            && (basePreset is not null || otherPreset is not null))
        {
            var chunks = DiffChunks(basePreset, otherPreset);
            return new StateDiff(true, [], chunks, false, Vst3PresetIntrospector.Method, false);
        }

        var baseCodec = baseAnalysis?.Codec;
        var baseSnapshot = baseAnalysis?.Snapshot;
        var otherCodec = otherAnalysis?.Codec;
        var otherSnapshot = otherAnalysis?.Snapshot;
        var baseReadable = baseCodec is not null && baseSnapshot is not null;
        var otherReadable = otherCodec is not null && otherSnapshot is not null;
        if ((baseAnalysis is null || baseReadable)
            && (otherAnalysis is null || otherReadable)
            && (baseReadable || otherReadable))
        {
            var method = baseReadable ? baseCodec!.Method : otherCodec!.Method;
            if ((!baseReadable || string.Equals(baseCodec!.Method, method, StringComparison.Ordinal))
                && (!otherReadable || string.Equals(otherCodec!.Method, method, StringComparison.Ordinal)))
            {
                var effectiveBase = baseSnapshot ?? EmptySnapshot(method);
                var effectiveOther = otherSnapshot ?? EmptySnapshot(method);
                var parameters = DiffSnapshots(effectiveBase, effectiveOther);
                var complete = (baseSnapshot?.IsComplete ?? true) && (otherSnapshot?.IsComplete ?? true);
                var nonParameterChanged = parameters.Count == 0;
                return new StateDiff(
                    true,
                    parameters,
                    [],
                    nonParameterChanged,
                    method,
                    complete && !nonParameterChanged);
            }
        }

        return new StateDiff(true, [], [], false, null, false);
    }

    /// <summary>Diffs two VST3 preset containers chunk by chunk (either side may be absent).</summary>
    public static IReadOnlyList<ChunkDelta> DiffChunks(Vst3PresetContainer? baseContainer, Vst3PresetContainer? otherContainer)
    {
        var deltas = new List<ChunkDelta>();
        var otherById = new Dictionary<string, Vst3Chunk>(StringComparer.Ordinal);
        if (otherContainer is not null)
        {
            foreach (var chunk in otherContainer.Chunks)
            {
                otherById[chunk.Id] = chunk;
            }
        }

        var visited = new HashSet<string>(StringComparer.Ordinal);
        if (baseContainer is not null)
        {
            foreach (var baseChunk in baseContainer.Chunks)
            {
                visited.Add(baseChunk.Id);
                if (!otherById.TryGetValue(baseChunk.Id, out var otherChunk))
                {
                    deltas.Add(new ChunkDelta(baseChunk.Id, ChunkDeltaKind.Removed, baseChunk.Size, null, baseChunk.Hash, null));
                }
                else if (!baseChunk.Data.AsSpan().SequenceEqual(otherChunk.Data))
                {
                    deltas.Add(new ChunkDelta(
                        baseChunk.Id,
                        ChunkDeltaKind.Changed,
                        baseChunk.Size,
                        otherChunk.Size,
                        baseChunk.Hash,
                        otherChunk.Hash));
                }
            }
        }

        if (otherContainer is not null)
        {
            foreach (var otherChunk in otherContainer.Chunks)
            {
                if (visited.Add(otherChunk.Id))
                {
                    deltas.Add(new ChunkDelta(otherChunk.Id, ChunkDeltaKind.Added, null, otherChunk.Size, null, otherChunk.Hash));
                }
            }
        }

        return deltas;
    }

    /// <summary>Summarizes chunk deltas into the Core evidence shape.</summary>
    public static ChunkDeltaSummary SummarizeChunks(IReadOnlyList<ChunkDelta> deltas)
    {
        ArgumentNullException.ThrowIfNull(deltas);
        var changed = new List<string>();
        var added = new List<string>();
        var removed = new List<string>();
        foreach (var delta in deltas)
        {
            switch (delta.Kind)
            {
                case ChunkDeltaKind.Changed:
                    changed.Add(delta.Id);
                    break;
                case ChunkDeltaKind.Added:
                    added.Add(delta.Id);
                    break;
                case ChunkDeltaKind.Removed:
                    removed.Add(delta.Id);
                    break;
                default:
                    break;
            }
        }

        return new ChunkDeltaSummary(changed, added, removed);
    }

    /// <summary>Summarizes parameter deltas into the Core evidence shape.</summary>
    public static ParameterDeltaSummary SummarizeParameters(string method, IReadOnlyList<ParameterDelta> deltas)
    {
        ArgumentException.ThrowIfNullOrEmpty(method);
        ArgumentNullException.ThrowIfNull(deltas);
        var ids = new string[deltas.Count];
        for (var index = 0; index < deltas.Count; index++)
        {
            ids[index] = deltas[index].Id;
        }

        return new ParameterDeltaSummary(method, ids.Length, ids);
    }

    private static ParameterDelta CreateDelta(PluginParameterValue? baseValue, PluginParameterValue? otherValue, ParameterDeltaKind kind)
    {
        var template = otherValue ?? baseValue!;
        return new ParameterDelta(
            template.Id,
            template.Module,
            template.Name,
            kind,
            ParameterSnapshotComparer.Numeric(baseValue),
            ParameterSnapshotComparer.Numeric(otherValue),
            baseValue?.Display,
            otherValue?.Display);
    }

    private static ParameterSnapshot EmptySnapshot(string method)
    {
        return new ParameterSnapshot(method, [], IsComplete: true, ContentHash.Of([]));
    }
}
