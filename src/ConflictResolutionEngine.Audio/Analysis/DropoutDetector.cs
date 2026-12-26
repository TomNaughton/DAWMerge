using ConflictResolutionEngine.Audio.Wav;

namespace ConflictResolutionEngine.Audio.Analysis;

/// <summary>Options for <see cref="DropoutDetector.Find"/>.</summary>
public sealed record DropoutOptions
{
    public double FrameMilliseconds { get; init; } = 10.0;

    public double MinimumDurationMilliseconds { get; init; } = 50.0;

    /// <summary>Reference frames below this RMS are ignored (fades and silence are not dropouts).</summary>
    public double ReferenceFloorDbfs { get; init; } = -45.0;

    /// <summary>How far the candidate must fall below the reference to count as a dropout.</summary>
    public double DropDb { get; init; } = 40.0;
}

/// <summary>A window where the candidate lost signal that the reference still has.</summary>
public sealed record DropoutWindow(long StartFrame, long EndFrame, double ReferenceRmsDbfs, double CandidateRmsDbfs);

/// <summary>
/// Finds dropout windows: runs of 10 ms frames where the reference is above −45 dBFS and the
/// candidate is at least 40 dB below it, merged and kept when they last at least 50 ms.
/// </summary>
public static class DropoutDetector
{
    public static IReadOnlyList<DropoutWindow> Find(AudioBuffer reference, AudioBuffer candidate, DropoutOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(reference);
        ArgumentNullException.ThrowIfNull(candidate);
        options ??= new DropoutOptions();

        if (reference.SampleRate != candidate.SampleRate || reference.Channels != candidate.Channels)
        {
            return [];
        }

        var frameSize = (int)Math.Round(reference.SampleRate * options.FrameMilliseconds / 1000.0);
        var frameCount = Math.Min(reference.FrameCount, candidate.FrameCount);
        if (frameSize <= 0 || frameCount < frameSize)
        {
            return [];
        }

        var minimumFrames = Math.Max(
            1,
            (int)Math.Ceiling(options.MinimumDurationMilliseconds / Math.Max(options.FrameMilliseconds, 1e-9)));
        var frames = (int)(frameCount / frameSize);
        var referenceMono = reference.MonoDownmix();
        var candidateMono = candidate.MonoDownmix();
        var referencePower = new double[frames];
        var candidatePower = new double[frames];

        for (var frame = 0; frame < frames; frame++)
        {
            var referenceSum = 0.0;
            var candidateSum = 0.0;
            var offset = frame * frameSize;
            for (var i = 0; i < frameSize; i++)
            {
                var r = referenceMono[offset + i];
                var c = candidateMono[offset + i];
                referenceSum += r * r;
                candidateSum += c * c;
            }

            referencePower[frame] = referenceSum / frameSize;
            candidatePower[frame] = candidateSum / frameSize;
        }

        var windows = new List<DropoutWindow>();
        var runStart = -1;
        for (var frame = 0; frame <= frames; frame++)
        {
            var isDropout = false;
            if (frame < frames)
            {
                var referenceDb = Db.FromAmplitude(Math.Sqrt(referencePower[frame]));
                var candidateDb = Db.FromAmplitude(Math.Sqrt(candidatePower[frame]));
                isDropout = referenceDb >= options.ReferenceFloorDbfs
                    && candidateDb <= referenceDb - options.DropDb;
            }

            if (isDropout)
            {
                if (runStart < 0)
                {
                    runStart = frame;
                }

                continue;
            }

            if (runStart >= 0)
            {
                var runLength = frame - runStart;
                if (runLength >= minimumFrames)
                {
                    var referenceSum = 0.0;
                    var candidateSum = 0.0;
                    for (var i = runStart; i < frame; i++)
                    {
                        referenceSum += referencePower[i];
                        candidateSum += candidatePower[i];
                    }

                    windows.Add(new DropoutWindow(
                        (long)runStart * frameSize,
                        (long)frame * frameSize,
                        Db.FromAmplitude(Math.Sqrt(referenceSum / runLength)),
                        Db.FromAmplitude(Math.Sqrt(candidateSum / runLength))));
                }

                runStart = -1;
            }
        }

        return windows;
    }
}
