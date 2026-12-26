using ConflictResolutionEngine.Core.Abstractions;
using ConflictResolutionEngine.Core.Model;
using ConflictResolutionEngine.PluginState.Diff;
using ConflictResolutionEngine.PluginState.Envelope;
using ConflictResolutionEngine.PluginState.Text;
using ConflictResolutionEngine.PluginState.Vst3;

namespace ConflictResolutionEngine.PluginState.Merge;

/// <summary>
/// Merges three plugin-state blobs behind <see cref="IPluginStateMergeHook"/> by documented
/// structure only, first success wins: byte equality / one side unchanged, the VST3 preset chunk
/// union, a JSON/XML text-codec three-way merge, the optional CLAP probe (step 12), a
/// non-parametric conflict when parameters are equal but bytes differ, otherwise an explicit opaque
/// conflict. Chunk contents are never interpreted and unknown payloads stay opaque.
/// </summary>
public static class PluginStateMerger
{
    public const string CodecRoundtripUnsafe = "codec.roundtrip-unsafe";
    public const string ParameterConflict = "parameter.conflict";
    public const string ResidualWouldBeLost = "residual.would-be-lost";
    public const string NonParametricChange = "nonparametric.change";
    public const string OpaqueUninspectable = "opaque.uninspectable";

    /// <summary>
    /// Runs the documented merge pipeline. Outcome names refer to the side whose blob is the result:
    /// <see cref="PluginStateMergeOutcome.UnchangedOurs"/> means theirs is unchanged from base and
    /// ours is taken; <see cref="PluginStateMergeOutcome.UnchangedTheirs"/> is the mirror.
    /// </summary>
    public static PluginStateMergeResult Merge(
        PluginStateMergeRequest request,
        PluginStatePipeline? pipeline = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();
        pipeline ??= PluginStatePipeline.Default;
        var baseBlob = request.BaseBlob;
        var oursBlob = request.OursBlob;
        var theirsBlob = request.TheirsBlob;

        // 1. Byte equality / one side unchanged.
        if (PluginStateBytes.Equal(oursBlob, theirsBlob))
        {
            return Single(PluginStateMergeOutcome.IdenticalChange, oursBlob, "ours and theirs are byte-identical");
        }

        if (PluginStateBytes.Equal(theirsBlob, baseBlob))
        {
            return Single(PluginStateMergeOutcome.UnchangedOurs, oursBlob, "theirs is unchanged from base");
        }

        if (PluginStateBytes.Equal(oursBlob, baseBlob))
        {
            return Single(PluginStateMergeOutcome.UnchangedTheirs, theirsBlob, "ours is unchanged from base");
        }

        var encoding = request.NativeEncoding;
        var baseAnalysis = baseBlob is null ? null : pipeline.Analyze(baseBlob, encoding);
        var oursAnalysis = oursBlob is null ? null : pipeline.Analyze(oursBlob, encoding);
        var theirsAnalysis = theirsBlob is null ? null : pipeline.Analyze(theirsBlob, encoding);
        var issues = new List<PluginStateMergeIssue>();
        var notes = new List<string>();
        cancellationToken.ThrowIfCancellationRequested();

        // 2. Documented VST3 preset container on all three sides: per-chunk union.
        var basePreset = baseAnalysis?.Vst3Preset;
        var oursPreset = oursAnalysis?.Vst3Preset;
        var theirsPreset = theirsAnalysis?.Vst3Preset;
        ChunkDeltaSummary? chunksOurs = null;
        ChunkDeltaSummary? chunksTheirs = null;
        if (basePreset is not null && oursPreset is not null && theirsPreset is not null)
        {
            var union = PluginChunkUnion.TryMerge(basePreset, oursPreset, theirsPreset);
            chunksOurs = union.BaseToOurs;
            chunksTheirs = union.BaseToTheirs;
            if (union.Merged is not null)
            {
                var mergedBytes = union.Merged.ToBytes();
                var evidence = new PluginStateMergeEvidence(
                    Vst3PresetIntrospector.Method,
                    ChunksBaseToOurs: union.BaseToOurs,
                    ChunksBaseToTheirs: union.BaseToTheirs,
                    ReloadVerified: VerifyChunks(union.Merged, mergedBytes),
                    MergedHash: ContentHash.Of(mergedBytes),
                    Notes: ["merged VST3 preset chunks; chunk contents stay opaque"]);
                return new PluginStateMergeResult(
                    PluginStateMergeOutcome.MergedByChunks,
                    mergedBytes,
                    Vst3PresetIntrospector.Method,
                    evidence,
                    [],
                    []);
            }

            if (union.IssueCode is not null)
            {
                issues.Add(new PluginStateMergeIssue(union.IssueCode, union.IssueMessage ?? union.IssueCode));
            }

            notes.Add("VST3 chunk union failed: " + (union.IssueMessage ?? "conflict"));
        }

        // 3. Same text codec with complete snapshots on all three sides: three-way parameter merge.
        var baseCodec = baseAnalysis?.Codec;
        var baseSnapshot = baseAnalysis?.Snapshot;
        var oursCodec = oursAnalysis?.Codec;
        var oursSnapshot = oursAnalysis?.Snapshot;
        var theirsCodec = theirsAnalysis?.Codec;
        var theirsSnapshot = theirsAnalysis?.Snapshot;
        if (baseAnalysis is not null
            && oursAnalysis is not null
            && theirsAnalysis is not null
            && baseCodec is not null
            && baseSnapshot is not null
            && oursCodec is not null
            && oursSnapshot is not null
            && theirsCodec is not null
            && theirsSnapshot is not null
            && baseSnapshot.IsComplete
            && oursSnapshot.IsComplete
            && theirsSnapshot.IsComplete
            && string.Equals(baseCodec.Method, oursCodec.Method, StringComparison.Ordinal)
            && string.Equals(baseCodec.Method, theirsCodec.Method, StringComparison.Ordinal))
        {
            var codecResult = TryCodecMerge(
                baseBlob,
                oursBlob,
                theirsBlob,
                baseAnalysis,
                oursAnalysis,
                theirsAnalysis,
                issues,
                notes);
            if (codecResult is not null)
            {
                return codecResult;
            }
        }

        // 4. Optional CLAP probe (step 12 supplies the implementation; step 11 runs without one).
        if (request.ProbeAllowed)
        {
            if (pipeline.Probe is not null)
            {
                var probeResult = pipeline.Probe.TryMerge(request, cancellationToken);
                if (probeResult is not null)
                {
                    return probeResult;
                }

                notes.Add("CLAP probe could not inspect this state; continuing without resynthesis");
            }
            else
            {
                notes.Add("CLAP probe was allowed but no probe implementation is available");
            }
        }

        // 5. Parameters readable on both sides and equal, but blob bytes differ: non-parametric change.
        if (oursCodec is not null
            && oursSnapshot is not null
            && theirsCodec is not null
            && theirsSnapshot is not null
            && string.Equals(oursCodec.Method, theirsCodec.Method, StringComparison.Ordinal)
            && PluginStateDiffer.DiffSnapshots(oursSnapshot, theirsSnapshot).Count == 0
            && !PluginStateBytes.Equal(oursBlob, theirsBlob))
        {
            var method = oursCodec.Method;
            var baseReadable = baseCodec is not null
                && baseSnapshot is not null
                && string.Equals(baseCodec.Method, method, StringComparison.Ordinal);
            var evidence = new PluginStateMergeEvidence(
                method,
                baseReadable
                    ? PluginStateDiffer.SummarizeParameters(method, PluginStateDiffer.DiffSnapshots(baseSnapshot!, oursSnapshot))
                    : null,
                baseReadable
                    ? PluginStateDiffer.SummarizeParameters(method, PluginStateDiffer.DiffSnapshots(baseSnapshot!, theirsSnapshot))
                    : null,
                ResidualChanged: true,
                Notes: ["parameters are equal on both sides but the blob bytes differ"]);
            return new PluginStateMergeResult(
                PluginStateMergeOutcome.Conflict,
                null,
                method,
                evidence,
                [new PluginStateMergeIssue(
                    NonParametricChange,
                    "Both sides expose the same parameters but different non-parameter plugin state.")],
                []);
        }

        // 6. No interpretable structure on both sides: explicit opaque conflict.
        issues.Add(new PluginStateMergeIssue(
            OpaqueUninspectable,
            BuildOpaqueMessage(baseBlob, oursBlob, theirsBlob, baseAnalysis, oursAnalysis, theirsAnalysis)));
        var fallbackEvidence = new PluginStateMergeEvidence(
            "opaque",
            ChunksBaseToOurs: chunksOurs,
            ChunksBaseToTheirs: chunksTheirs,
            Notes: CopyNotes(notes));
        return new PluginStateMergeResult(
            PluginStateMergeOutcome.Conflict,
            null,
            null,
            fallbackEvidence,
            issues,
            []);
    }

    private static PluginStateMergeResult? TryCodecMerge(
        byte[]? baseBlob,
        byte[]? oursBlob,
        byte[]? theirsBlob,
        PluginStateAnalysis baseAnalysis,
        PluginStateAnalysis oursAnalysis,
        PluginStateAnalysis theirsAnalysis,
        List<PluginStateMergeIssue> issues,
        List<string> notes)
    {
        var codec = baseAnalysis.Codec!;
        var method = codec.Method;
        var baseSnapshot = baseAnalysis.Snapshot!;
        var oursSnapshot = oursAnalysis.Snapshot!;
        var theirsSnapshot = theirsAnalysis.Snapshot!;
        var oursDeltas = PluginStateDiffer.DiffSnapshots(baseSnapshot, oursSnapshot);
        var theirsDeltas = PluginStateDiffer.DiffSnapshots(baseSnapshot, theirsSnapshot);
        var baseToOurs = PluginStateDiffer.SummarizeParameters(method, oursDeltas);
        var baseToTheirs = PluginStateDiffer.SummarizeParameters(method, theirsDeltas);
        var parameterMerge = PluginCodecEditMerger.Merge(baseSnapshot, oursSnapshot, theirsSnapshot);
        if (parameterMerge.HasConflicts)
        {
            var conflictEvidence = new PluginStateMergeEvidence(
                method,
                baseToOurs,
                baseToTheirs,
                Notes: CopyNotes(notes));
            return new PluginStateMergeResult(
                PluginStateMergeOutcome.Conflict,
                null,
                method,
                conflictEvidence,
                [new PluginStateMergeIssue(
                    ParameterConflict,
                    $"Both sides changed parameter(s) differently: {string.Join(", ", parameterMerge.ConflictingParameterIds)}.",
                    parameterMerge.ConflictingParameterIds)],
                parameterMerge.Decisions);
        }

        var oursResidual = oursDeltas.Count == 0 && !PluginStateBytes.Equal(baseBlob, oursBlob);
        var theirsResidual = theirsDeltas.Count == 0 && !PluginStateBytes.Equal(baseBlob, theirsBlob);
        if (oursResidual && theirsResidual && !PluginStateBytes.Equal(oursBlob, theirsBlob))
        {
            var residualEvidence = new PluginStateMergeEvidence(
                method,
                baseToOurs,
                baseToTheirs,
                ResidualChanged: true,
                Notes: ["both sides changed non-parameter state differently"]);
            return new PluginStateMergeResult(
                PluginStateMergeOutcome.Conflict,
                null,
                method,
                residualEvidence,
                [new PluginStateMergeIssue(
                    ResidualWouldBeLost,
                    "Both sides changed non-parameter plugin state differently; no resynthesis is available.")],
                parameterMerge.Decisions);
        }

        var donor = oursResidual ? DonorSide.Ours : theirsResidual ? DonorSide.Theirs : (DonorSide?)null;
        var targetAnalysis = donor == DonorSide.Ours
            ? oursAnalysis
            : donor == DonorSide.Theirs ? theirsAnalysis : baseAnalysis;
        var targetEnvelope = targetAnalysis.Envelope;
        byte[]? mergedBlob = null;
        var failure = (string?)null;
        if (parameterMerge.Edits.Count == 0)
        {
            var donorSnapshot = donor == DonorSide.Ours
                ? oursSnapshot
                : donor == DonorSide.Theirs ? theirsSnapshot : baseSnapshot;
            if (ParameterSnapshotComparer.Matches(donorSnapshot, parameterMerge.MergedParameters))
            {
                mergedBlob = donor == DonorSide.Ours
                    ? oursBlob
                    : donor == DonorSide.Theirs ? theirsBlob : baseBlob;
            }
            else
            {
                failure = "the residual donor snapshot does not match the merged parameters";
            }
        }
        else if (codec.TryApply(targetEnvelope.Payload, parameterMerge.Edits, out var mergedPayload, out var applyReason)
            && mergedPayload is not null)
        {
            if (codec.TryDecode(mergedPayload, out var mergedSnapshot, out var decodeReason)
                && mergedSnapshot is not null
                && ParameterSnapshotComparer.Matches(mergedSnapshot, parameterMerge.MergedParameters))
            {
                mergedBlob = EnvelopeSniffer.Rewrap(targetEnvelope, mergedPayload);
            }
            else
            {
                failure = decodeReason ?? "the re-decoded merged payload does not match the merged parameters";
            }
        }
        else
        {
            failure = applyReason;
        }

        if (mergedBlob is not null)
        {
            var mergedEvidence = new PluginStateMergeEvidence(
                method,
                baseToOurs,
                baseToTheirs,
                ReloadVerified: true,
                ResidualChanged: oursResidual || theirsResidual,
                NonParameterDonor: donor,
                MergedHash: ContentHash.Of(mergedBlob),
                Notes: CopyNotes(notes));
            return new PluginStateMergeResult(
                PluginStateMergeOutcome.MergedByCodec,
                mergedBlob,
                method,
                mergedEvidence,
                [],
                parameterMerge.Decisions);
        }

        issues.Add(new PluginStateMergeIssue(
            CodecRoundtripUnsafe,
            $"Text codec merge failed: {failure ?? "unknown reason"}."));
        notes.Add("codec merge failed: " + failure);
        return null;
    }

    private static PluginStateMergeResult Single(PluginStateMergeOutcome outcome, byte[]? mergedBlob, string note)
    {
        var evidence = new PluginStateMergeEvidence(
            "bytes",
            MergedHash: mergedBlob is null ? null : ContentHash.Of(mergedBlob),
            Notes: [note]);
        return new PluginStateMergeResult(outcome, mergedBlob, null, evidence, [], []);
    }

    private static bool VerifyChunks(Vst3PresetContainer expected, byte[] bytes)
    {
        if (!Vst3PresetContainer.TryParse(bytes, out var reparsed, out _) || reparsed is null)
        {
            return false;
        }

        if (reparsed.Chunks.Count != expected.Chunks.Count)
        {
            return false;
        }

        for (var index = 0; index < expected.Chunks.Count; index++)
        {
            var want = expected.Chunks[index];
            var got = reparsed.Chunks[index];
            if (!string.Equals(want.Id, got.Id, StringComparison.Ordinal)
                || !want.Data.AsSpan().SequenceEqual(got.Data))
            {
                return false;
            }
        }

        return true;
    }

    private static IReadOnlyList<string>? CopyNotes(List<string> notes)
    {
        return notes.Count == 0 ? null : [.. notes];
    }

    private static string BuildOpaqueMessage(
        byte[]? baseBlob,
        byte[]? oursBlob,
        byte[]? theirsBlob,
        PluginStateAnalysis? baseAnalysis,
        PluginStateAnalysis? oursAnalysis,
        PluginStateAnalysis? theirsAnalysis)
    {
        return "Plugin state has no interpretable structure ("
            + DescribeSide("base", baseBlob, baseAnalysis) + ", "
            + DescribeSide("ours", oursBlob, oursAnalysis) + ", "
            + DescribeSide("theirs", theirsBlob, theirsAnalysis) + ").";
    }

    private static string DescribeSide(string side, byte[]? blob, PluginStateAnalysis? analysis)
    {
        if (blob is null)
        {
            return side + "=absent";
        }

        if (analysis is null)
        {
            return side + "=unreadable";
        }

        var chain = analysis.Envelope.Layers.Count == 0 ? "raw" : analysis.Envelope.EncodingChain;
        return side + "=" + chain + ">" + analysis.Envelope.Kind.ToString().ToLowerInvariant();
    }
}
