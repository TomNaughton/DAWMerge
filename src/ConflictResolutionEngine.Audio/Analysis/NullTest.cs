using ConflictResolutionEngine.Audio.Wav;

namespace ConflictResolutionEngine.Audio.Analysis;

/// <summary>Options for <see cref="NullTest.Analyze"/>.</summary>
public sealed record NullTestOptions
{
    /// <summary>Largest lag searched, in seconds (default one second).</summary>
    public double MaxLagSeconds { get; init; } = 1.0;

    /// <summary>Fits a least-squares gain before subtracting; when off the residual uses unity gain.</summary>
    public bool GainMatch { get; init; } = true;

    /// <summary>Allows a polarity-inverted match; when off an inverted candidate is subtracted as-is.</summary>
    public bool PolarityMatch { get; init; } = true;

    /// <summary>
    /// Zero-pads the shorter buffer instead of reporting a length mismatch. Off by default: v1
    /// treats different lengths as incomparable unless a caller explicitly opts in.
    /// </summary>
    public bool PadShorter { get; init; }
}

/// <summary>The outcome of a null test (a reference minus an aligned candidate).</summary>
public sealed record NullTestResult
{
    /// <summary>True when the buffers cannot be compared (layout, length or overlap mismatch).</summary>
    public bool IsIncomparable { get; init; }

    /// <summary>Machine-readable reason for <see cref="IsIncomparable"/>.</summary>
    public string? IncomparableReason { get; init; }

    /// <summary>True when both buffers are whole reads of the same payload (no arithmetic needed).</summary>
    public bool IsBitIdentical { get; init; }

    /// <summary>Lag applied to the candidate, positive when the candidate is late.</summary>
    public int LagFrames { get; init; }

    public bool PolarityInverted { get; init; }

    /// <summary>Gain in dB applied to the candidate to match the reference (negative = attenuate).</summary>
    public double GainDb { get; init; }

    public double ResidualRmsDbfs { get; init; }

    public double ResidualPeakDbfs { get; init; }

    public double SnrDb { get; init; }

    public double Correlation { get; init; }

    public long ComparedFrames { get; init; }
}

/// <summary>
/// NULL TEST: aligns a candidate to a reference (lag and polarity, optional least-squares gain) and
/// measures what is left over. The residual is the only evidence a caller may use to claim two
/// renders sound the same.
/// </summary>
public static class NullTest
{
    public static NullTestResult Analyze(AudioBuffer reference, AudioBuffer candidate, NullTestOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(reference);
        ArgumentNullException.ThrowIfNull(candidate);
        options ??= new NullTestOptions();

        if (reference.SampleRate != candidate.SampleRate || reference.Channels != candidate.Channels)
        {
            return Incomparable("layout-mismatch");
        }

        if (reference.IsBitIdenticalTo(candidate))
        {
            return new NullTestResult
            {
                IsBitIdentical = true,
                ResidualRmsDbfs = double.NegativeInfinity,
                ResidualPeakDbfs = double.NegativeInfinity,
                SnrDb = double.PositiveInfinity,
                Correlation = 1.0,
                ComparedFrames = reference.FrameCount,
            };
        }

        var referenceBuffer = reference;
        var candidateBuffer = candidate;
        if (reference.FrameCount != candidate.FrameCount)
        {
            if (!options.PadShorter)
            {
                return Incomparable("length-mismatch");
            }

            var length = Math.Max(reference.FrameCount, candidate.FrameCount);
            referenceBuffer = PadTo(reference, length);
            candidateBuffer = PadTo(candidate, length);
        }

        var maxLagFrames = (int)Math.Round(options.MaxLagSeconds * referenceBuffer.SampleRate);
        var estimate = SignalAligner.FindLag(referenceBuffer, candidateBuffer, maxLagFrames);
        var inverted = options.PolarityMatch && estimate.PolarityInverted;
        var sign = inverted ? -1.0 : 1.0;

        var lag = estimate.LagFrames;
        var start = Math.Max(0, -lag);
        var end = Math.Min(referenceBuffer.FrameCount, candidateBuffer.FrameCount - lag);
        var frames = end - start;
        if (frames <= 0)
        {
            return Incomparable("no-overlap");
        }

        var channels = referenceBuffer.Channels;
        var referenceSamples = referenceBuffer.Interleaved;
        var candidateSamples = candidateBuffer.Interleaved;

        var dot = 0.0;
        var candidateEnergy = 0.0;
        var referenceEnergy = 0.0;
        for (long frame = start; frame < end; frame++)
        {
            var referenceOffset = frame * channels;
            var candidateOffset = (frame + lag) * channels;
            for (var channel = 0; channel < channels; channel++)
            {
                var r = referenceSamples[referenceOffset + channel];
                var c = sign * candidateSamples[candidateOffset + channel];
                dot += r * c;
                candidateEnergy += c * c;
                referenceEnergy += r * r;
            }
        }

        var gain = options.GainMatch && candidateEnergy > 0.0 ? dot / candidateEnergy : 1.0;

        var residualEnergy = 0.0;
        var residualPeak = 0.0;
        for (long frame = start; frame < end; frame++)
        {
            var referenceOffset = frame * channels;
            var candidateOffset = (frame + lag) * channels;
            for (var channel = 0; channel < channels; channel++)
            {
                var r = referenceSamples[referenceOffset + channel];
                var c = sign * candidateSamples[candidateOffset + channel];
                var residual = r - (gain * c);
                residualEnergy += residual * residual;
                var magnitude = Math.Abs(residual);
                if (magnitude > residualPeak)
                {
                    residualPeak = magnitude;
                }
            }
        }

        var sampleCount = frames * channels;
        var residualRms = Math.Sqrt(residualEnergy / sampleCount);
        var referenceRms = Math.Sqrt(referenceEnergy / sampleCount);
        var residualRmsDb = Db.FromAmplitude(residualRms);

        return new NullTestResult
        {
            LagFrames = lag,
            PolarityInverted = inverted,
            GainDb = Db.FromAmplitude(Math.Abs(gain)),
            ResidualRmsDbfs = residualRmsDb,
            ResidualPeakDbfs = Db.FromAmplitude(residualPeak),
            SnrDb = residualRms <= 0.0
                ? double.PositiveInfinity
                : Db.FromAmplitude(referenceRms) - residualRmsDb,
            Correlation = estimate.Correlation,
            ComparedFrames = frames,
        };
    }

    private static NullTestResult Incomparable(string reason)
    {
        return new NullTestResult { IsIncomparable = true, IncomparableReason = reason };
    }

    private static AudioBuffer PadTo(AudioBuffer buffer, long frameCount)
    {
        var samples = new float[frameCount * buffer.Channels];
        Array.Copy(buffer.Interleaved, samples, buffer.FrameCount * buffer.Channels);
        return new AudioBuffer(buffer.SampleRate, buffer.Channels, samples, frameCount);
    }
}
