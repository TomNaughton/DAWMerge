using System.Diagnostics.CodeAnalysis;

namespace ConflictResolutionEngine.Audio.Wav;

/// <summary>Sample encodings the audio pillar reads and writes.</summary>
[SuppressMessage(
    "Naming",
    "CA1720:Identifier contains type name",
    Justification = "Plan-defined WAV sample format names; they describe payload bit patterns, not CLR types.")]
public enum WavSampleFormat
{
    Pcm16,
    Pcm24,
    Pcm32,
    Float32,
    Float64,
}

/// <summary>Maps <see cref="WavSampleFormat"/> onto the header fields of a WAV file.</summary>
public static class WavSampleFormats
{
    public static int BitsPerSample(WavSampleFormat format)
    {
        return format switch
        {
            WavSampleFormat.Pcm16 => 16,
            WavSampleFormat.Pcm24 => 24,
            WavSampleFormat.Pcm32 => 32,
            WavSampleFormat.Float32 => 32,
            WavSampleFormat.Float64 => 64,
            _ => throw new ArgumentOutOfRangeException(nameof(format), format, "Unknown sample format."),
        };
    }

    public static WavEncoding Encoding(WavSampleFormat format)
    {
        return format switch
        {
            WavSampleFormat.Float32 or WavSampleFormat.Float64 => WavEncoding.IeeeFloat,
            WavSampleFormat.Pcm16 or WavSampleFormat.Pcm24 or WavSampleFormat.Pcm32 => WavEncoding.Pcm,
            _ => throw new ArgumentOutOfRangeException(nameof(format), format, "Unknown sample format."),
        };
    }

    public static WavFormat ToFormat(WavSampleFormat format, int sampleRate, int channels)
    {
        return new WavFormat(sampleRate, channels, BitsPerSample(format), Encoding(format));
    }

    public static WavSampleFormat FromBits(int bitsPerSample, WavEncoding encoding)
    {
        return (encoding, bitsPerSample) switch
        {
            (WavEncoding.Pcm, 16) => WavSampleFormat.Pcm16,
            (WavEncoding.Pcm, 24) => WavSampleFormat.Pcm24,
            (WavEncoding.Pcm, 32) => WavSampleFormat.Pcm32,
            (WavEncoding.IeeeFloat, 32) => WavSampleFormat.Float32,
            (WavEncoding.IeeeFloat, 64) => WavSampleFormat.Float64,
            _ => throw new FormatException(
                $"Unsupported WAV sample encoding: {encoding} at {bitsPerSample} bits per sample."),
        };
    }
}
