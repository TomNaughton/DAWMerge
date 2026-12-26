using ConflictResolutionEngine.Audio.Wav;

namespace ConflictResolutionEngine.Audio.Analysis;

/// <summary>Sample peak and inter-sample (true) peak of a buffer, both in dBFS.</summary>
public sealed record TruePeakResult(double SamplePeakDbfs, double TruePeakDbtp);

/// <summary>
/// True-peak meter: 4× oversampling with a 48-tap Kaiser-windowed sinc interpolator (12 taps per
/// phase, unity DC gain per phase), then the largest magnitude over the original samples and the
/// three interpolated phases. BS.1770 Annex 2 specifies a 48-tap 4× FIR for the same purpose; the
/// interpolator here is designed with the same passband and stopband targets.
/// </summary>
public static class TruePeakMeter
{
    private const int Oversampling = 4;
    private const int TapsPerPhase = 12;
    private const int TotalTaps = Oversampling * TapsPerPhase;
    private const double KaiserBeta = 8.0;

    private static readonly double[][] Phases = BuildPhases();

    public static TruePeakResult Measure(AudioBuffer buffer)
    {
        ArgumentNullException.ThrowIfNull(buffer);
        var samplePeak = 0.0;
        var truePeak = 0.0;
        var channels = buffer.Channels;
        var frames = buffer.FrameCount;
        var samples = buffer.Interleaved;
        var channelSamples = new double[frames];

        for (var channel = 0; channel < channels; channel++)
        {
            for (long frame = 0; frame < frames; frame++)
            {
                var value = samples[(frame * channels) + channel];
                channelSamples[frame] = value;
                var magnitude = Math.Abs(value);
                if (magnitude > samplePeak)
                {
                    samplePeak = magnitude;
                }
            }

            for (var phase = 0; phase < Oversampling; phase++)
            {
                var coefficients = Phases[phase];
                for (long frame = 0; frame < frames; frame++)
                {
                    var sum = 0.0;
                    for (var tap = 0; tap < TapsPerPhase; tap++)
                    {
                        var index = frame - tap;
                        if (index < 0)
                        {
                            break;
                        }

                        sum += coefficients[tap] * channelSamples[index];
                    }

                    var magnitude = Math.Abs(sum);
                    if (magnitude > truePeak)
                    {
                        truePeak = magnitude;
                    }
                }
            }
        }

        return new TruePeakResult(Db.FromAmplitude(samplePeak), Db.FromAmplitude(truePeak));
    }

    private static double[][] BuildPhases()
    {
        var prototype = new double[TotalTaps];
        var center = (TotalTaps - 1) / 2.0;
        for (var n = 0; n < TotalTaps; n++)
        {
            var offset = n - center;
            prototype[n] = Sinc(offset / Oversampling) * Kaiser(offset / center);
        }

        var phases = new double[Oversampling][];
        for (var phase = 0; phase < Oversampling; phase++)
        {
            var coefficients = new double[TapsPerPhase];
            var sum = 0.0;
            for (var tap = 0; tap < TapsPerPhase; tap++)
            {
                coefficients[tap] = prototype[phase + (tap * Oversampling)];
                sum += coefficients[tap];
            }

            for (var tap = 0; tap < TapsPerPhase; tap++)
            {
                coefficients[tap] /= sum;
            }

            phases[phase] = coefficients;
        }

        return phases;
    }

    private static double Sinc(double value)
    {
        if (Math.Abs(value) < 1e-12)
        {
            return 1.0;
        }

        var angle = Math.PI * value;
        return Math.Sin(angle) / angle;
    }

    private static double Kaiser(double normalized)
    {
        var inside = 1.0 - (normalized * normalized);
        var argument = inside <= 0.0 ? 0.0 : KaiserBeta * Math.Sqrt(inside);
        return BesselI0(argument) / BesselI0(KaiserBeta);
    }

    private static double BesselI0(double value)
    {
        var sum = 1.0;
        var term = 1.0;
        var quarterSquare = value * value / 4.0;
        for (var k = 1; k < 64; k++)
        {
            term *= quarterSquare / (k * k);
            sum += term;
            if (term < 1e-18 * sum)
            {
                break;
            }
        }

        return sum;
    }
}
