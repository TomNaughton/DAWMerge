using ConflictResolutionEngine.Audio.Wav;

namespace ConflictResolutionEngine.Audio.Analysis;

/// <summary>
/// The best integer-sample lag found between two buffers. <see cref="LagFrames"/> is positive when
/// the candidate is late relative to the reference, i.e. <c>candidate[n + LagFrames]</c> lines up
/// with <c>reference[n]</c>. <see cref="Correlation"/> is the normalised correlation magnitude after
/// the polarity choice in <see cref="PolarityInverted"/>.
/// </summary>
public sealed record AlignmentEstimate(int LagFrames, double Correlation, bool PolarityInverted);

/// <summary>
/// Finds the integer-sample lag (and polarity) that best aligns a candidate to a reference.
/// A coarse FFT cross-correlation on ×16 box-decimated mono downmixes proposes a lag, which is then
/// refined at full rate with a normalised correlation search. Integer lags only — sub-sample delay
/// is out of scope for v1.
/// </summary>
public static class SignalAligner
{
    private const int DecimationFactor = 16;
    private const int RefineRadiusFrames = 32;
    private const int MinimumDecimatedLength = 64;

    public static AlignmentEstimate FindLag(AudioBuffer reference, AudioBuffer candidate, int maxLagFrames)
    {
        ArgumentNullException.ThrowIfNull(reference);
        ArgumentNullException.ThrowIfNull(candidate);
        ArgumentOutOfRangeException.ThrowIfNegative(maxLagFrames);

        var referenceMono = reference.MonoDownmix();
        var candidateMono = candidate.MonoDownmix();
        if (referenceMono.Length == 0 || candidateMono.Length == 0)
        {
            return new AlignmentEstimate(0, 0.0, false);
        }

        var maxLag = Math.Min(maxLagFrames, Math.Max(referenceMono.Length, candidateMono.Length));
        var canDecimate = maxLag >= DecimationFactor * 4
            && referenceMono.Length / DecimationFactor >= MinimumDecimatedLength
            && candidateMono.Length / DecimationFactor >= MinimumDecimatedLength;

        var coarseLag = 0;
        if (canDecimate)
        {
            coarseLag = CoarseLag(referenceMono, candidateMono, maxLag);
        }

        var radius = canDecimate ? RefineRadiusFrames : maxLag;
        var lowestLag = Math.Max(-maxLag, coarseLag - radius);
        var highestLag = Math.Min(maxLag, coarseLag + radius);

        var bestLag = 0;
        var bestMagnitude = -1.0;
        var bestSigned = 0.0;
        for (var lag = lowestLag; lag <= highestLag; lag++)
        {
            var correlation = NormalizedCorrelation(referenceMono, candidateMono, lag);
            var magnitude = Math.Abs(correlation);
            if (magnitude > bestMagnitude)
            {
                bestMagnitude = magnitude;
                bestSigned = correlation;
                bestLag = lag;
            }
        }

        return new AlignmentEstimate(bestLag, Math.Abs(bestSigned), bestSigned < 0.0);
    }

    /// <summary>Normalised correlation of <paramref name="reference"/> against a lagged candidate.</summary>
    internal static double NormalizedCorrelation(float[] reference, float[] candidate, int lag)
    {
        var start = Math.Max(0, -lag);
        var end = Math.Min(reference.Length, candidate.Length - lag);
        if (end <= start)
        {
            return 0.0;
        }

        var sum = 0.0;
        var referenceEnergy = 0.0;
        var candidateEnergy = 0.0;
        for (var n = start; n < end; n++)
        {
            var r = reference[n];
            var c = candidate[n + lag];
            sum += r * c;
            referenceEnergy += r * r;
            candidateEnergy += c * c;
        }

        var denominator = Math.Sqrt(referenceEnergy * candidateEnergy);
        return denominator <= 0.0 ? 0.0 : sum / denominator;
    }

    private static int CoarseLag(float[] reference, float[] candidate, int maxLag)
    {
        var referenceCoarse = BoxDecimate(reference, DecimationFactor);
        var candidateCoarse = BoxDecimate(candidate, DecimationFactor);

        // result[k] = Σ candidate[n] · reference[n − k]: a peak at k means the candidate is late by k.
        var correlation = Fft.RealCrossCorrelation(candidateCoarse, referenceCoarse);
        var searchLimit = Math.Min((maxLag / DecimationFactor) + 1, (correlation.Length / 2) - 1);
        var bestLag = 0;
        var bestMagnitude = -1.0;
        for (var lag = -searchLimit; lag <= searchLimit; lag++)
        {
            var index = lag >= 0 ? lag : correlation.Length + lag;
            var magnitude = Math.Abs(correlation[index]);
            if (magnitude > bestMagnitude)
            {
                bestMagnitude = magnitude;
                bestLag = lag;
            }
        }

        return bestLag * DecimationFactor;
    }

    private static float[] BoxDecimate(float[] samples, int factor)
    {
        var length = samples.Length / factor;
        var result = new float[length];
        for (var i = 0; i < length; i++)
        {
            var sum = 0.0;
            var offset = i * factor;
            for (var j = 0; j < factor; j++)
            {
                sum += samples[offset + j];
            }

            result[i] = (float)(sum / factor);
        }

        return result;
    }
}
