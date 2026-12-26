using ConflictResolutionEngine.Audio.Wav;

namespace ConflictResolutionEngine.Audio.Analysis;

/// <summary>Integrated gated loudness plus the maximum momentary and short-term values.</summary>
public sealed record LoudnessResult
{
    public double IntegratedLufs { get; init; }

    public double MomentaryMaxLufs { get; init; }

    public double ShortTermMaxLufs { get; init; }

    /// <summary>True when no block passed the −70 LUFS absolute gate (silence or too short).</summary>
    public bool GatedToSilence { get; init; }

    public IReadOnlyList<string> Warnings { get; init; } = [];
}

/// <summary>
/// ITU-R BS.1770-4 loudness. K-weighting is a +4 dB high shelf at 1681.974 Hz in series with a
/// 38.135 Hz high-pass (Q 0.5); gating uses 400 ms blocks with a 100 ms hop, an absolute gate at
/// −70 LUFS and a relative gate 10 LU below the ungated average. The −0.691 offset cancels the
/// +0.691 dB K-weighting gain at 997 Hz, so a 997 Hz mono sine at −20 dBFS RMS reads −20 LUFS.
/// </summary>
public static class LoudnessMeter
{
    private const double LoudnessOffset = -0.691;
    private const double AbsoluteGateLufs = -70.0;
    private const double RelativeGateLu = -10.0;
    private const double SurroundWeight = 1.41;
    private const int MomentaryHops = 4;
    private const int ShortTermHops = 30;

    // BS.1770-4 coefficient sets at 48 kHz.
    private static readonly Biquad Shelf48K = new(1.53512485958697, -2.69169618940638, 1.19839281085285, -1.69065929318241, 0.73248077421585);
    private static readonly Biquad HighPass48K = new(1.0, -2.0, 1.0, -1.99004745483398, 0.99007225036621);

    public static LoudnessResult Measure(AudioBuffer buffer)
    {
        ArgumentNullException.ThrowIfNull(buffer);
        var warnings = new List<string>();
        var weights = ChannelWeights(buffer.Channels, warnings);

        var hop = (int)Math.Round(buffer.SampleRate * 0.1);
        if (hop <= 0)
        {
            return Silent(warnings, "sample-rate-too-low");
        }

        var segments = (int)(buffer.FrameCount / hop);
        if (segments < MomentaryHops)
        {
            warnings.Add("too-short-for-400ms-blocks");
            return Silent(warnings, null);
        }

        var (shelf, highPass) = Coefficients(buffer.SampleRate);
        var momentaryCount = segments - MomentaryHops + 1;
        var shortTermCount = segments >= ShortTermHops ? segments - ShortTermHops + 1 : 0;
        var momentaryEnergy = new double[momentaryCount];
        var shortTermEnergy = new double[shortTermCount];

        for (var channel = 0; channel < buffer.Channels; channel++)
        {
            var weight = weights[channel];
            if (weight <= 0.0)
            {
                // The LFE channel is excluded from loudness by the standard.
                continue;
            }

            AccumulateChannel(buffer, channel, hop, segments, shelf, highPass, momentaryEnergy, shortTermEnergy);
        }

        for (var block = 0; block < momentaryCount; block++)
        {
            momentaryEnergy[block] /= MomentaryHops * hop;
        }

        for (var block = 0; block < shortTermCount; block++)
        {
            shortTermEnergy[block] /= ShortTermHops * hop;
        }

        var blockLoudness = new double[momentaryCount];
        var momentaryMax = double.NegativeInfinity;
        for (var block = 0; block < momentaryCount; block++)
        {
            blockLoudness[block] = Loudness(momentaryEnergy[block]);
            momentaryMax = Math.Max(momentaryMax, blockLoudness[block]);
        }

        var shortTermMax = double.NegativeInfinity;
        for (var block = 0; block < shortTermCount; block++)
        {
            shortTermMax = Math.Max(shortTermMax, Loudness(shortTermEnergy[block]));
        }

        var gatedSum = 0.0;
        var gatedCount = 0;
        for (var block = 0; block < momentaryCount; block++)
        {
            if (blockLoudness[block] > AbsoluteGateLufs)
            {
                gatedSum += momentaryEnergy[block];
                gatedCount++;
            }
        }

        if (gatedCount == 0)
        {
            return new LoudnessResult
            {
                IntegratedLufs = double.NegativeInfinity,
                MomentaryMaxLufs = momentaryMax,
                ShortTermMaxLufs = shortTermMax,
                GatedToSilence = true,
                Warnings = warnings,
            };
        }

        var relativeGate = Loudness(gatedSum / gatedCount) + RelativeGateLu;
        var finalSum = 0.0;
        var finalCount = 0;
        for (var block = 0; block < momentaryCount; block++)
        {
            if (blockLoudness[block] > relativeGate)
            {
                finalSum += momentaryEnergy[block];
                finalCount++;
            }
        }

        return new LoudnessResult
        {
            IntegratedLufs = finalCount == 0 ? double.NegativeInfinity : Loudness(finalSum / finalCount),
            MomentaryMaxLufs = momentaryMax,
            ShortTermMaxLufs = shortTermMax,
            GatedToSilence = finalCount == 0,
            Warnings = warnings,
        };
    }

    private static void AccumulateChannel(
        AudioBuffer buffer,
        int channel,
        int hop,
        int segments,
        Biquad shelf,
        Biquad highPass,
        double[] momentaryEnergy,
        double[] shortTermEnergy)
    {
        var hopSums = new double[segments];
        var channels = buffer.Channels;
        var samples = buffer.Interleaved;
        var shelfZ1 = 0.0;
        var shelfZ2 = 0.0;
        var highPassZ1 = 0.0;
        var highPassZ2 = 0.0;
        var segment = 0;
        var indexInSegment = 0;
        var limit = (long)segments * hop;
        for (long i = 0; i < limit; i++)
        {
            var x = samples[(i * channels) + channel];

            // Stage 1: high shelf. Stage 2: high-pass. Transposed direct form II, double precision.
            var shelved = (shelf.B0 * x) + shelfZ1;
            shelfZ1 = (shelf.B1 * x) - (shelf.A1 * shelved) + shelfZ2;
            shelfZ2 = (shelf.B2 * x) - (shelf.A2 * shelved);

            var weighted = (highPass.B0 * shelved) + highPassZ1;
            highPassZ1 = (highPass.B1 * shelved) - (highPass.A1 * weighted) + highPassZ2;
            highPassZ2 = (highPass.B2 * shelved) - (highPass.A2 * weighted);

            hopSums[segment] += weighted * weighted;
            if (++indexInSegment == hop)
            {
                indexInSegment = 0;
                segment++;
            }
        }

        var prefix = new double[segments + 1];
        for (var i = 0; i < segments; i++)
        {
            prefix[i + 1] = prefix[i] + hopSums[i];
        }

        for (var block = 0; block < momentaryEnergy.Length; block++)
        {
            momentaryEnergy[block] += prefix[block + MomentaryHops] - prefix[block];
        }

        for (var block = 0; block < shortTermEnergy.Length; block++)
        {
            shortTermEnergy[block] += prefix[block + ShortTermHops] - prefix[block];
        }
    }

    private static (Biquad Shelf, Biquad HighPass) Coefficients(int sampleRate)
    {
        if (sampleRate == 48000)
        {
            return (Shelf48K, HighPass48K);
        }

        // Bilinear transform of the analog prototypes that produced the published 48 kHz sets:
        // high shelf f0 = 1681.974450955533 Hz, G = 3.999843853973347 dB, Q = 0.7071752369554196;
        // high-pass f0 = 38.13547087602444 Hz, Q = 0.5003270373238773.
        var shelfK = Math.Tan(Math.PI * 1681.974450955533 / sampleRate);
        const double shelfGain = 3.999843853973347;
        const double shelfQ = 0.7071752369554196;
        var vh = Math.Pow(10.0, shelfGain / 20.0);
        var vb = Math.Pow(vh, 0.4996667741545416);
        var shelfA0 = 1.0 + (shelfK / shelfQ) + (shelfK * shelfK);
        var shelf = new Biquad(
            (vh + (vb * shelfK / shelfQ) + (shelfK * shelfK)) / shelfA0,
            2.0 * (shelfK * shelfK - vh) / shelfA0,
            (vh - (vb * shelfK / shelfQ) + (shelfK * shelfK)) / shelfA0,
            2.0 * (shelfK * shelfK - 1.0) / shelfA0,
            (1.0 - (shelfK / shelfQ) + (shelfK * shelfK)) / shelfA0);

        var highPassK = Math.Tan(Math.PI * 38.13547087602444 / sampleRate);
        const double highPassQ = 0.5003270373238773;
        var highPassA0 = 1.0 + (highPassK / highPassQ) + (highPassK * highPassK);
        var highPass = new Biquad(
            1.0 / highPassA0,
            -2.0 / highPassA0,
            1.0 / highPassA0,
            2.0 * (highPassK * highPassK - 1.0) / highPassA0,
            (1.0 - (highPassK / highPassQ) + (highPassK * highPassK)) / highPassA0);

        return (shelf, highPass);
    }

    private static double[] ChannelWeights(int channels, List<string> warnings)
    {
        var weights = new double[channels];
        switch (channels)
        {
            case 1:
            case 2:
                Array.Fill(weights, 1.0);
                break;
            case 4:
                // L R Ls Rs
                weights[0] = 1.0;
                weights[1] = 1.0;
                weights[2] = SurroundWeight;
                weights[3] = SurroundWeight;
                break;
            case 5:
                // L R C Ls Rs
                weights[0] = 1.0;
                weights[1] = 1.0;
                weights[2] = 1.0;
                weights[3] = SurroundWeight;
                weights[4] = SurroundWeight;
                break;
            case 6:
                // L R C LFE Ls Rs — the LFE channel has weight 0 and never contributes.
                weights[0] = 1.0;
                weights[1] = 1.0;
                weights[2] = 1.0;
                weights[3] = 0.0;
                weights[4] = SurroundWeight;
                weights[5] = SurroundWeight;
                break;
            case 8:
                // L R C LFE Ls Rs Lrs Rrs
                weights[0] = 1.0;
                weights[1] = 1.0;
                weights[2] = 1.0;
                weights[3] = 0.0;
                weights[4] = SurroundWeight;
                weights[5] = SurroundWeight;
                weights[6] = SurroundWeight;
                weights[7] = SurroundWeight;
                break;
            default:
                Array.Fill(weights, 1.0);
                warnings.Add("unknown-channel-layout");
                break;
        }

        return weights;
    }

    private static double Loudness(double meanSquare)
    {
        return LoudnessOffset + Db.FromPower(meanSquare);
    }

    private static LoudnessResult Silent(List<string> warnings, string? extraWarning)
    {
        if (extraWarning is not null)
        {
            warnings.Add(extraWarning);
        }

        return new LoudnessResult
        {
            IntegratedLufs = double.NegativeInfinity,
            MomentaryMaxLufs = double.NegativeInfinity,
            ShortTermMaxLufs = double.NegativeInfinity,
            GatedToSilence = true,
            Warnings = warnings,
        };
    }

    private sealed record Biquad(double B0, double B1, double B2, double A1, double A2);
}
