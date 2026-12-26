using ConflictResolutionEngine.Audio.Wav;

namespace ConflictResolutionEngine.Tests.Fixtures;

/// <summary>
/// Deterministic synthetic signals for the audio primitive tests. Everything is generated in
/// memory from closed-form maths or a fixed xorshift seed — no audio files, no clock, no randomness
/// that a re-run could change.
/// </summary>
public static class TestSignals
{
    public const int DefaultSampleRate = 48000;

    public static AudioBuffer Sine(
        double frequencyHz,
        double rmsDbfs,
        double seconds,
        int sampleRate = DefaultSampleRate,
        int channels = 1,
        double phaseDegrees = 0.0)
    {
        var frames = (long)Math.Round(seconds * sampleRate);
        var amplitude = Math.Pow(10.0, rmsDbfs / 20.0) * Math.Sqrt(2.0);
        var phase = phaseDegrees * Math.PI / 180.0;
        var samples = new float[frames * channels];
        for (long frame = 0; frame < frames; frame++)
        {
            var value = (float)(amplitude * Math.Sin((2.0 * Math.PI * frequencyHz * frame / sampleRate) + phase));
            for (var channel = 0; channel < channels; channel++)
            {
                samples[(frame * channels) + channel] = value;
            }
        }

        return new AudioBuffer(sampleRate, channels, samples, frames);
    }

    public static AudioBuffer Silence(double seconds, int sampleRate = DefaultSampleRate, int channels = 1)
    {
        return AudioBuffer.Silence(sampleRate, channels, (long)Math.Round(seconds * sampleRate));
    }

    public static AudioBuffer WhiteNoise(
        double rmsDbfs,
        double seconds,
        uint seed = 0x1234567u,
        int sampleRate = DefaultSampleRate,
        int channels = 1)
    {
        var frames = (long)Math.Round(seconds * sampleRate);
        var samples = new float[frames * channels];
        var state = seed == 0 ? 0x9E3779B9u : seed;
        var sum = 0.0;
        for (var i = 0; i < samples.Length; i++)
        {
            var value = (NextUnit(ref state) * 2.0) - 1.0;
            samples[i] = (float)value;
            sum += value * value;
        }

        var measured = Math.Sqrt(sum / Math.Max(samples.Length, 1));
        var scale = Math.Pow(10.0, rmsDbfs / 20.0) / Math.Max(measured, 1e-12);
        for (var i = 0; i < samples.Length; i++)
        {
            samples[i] = (float)(samples[i] * scale);
        }

        return new AudioBuffer(sampleRate, channels, samples, frames);
    }

    public static AudioBuffer Chirp(
        double startHz,
        double endHz,
        double rmsDbfs,
        double seconds,
        int sampleRate = DefaultSampleRate)
    {
        var frames = (long)Math.Round(seconds * sampleRate);
        var samples = new float[frames];
        var amplitude = Math.Pow(10.0, rmsDbfs / 20.0) * Math.Sqrt(2.0);
        var phase = 0.0;
        for (long frame = 0; frame < frames; frame++)
        {
            var t = frame / (double)Math.Max(frames, 1);
            var frequency = startHz + ((endHz - startHz) * t);
            samples[frame] = (float)(amplitude * Math.Sin(phase));
            phase += 2.0 * Math.PI * frequency / sampleRate;
        }

        return new AudioBuffer(sampleRate, 1, samples, frames);
    }

    /// <summary>Shifts the signal by whole frames: positive delays it (leading zeros).</summary>
    public static AudioBuffer Delay(AudioBuffer source, int frames)
    {
        ArgumentNullException.ThrowIfNull(source);
        var output = new float[source.FrameCount * source.Channels];
        for (long frame = 0; frame < source.FrameCount; frame++)
        {
            var target = frame + frames;
            if (target < 0 || target >= source.FrameCount)
            {
                continue;
            }

            for (var channel = 0; channel < source.Channels; channel++)
            {
                output[(target * source.Channels) + channel] = source.Interleaved[(frame * source.Channels) + channel];
            }
        }

        return new AudioBuffer(source.SampleRate, source.Channels, output, source.FrameCount);
    }

    public static AudioBuffer Gain(AudioBuffer source, double gainDb)
    {
        ArgumentNullException.ThrowIfNull(source);
        var factor = Math.Pow(10.0, gainDb / 20.0);
        var samples = new float[source.FrameCount * source.Channels];
        for (long i = 0; i < samples.Length; i++)
        {
            samples[i] = (float)(source.Interleaved[i] * factor);
        }

        return new AudioBuffer(source.SampleRate, source.Channels, samples, source.FrameCount);
    }

    public static AudioBuffer Invert(AudioBuffer source)
    {
        ArgumentNullException.ThrowIfNull(source);
        var samples = new float[source.FrameCount * source.Channels];
        for (long i = 0; i < samples.Length; i++)
        {
            samples[i] = -source.Interleaved[i];
        }

        return new AudioBuffer(source.SampleRate, source.Channels, samples, source.FrameCount);
    }

    /// <summary>Blackman-windowed sinc low-pass FIR, unity DC gain.</summary>
    public static AudioBuffer LowPass(AudioBuffer source, double cutoffHz, int taps = 513)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (taps % 2 == 0)
        {
            throw new ArgumentException("Taps must be odd.", nameof(taps));
        }

        var coefficients = LowPassCoefficients(cutoffHz, taps, source.SampleRate);
        var half = taps / 2;
        var samples = new float[source.FrameCount * source.Channels];
        for (long frame = 0; frame < source.FrameCount; frame++)
        {
            for (var channel = 0; channel < source.Channels; channel++)
            {
                var sum = 0.0;
                for (var tap = 0; tap < taps; tap++)
                {
                    var index = frame + tap - half;
                    if (index < 0 || index >= source.FrameCount)
                    {
                        continue;
                    }

                    sum += coefficients[tap] * source.Interleaved[(index * source.Channels) + channel];
                }

                samples[(frame * source.Channels) + channel] = (float)sum;
            }
        }

        return new AudioBuffer(source.SampleRate, source.Channels, samples, source.FrameCount);
    }

    public static AudioBuffer FromSamples(float[] samples, int sampleRate = DefaultSampleRate, int channels = 1)
    {
        ArgumentNullException.ThrowIfNull(samples);
        return new AudioBuffer(sampleRate, channels, samples, samples.Length / channels);
    }

    private static double[] LowPassCoefficients(double cutoffHz, int taps, int sampleRate)
    {
        var coefficients = new double[taps];
        var half = taps / 2;
        var normalized = cutoffHz / sampleRate;
        var sum = 0.0;
        for (var i = 0; i < taps; i++)
        {
            var offset = i - half;
            var sinc = offset == 0
                ? 2.0 * normalized
                : Math.Sin(2.0 * Math.PI * normalized * offset) / (Math.PI * offset);
            var window = 0.42
                - (0.5 * Math.Cos(2.0 * Math.PI * i / (taps - 1)))
                + (0.08 * Math.Cos(4.0 * Math.PI * i / (taps - 1)));
            coefficients[i] = sinc * window;
            sum += coefficients[i];
        }

        for (var i = 0; i < taps; i++)
        {
            coefficients[i] /= sum;
        }

        return coefficients;
    }

    private static double NextUnit(ref uint state)
    {
        state ^= state << 13;
        state ^= state >> 17;
        state ^= state << 5;
        return (state >> 8) * (1.0 / 16777216.0);
    }
}
