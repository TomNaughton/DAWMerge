using ConflictResolutionEngine.Core.Model;

namespace ConflictResolutionEngine.Audio.Wav;

/// <summary>
/// Decibels helpers shared by the audio primitives. A zero amplitude maps to
/// <see cref="double.NegativeInfinity"/> so callers can compare levels without special cases.
/// </summary>
internal static class Db
{
    public static double FromAmplitude(double amplitude)
    {
        return amplitude <= 0.0 || double.IsNaN(amplitude)
            ? double.NegativeInfinity
            : 20.0 * Math.Log10(amplitude);
    }

    public static double FromPower(double power)
    {
        return power <= 0.0 || double.IsNaN(power)
            ? double.NegativeInfinity
            : 10.0 * Math.Log10(power);
    }

    public static double ToAmplitude(double dbfs)
    {
        return Math.Pow(10.0, dbfs / 20.0);
    }
}

/// <summary>
/// A block of interleaved float samples. Samples are nominally in the <c>[-1, 1]</c> full-scale
/// range; float payloads may exceed it and are never clamped on read.
/// <para>
/// <see cref="SourcePcmHash"/> is evidence that the buffer is byte-identical to the payload of the
/// file it was read from: it is set only by a whole-buffer read (<see cref="WavReader.ReadAll"/>) and
/// is dropped by every operation that changes the samples (<see cref="Slice"/>).
/// </para>
/// </summary>
public sealed class AudioBuffer
{
    public AudioBuffer(
        int sampleRate,
        int channels,
        float[] interleaved,
        long frameCount,
        WavFormat? sourceFormat = null,
        ConflictResolutionEngine.Core.Model.ContentHash? sourcePcmHash = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(sampleRate);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(channels);
        ArgumentNullException.ThrowIfNull(interleaved);
        ArgumentOutOfRangeException.ThrowIfNegative(frameCount);

        var required = frameCount * channels;
        if (required > interleaved.Length)
        {
            throw new ArgumentException(
                $"The buffer holds {interleaved.Length} samples but {required} are required for {frameCount} frames of {channels} channel(s).",
                nameof(interleaved));
        }

        SampleRate = sampleRate;
        Channels = channels;
        Interleaved = interleaved;
        FrameCount = frameCount;
        SourceFormat = sourceFormat;
        SourcePcmHash = sourcePcmHash;
    }

    public int SampleRate { get; }

    public int Channels { get; }

    /// <summary>Interleaved samples; the first <see cref="FrameCount"/> × <see cref="Channels"/> entries are valid.</summary>
    public float[] Interleaved { get; }

    public long FrameCount { get; }

    public WavFormat? SourceFormat { get; }

    public ContentHash? SourcePcmHash { get; }

    public double DurationSeconds => FrameCount / (double)SampleRate;

    /// <summary>A silent buffer with the same layout.</summary>
    public static AudioBuffer Silence(int sampleRate, int channels, long frameCount)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(sampleRate);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(channels);
        ArgumentOutOfRangeException.ThrowIfNegative(frameCount);
        var samples = frameCount * channels;
        if (samples > int.MaxValue)
        {
            throw new ArgumentOutOfRangeException(nameof(frameCount), frameCount, "Buffer is too large.");
        }

        return new AudioBuffer(sampleRate, channels, new float[samples], frameCount);
    }

    /// <summary>
    /// Copies <paramref name="frameCount"/> frames starting at <paramref name="startFrame"/>,
    /// clamped to the buffer. The result keeps the source format but never the PCM hash.
    /// </summary>
    public AudioBuffer Slice(long startFrame, long frameCount)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(frameCount);
        var start = Math.Clamp(startFrame, 0, FrameCount);
        var count = Math.Min(frameCount, FrameCount - start);
        var samples = new float[count * Channels];
        var offset = start * Channels;
        Array.Copy(Interleaved, offset, samples, 0, samples.Length);
        return new AudioBuffer(SampleRate, Channels, samples, count, SourceFormat);
    }

    /// <summary>Average of all channels per frame: the standard mono downmix.</summary>
    public float[] MonoDownmix()
    {
        var mono = new float[FrameCount];
        if (Channels == 1)
        {
            Array.Copy(Interleaved, mono, FrameCount);
            return mono;
        }

        for (long frame = 0; frame < FrameCount; frame++)
        {
            var sum = 0.0;
            var offset = frame * Channels;
            for (var channel = 0; channel < Channels; channel++)
            {
                sum += Interleaved[offset + channel];
            }

            mono[frame] = (float)(sum / Channels);
        }

        return mono;
    }

    /// <summary>The de-interleaved samples of one channel.</summary>
    public float[] Channel(int channel)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(channel);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(channel, Channels);
        var samples = new float[FrameCount];
        for (long frame = 0; frame < FrameCount; frame++)
        {
            samples[frame] = Interleaved[(frame * Channels) + channel];
        }

        return samples;
    }

    /// <summary>Largest absolute sample value over all channels, in dBFS (−∞ for digital silence).</summary>
    public double PeakDbfs
    {
        get
        {
            var peak = 0.0;
            var count = FrameCount * Channels;
            for (long i = 0; i < count; i++)
            {
                var magnitude = Math.Abs(Interleaved[i]);
                if (magnitude > peak)
                {
                    peak = magnitude;
                }
            }

            return Db.FromAmplitude(peak);
        }
    }

    /// <summary>Root-mean-square level over all channels, in dBFS (−∞ for digital silence).</summary>
    public double RmsDbfs
    {
        get
        {
            var count = FrameCount * Channels;
            if (count == 0)
            {
                return double.NegativeInfinity;
            }

            var sum = 0.0;
            for (long i = 0; i < count; i++)
            {
                var value = Interleaved[i];
                sum += value * value;
            }

            return Db.FromAmplitude(Math.Sqrt(sum / count));
        }
    }

    /// <summary>True when both buffers were read whole from payloads with the same format and hash.</summary>
    public bool IsBitIdenticalTo(AudioBuffer other)
    {
        ArgumentNullException.ThrowIfNull(other);
        return SourceFormat is not null
            && SourcePcmHash is not null
            && SourceFormat == other.SourceFormat
            && SourcePcmHash == other.SourcePcmHash;
    }
}
