using ConflictResolutionEngine.Audio.Wav;

namespace ConflictResolutionEngine.Audio.Analysis;

/// <summary>A run of consecutive clipped samples on one channel (<see cref="EndFrame"/> inclusive).</summary>
public sealed record ClippingRun(int Channel, long StartFrame, long EndFrame);

/// <summary>Clipping runs of both sides and which of them were introduced or removed.</summary>
public sealed record ClippingComparison
{
    public int ReferenceRuns { get; init; }

    public int CandidateRuns { get; init; }

    public int Introduced { get; init; }

    public int Removed { get; init; }

    public IReadOnlyList<ClippingRun> IntroducedRuns { get; init; } = [];

    public IReadOnlyList<ClippingRun> RemovedRuns { get; init; } = [];
}

/// <summary>
/// Clipping detector: a run is three or more consecutive samples at or above 0.99997 of full scale
/// on one channel. A candidate run overlapping a reference run on the same channel is not an
/// introduced clip.
/// </summary>
public static class ClippingDetector
{
    public const double ClipThreshold = 0.99997;
    public const int MinimumRunLength = 3;

    public static IReadOnlyList<ClippingRun> FindRuns(
        AudioBuffer buffer,
        double threshold = ClipThreshold,
        int minimumRunLength = MinimumRunLength)
    {
        ArgumentNullException.ThrowIfNull(buffer);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(minimumRunLength);

        var runs = new List<ClippingRun>();
        var channels = buffer.Channels;
        var samples = buffer.Interleaved;
        for (var channel = 0; channel < channels; channel++)
        {
            long runStart = -1;
            for (long frame = 0; frame <= buffer.FrameCount; frame++)
            {
                var clipped = frame < buffer.FrameCount && Math.Abs(samples[(frame * channels) + channel]) >= threshold;
                if (clipped)
                {
                    if (runStart < 0)
                    {
                        runStart = frame;
                    }

                    continue;
                }

                if (runStart >= 0)
                {
                    if (frame - runStart >= minimumRunLength)
                    {
                        runs.Add(new ClippingRun(channel, runStart, frame - 1));
                    }

                    runStart = -1;
                }
            }
        }

        return runs;
    }

    public static ClippingComparison Compare(
        AudioBuffer reference,
        AudioBuffer candidate,
        double threshold = ClipThreshold,
        int minimumRunLength = MinimumRunLength)
    {
        ArgumentNullException.ThrowIfNull(reference);
        ArgumentNullException.ThrowIfNull(candidate);
        var referenceRuns = FindRuns(reference, threshold, minimumRunLength);
        var candidateRuns = FindRuns(candidate, threshold, minimumRunLength);

        var introduced = new List<ClippingRun>();
        foreach (var run in candidateRuns)
        {
            if (!OverlapsAny(run, referenceRuns))
            {
                introduced.Add(run);
            }
        }

        var removed = new List<ClippingRun>();
        foreach (var run in referenceRuns)
        {
            if (!OverlapsAny(run, candidateRuns))
            {
                removed.Add(run);
            }
        }

        return new ClippingComparison
        {
            ReferenceRuns = referenceRuns.Count,
            CandidateRuns = candidateRuns.Count,
            Introduced = introduced.Count,
            Removed = removed.Count,
            IntroducedRuns = introduced,
            RemovedRuns = removed,
        };
    }

    private static bool OverlapsAny(ClippingRun run, IReadOnlyList<ClippingRun> others)
    {
        foreach (var other in others)
        {
            if (other.Channel == run.Channel && run.StartFrame <= other.EndFrame && other.StartFrame <= run.EndFrame)
            {
                return true;
            }
        }

        return false;
    }
}
