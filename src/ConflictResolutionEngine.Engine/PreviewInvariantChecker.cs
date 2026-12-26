using ConflictResolutionEngine.Audio.Render;
using ConflictResolutionEngine.Audio.Wav;
using ConflictResolutionEngine.Core.Abstractions;
using ConflictResolutionEngine.Core.Config;
using ConflictResolutionEngine.Core.Merge;
using ConflictResolutionEngine.Core.Model;

namespace ConflictResolutionEngine.Engine;

/// <summary>Inputs of the preview invariant check: both timelines, the merge plan and the media.</summary>
public sealed record PreviewInvariantRequest(
    MergeResult Result,
    TimelineProjection Ours,
    TimelineProjection Merged,
    TimelineProjection? Theirs,
    IMediaResolver OursMedia,
    IMediaResolver MergedMedia,
    AudioConfig? Config = null);

/// <summary>
/// Catches merge-planning bugs with the deterministic preview renderer. The auto-merged structural
/// operations (tracks, clips and notes added, removed, moved or reordered) are grouped per
/// affected track, then: untouched tracks must render identically on the ours and merged
/// timelines; affected tracks must differ exactly as expected — a track without previewable audio
/// stays identical, an audio track must change, an added donor clip must land at its new position
/// within the null-test tolerance of <c>ours + donor clip</c>; and the merged clip set of every
/// affected track must equal the expected operations (no duplicate ids, no missing ids, expected
/// count). Every finding is a warning (<c>collateral-change</c>), never a failure: preview renders
/// are approximate and only catch merge-planning bugs early.
/// </summary>
public static class PreviewInvariantChecker
{
    public static IReadOnlyList<VerificationFinding> Check(PreviewInvariantRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var config = request.Config ?? AudioConfig.Default;
        var findings = new List<VerificationFinding>();
        if (!config.PreviewEnabled || !config.EnablePreviewInvariants)
        {
            return findings;
        }

        var unsupported = request.Ours.PreviewUnsupportedReason ?? request.Merged.PreviewUnsupportedReason;
        if (unsupported is not null)
        {
            findings.Add(new VerificationFinding(
                VerificationFindingCodes.PreviewUnsupported,
                $"Preview invariants were skipped: the timeline projection reports '{unsupported}'.",
                VerificationSeverity.Warning));
            return findings;
        }

        var affected = CollectAffectedTracks(request);
        if (affected.Count == 0)
        {
            return findings;
        }

        foreach (var pair in affected.OrderBy(static entry => entry.Key.ToString(), StringComparer.Ordinal))
        {
            CheckAffectedTrack(request, pair.Key, pair.Value, config, findings);
        }

        foreach (var oursTrack in request.Ours.Tracks.OrderBy(static track => track.Id.ToString(), StringComparer.Ordinal))
        {
            if (affected.ContainsKey(oursTrack.Id))
            {
                continue;
            }

            var mergedTrack = FindTrack(request.Merged, oursTrack.Id);
            if (mergedTrack is null)
            {
                findings.Add(Collateral(oursTrack.Id, $"Untouched track '{oursTrack.Name}' is missing from the merged timeline."));
                continue;
            }

            var oursBuffer = RenderTrack(oursTrack, request.OursMedia, config.SampleRate);
            var mergedBuffer = RenderTrack(mergedTrack, request.MergedMedia, config.SampleRate);
            if (!SameSamples(oursBuffer, mergedBuffer))
            {
                findings.Add(Collateral(
                    oursTrack.Id,
                    $"Untouched track '{oursTrack.Name}' renders differently after the merge (residual {ResidualRmsDbfs(oursBuffer, mergedBuffer):0.0} dBFS)."));
            }
        }

        return findings;
    }

    private static void CheckAffectedTrack(
        PreviewInvariantRequest request,
        EntityId trackId,
        TrackOperations operations,
        AudioConfig config,
        List<VerificationFinding> findings)
    {
        var oursTrack = FindTrack(request.Ours, trackId);
        var mergedTrack = FindTrack(request.Merged, trackId);
        if (oursTrack is null && mergedTrack is null)
        {
            return;
        }

        if (mergedTrack is not null)
        {
            CheckClipSet(request, trackId, operations, oursTrack, mergedTrack, findings);
        }

        var oursBuffer = RenderTrack(oursTrack, request.OursMedia, config.SampleRate);
        var mergedBuffer = RenderTrack(mergedTrack, request.MergedMedia, config.SampleRate);
        var addedAudio = operations.AddedClips.Any(
            add => FindTimelineClip(request.Merged, add.Entity) is { Kind: TimelineContentKind.Audio, IsPreviewSupported: true });
        var audioAffecting = addedAudio || HasPreviewAudio(oursTrack) || HasPreviewAudio(mergedTrack);
        if (!audioAffecting)
        {
            if (!SameSamples(oursBuffer, mergedBuffer))
            {
                findings.Add(Collateral(
                    trackId,
                    $"Track '{NameOf(oursTrack, mergedTrack, trackId)}' has no previewable audio content but renders differently after the merge."));
            }

            return;
        }

        if (SameSamples(oursBuffer, mergedBuffer))
        {
            findings.Add(Collateral(
                trackId,
                $"Track '{NameOf(oursTrack, mergedTrack, trackId)}' was changed by the merge plan but renders identically to ours."));
            return;
        }

        if (oursTrack is null || mergedTrack is null || !SameMixer(oursTrack, mergedTrack) || oursTrack.Volume != 1.0 || oursTrack.Pan != 0.0)
        {
            return;
        }

        foreach (var add in operations.AddedClips)
        {
            CheckAddedClip(request, trackId, add, oursBuffer, mergedBuffer, config, findings);
        }
    }

    private static void CheckAddedClip(
        PreviewInvariantRequest request,
        EntityId trackId,
        AddEntityOperation add,
        AudioBuffer oursBuffer,
        AudioBuffer mergedBuffer,
        AudioConfig config,
        List<VerificationFinding> findings)
    {
        var mergedClip = FindTimelineClip(request.Merged, add.Entity);
        if (mergedClip is null || mergedClip.Kind != TimelineContentKind.Audio || !mergedClip.IsPreviewSupported)
        {
            return;
        }

        var donorTimeline = add.Donor == DonorSide.Theirs ? request.Theirs : request.Ours;
        if (donorTimeline is null)
        {
            return;
        }

        var donorClip = FindTimelineClip(donorTimeline, add.Snapshot.Entity.Id);
        if (donorClip is null)
        {
            return;
        }

        // The donor is expected at the position the merge chose for it.
        var placed = donorClip with
        {
            Id = mergedClip.Id,
            TrackId = trackId,
            StartSeconds = mergedClip.StartSeconds,
        };
        var contribution = RenderTrack(
            new TimelineTrack(trackId, "donor", [placed], [], Volume: 1.0, Pan: 0.0, Mute: false, Solo: false),
            request.MergedMedia,
            config.SampleRate);
        var expected = Sum(oursBuffer, contribution);
        var residual = ResidualRmsDbfs(expected, mergedBuffer);
        if (residual > config.NullTestThresholdDb)
        {
            findings.Add(Collateral(
                trackId,
                $"Added donor clip '{mergedClip.Name ?? mergedClip.Id.ToString()}' does not match the donor preview at its new position (residual {residual:0.0} dBFS)."));
        }
    }

    private static void CheckClipSet(
        PreviewInvariantRequest request,
        EntityId trackId,
        TrackOperations operations,
        TimelineTrack? oursTrack,
        TimelineTrack mergedTrack,
        List<VerificationFinding> findings)
    {
        var mergedIds = mergedTrack.Clips.Select(static clip => clip.Id).ToList();
        if (mergedIds.Count != mergedIds.Distinct().Count())
        {
            findings.Add(Collateral(trackId, $"Track '{mergedTrack.Name}' carries duplicate clip ids after the merge."));
            return;
        }

        if (oursTrack is null)
        {
            return;
        }

        foreach (var clip in oursTrack.Clips)
        {
            if (!operations.RemovedClipIds.Contains(clip.Id) && !mergedIds.Contains(clip.Id))
            {
                findings.Add(Collateral(
                    trackId,
                    $"Clip '{clip.Name ?? clip.Id.ToString()}' is missing from the merged track '{mergedTrack.Name}'."));
                return;
            }
        }

        var expectedCount = oursTrack.Clips.Count(clip => !operations.RemovedClipIds.Contains(clip.Id))
            + operations.AddedClips.Count;
        if (mergedIds.Count != expectedCount)
        {
            findings.Add(Collateral(
                trackId,
                $"Merged track '{mergedTrack.Name}' holds {mergedIds.Count} clip(s) but the plan expects {expectedCount}."));
        }
    }

    private static Dictionary<EntityId, TrackOperations> CollectAffectedTracks(PreviewInvariantRequest request)
    {
        var affected = new Dictionary<EntityId, TrackOperations>();
        var merged = request.Result.Merged;
        var ours = request.Result.Ours;
        foreach (var operation in request.Result.Operations)
        {
            switch (operation)
            {
                case AddEntityOperation add:
                {
                    var trackId = add.Snapshot.Entity.Kind == EntityKind.Track
                        ? add.Entity
                        : TrackOf(merged, add.Parent);
                    if (trackId is null)
                    {
                        break;
                    }

                    var operations = Get(affected, trackId.Value);
                    if (add.Snapshot.Entity.Kind == EntityKind.Clip)
                    {
                        operations.AddedClips.Add(add);
                    }

                    break;
                }

                case RemoveEntityOperation remove:
                {
                    var trackId = TrackOf(ours, remove.Entity) ?? TrackOf(merged, remove.Entity);
                    if (trackId is null)
                    {
                        break;
                    }

                    var operations = Get(affected, trackId.Value);
                    if (ours.TryGetEntity(remove.Entity, out var removed) && removed?.Kind == EntityKind.Clip)
                    {
                        operations.RemovedClipIds.Add(remove.Entity);
                    }

                    break;
                }

                case MoveEntityOperation move:
                {
                    var first = TrackOf(merged, move.Entity);
                    if (first is not null)
                    {
                        Get(affected, first.Value);
                    }

                    var second = TrackOf(merged, move.NewParent);
                    if (second is not null)
                    {
                        Get(affected, second.Value);
                    }

                    break;
                }

                case ReorderOperation reorder:
                {
                    var trackId = TrackOf(merged, reorder.Parent);
                    if (trackId is not null)
                    {
                        Get(affected, trackId.Value);
                    }

                    break;
                }

                case SetFieldOperation set when string.Equals(set.Field, "clip.start", StringComparison.Ordinal):
                {
                    var trackId = TrackOf(merged, set.Entity) ?? TrackOf(ours, set.Entity);
                    if (trackId is not null)
                    {
                        Get(affected, trackId.Value);
                    }

                    break;
                }

                default:
                    break;
            }
        }

        return affected;
    }

    private static TrackOperations Get(Dictionary<EntityId, TrackOperations> affected, EntityId trackId)
    {
        if (!affected.TryGetValue(trackId, out var operations))
        {
            operations = new TrackOperations();
            affected.Add(trackId, operations);
        }

        return operations;
    }

    private static EntityId? TrackOf(ProjectGraph graph, EntityId entity)
    {
        if (entity.IsNone || !graph.TryGetEntity(entity, out var self) || self is null)
        {
            return null;
        }

        if (self.Kind == EntityKind.Track)
        {
            return entity;
        }

        foreach (var segment in graph.PathOf(entity).Segments)
        {
            if (segment.Kind == EntityKind.Track)
            {
                return segment;
            }
        }

        return null;
    }

    private static TimelineTrack? FindTrack(TimelineProjection timeline, EntityId trackId)
    {
        return timeline.Tracks.FirstOrDefault(track => track.Id == trackId);
    }

    private static TimelineClip? FindTimelineClip(TimelineProjection timeline, EntityId clipId)
    {
        foreach (var track in timeline.Tracks)
        {
            foreach (var clip in track.Clips)
            {
                if (clip.Id == clipId)
                {
                    return clip;
                }
            }
        }

        return null;
    }

    private static bool HasPreviewAudio(TimelineTrack? track)
    {
        return track is not null
            && track.Clips.Any(static clip => clip.Kind == TimelineContentKind.Audio && clip.IsPreviewSupported);
    }

    private static bool SameMixer(TimelineTrack left, TimelineTrack right)
    {
        return left.Volume.Equals(right.Volume)
            && left.Pan.Equals(right.Pan)
            && left.Mute == right.Mute
            && left.Solo == right.Solo
            && left.Name == right.Name;
    }

    private static string NameOf(TimelineTrack? ours, TimelineTrack? merged, EntityId trackId)
    {
        var name = ours?.Name ?? merged?.Name;
        return string.IsNullOrEmpty(name) ? trackId.ToString() : name;
    }

    private static AudioBuffer RenderTrack(TimelineTrack? track, IMediaResolver media, int sampleRate)
    {
        if (track is null)
        {
            return AudioBuffer.Silence(sampleRate, TimelineMixer.OutputChannels, 0);
        }

        var length = 0.0;
        foreach (var clip in track.Clips)
        {
            length = Math.Max(length, clip.StartSeconds + clip.LengthSeconds);
        }

        var projection = new TimelineProjection([track], length);
        return PreviewRenderer.Render(
            projection,
            media,
            new RenderOptions { SampleRate = sampleRate },
            CancellationToken.None).Buffer;
    }

    private static bool SameSamples(AudioBuffer left, AudioBuffer right)
    {
        if (left.SampleRate != right.SampleRate || left.Channels != right.Channels || left.FrameCount != right.FrameCount)
        {
            return false;
        }

        var count = left.FrameCount * left.Channels;
        for (long index = 0; index < count; index++)
        {
            if (left.Interleaved[index] != right.Interleaved[index])
            {
                return false;
            }
        }

        return true;
    }

    private static AudioBuffer Sum(AudioBuffer left, AudioBuffer right)
    {
        var frames = Math.Max(left.FrameCount, right.FrameCount);
        var channels = left.Channels;
        var samples = new float[frames * channels];
        for (long frame = 0; frame < frames; frame++)
        {
            for (var channel = 0; channel < channels; channel++)
            {
                var value = 0.0f;
                if (frame < left.FrameCount)
                {
                    value += left.Interleaved[(frame * channels) + channel];
                }

                if (frame < right.FrameCount && right.Channels == channels)
                {
                    value += right.Interleaved[(frame * channels) + channel];
                }

                samples[(frame * channels) + channel] = value;
            }
        }

        return new AudioBuffer(left.SampleRate, channels, samples, frames);
    }

    private static double ResidualRmsDbfs(AudioBuffer expected, AudioBuffer actual)
    {
        if (expected.SampleRate != actual.SampleRate || expected.Channels != actual.Channels)
        {
            return double.PositiveInfinity;
        }

        var frames = Math.Max(expected.FrameCount, actual.FrameCount);
        var channels = expected.Channels;
        var sum = 0.0;
        long count = 0;
        for (long frame = 0; frame < frames; frame++)
        {
            for (var channel = 0; channel < channels; channel++)
            {
                var left = frame < expected.FrameCount ? expected.Interleaved[(frame * channels) + channel] : 0.0f;
                var right = frame < actual.FrameCount ? actual.Interleaved[(frame * channels) + channel] : 0.0f;
                var difference = left - right;
                sum += difference * difference;
                count++;
            }
        }

        if (count == 0 || sum <= 0.0)
        {
            return double.NegativeInfinity;
        }

        return 20.0 * Math.Log10(Math.Sqrt(sum / count));
    }

    private static VerificationFinding Collateral(EntityId trackId, string message)
    {
        return new VerificationFinding(
            VerificationFindingCodes.CollateralChange,
            message,
            VerificationSeverity.Warning,
            ScopeId: null,
            Side: trackId.ToString());
    }

    private sealed class TrackOperations
    {
        public HashSet<EntityId> RemovedClipIds { get; } = [];

        public List<AddEntityOperation> AddedClips { get; } = [];
    }
}