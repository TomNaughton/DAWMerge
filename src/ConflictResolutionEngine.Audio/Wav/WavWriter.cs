using System.Buffers.Binary;

namespace ConflictResolutionEngine.Audio.Wav;

/// <summary>Options for <see cref="WavWriter"/> and <see cref="Rf64Writer"/>.</summary>
public sealed record WavWriteOptions
{
    /// <summary>
    /// Adds deterministic triangular-PDF dither of ±1 LSB to integer payloads. Off by default so
    /// written files are bit-reproducible and round-trip exactly.
    /// </summary>
    public bool Dither { get; init; }

    /// <summary>Seed of the dither generator; the same seed produces the same dither sequence.</summary>
    public uint DitherSeed { get; init; } = 0x0DA3_5EEDu;
}

/// <summary>
/// Writes canonical 44-byte RIFF/WAVE files: one <c>fmt </c> chunk of 16 bytes followed by one
/// <c>data</c> chunk. Payloads larger than the 32-bit RIFF limit belong in <see cref="Rf64Writer"/>.
/// </summary>
public static class WavWriter
{
    public const int CanonicalHeaderSize = 44;

    private const int ChunkFrames = 4096;

    public static void Write(Stream stream, AudioBuffer buffer, WavSampleFormat format, WavWriteOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(buffer);
        var wavFormat = WavFormat.ForSampleFormat(buffer.SampleRate, buffer.Channels, format);
        var dataSize = buffer.FrameCount * wavFormat.BlockAlign;
        if (dataSize + CanonicalHeaderSize > uint.MaxValue)
        {
            throw new InvalidOperationException(
                $"A {dataSize}-byte payload exceeds the RIFF limit; write it with {nameof(Rf64Writer)} instead.");
        }

        WriteRiffHeader(stream, wavFormat, (uint)dataSize);
        WritePayload(stream, buffer, format, options);
        WritePadByte(stream, dataSize);
    }

    internal static void WriteRiffHeader(Stream stream, WavFormat format, uint dataSize)
    {
        Span<byte> header = stackalloc byte[CanonicalHeaderSize];
        WriteFourCc(header[0..4], "RIFF");
        BinaryPrimitives.WriteUInt32LittleEndian(header[4..8], dataSize + 36);
        WriteFourCc(header[8..12], "WAVE");
        WriteFmtChunkBody(header[12..36], format);
        WriteFourCc(header[36..40], "data");
        BinaryPrimitives.WriteUInt32LittleEndian(header[40..44], dataSize);
        stream.Write(header);
    }

    internal static void WriteFmtChunkBody(Span<byte> destination, WavFormat format)
    {
        WriteFourCc(destination[0..4], "fmt ");
        BinaryPrimitives.WriteUInt32LittleEndian(destination[4..8], 16);
        BinaryPrimitives.WriteUInt16LittleEndian(destination[8..10], format.FormatTag);
        BinaryPrimitives.WriteUInt16LittleEndian(destination[10..12], (ushort)format.Channels);
        BinaryPrimitives.WriteInt32LittleEndian(destination[12..16], format.SampleRate);
        BinaryPrimitives.WriteInt32LittleEndian(
            destination[16..20],
            checked(format.SampleRate * format.BlockAlign));
        BinaryPrimitives.WriteUInt16LittleEndian(destination[20..22], (ushort)format.BlockAlign);
        BinaryPrimitives.WriteUInt16LittleEndian(destination[22..24], (ushort)format.BitsPerSample);
    }

    internal static void WriteFourCc(Span<byte> destination, string fourCc)
    {
        for (var i = 0; i < 4; i++)
        {
            destination[i] = (byte)fourCc[i];
        }
    }

    internal static void WritePadByte(Stream stream, long dataSize)
    {
        if ((dataSize & 1) != 0)
        {
            stream.WriteByte(0);
        }
    }

    internal static void WritePayload(Stream stream, AudioBuffer buffer, WavSampleFormat format, WavWriteOptions? options)
    {
        var wavFormat = WavFormat.ForSampleFormat(buffer.SampleRate, buffer.Channels, format);
        var bytesPerSample = wavFormat.BytesPerSample;
        var totalSamples = buffer.FrameCount * buffer.Channels;
        var chunkSamples = ChunkFrames * buffer.Channels;
        var block = new byte[chunkSamples * bytesPerSample];
        var dither = options?.Dither ?? false;
        var rng = new TpdfDither(options?.DitherSeed ?? 0);
        long written = 0;
        while (written < totalSamples)
        {
            var count = (int)Math.Min(chunkSamples, totalSamples - written);
            for (var i = 0; i < count; i++)
            {
                WriteSample(
                    block.AsSpan(i * bytesPerSample, bytesPerSample),
                    buffer.Interleaved[written + i],
                    format,
                    dither,
                    ref rng);
            }

            stream.Write(block, 0, count * bytesPerSample);
            written += count;
        }
    }

    private static void WriteSample(Span<byte> destination, float sample, WavSampleFormat format, bool dither, ref TpdfDither rng)
    {
        switch (format)
        {
            case WavSampleFormat.Pcm16:
                BinaryPrimitives.WriteInt16LittleEndian(
                    destination,
                    (short)Quantize(sample, 32768.0, short.MinValue, short.MaxValue, dither, ref rng));
                break;
            case WavSampleFormat.Pcm24:
                var value = Quantize(sample, 8388608.0, -8388608, 8388607, dither, ref rng);
                destination[0] = (byte)value;
                destination[1] = (byte)(value >> 8);
                destination[2] = (byte)(value >> 16);
                break;
            case WavSampleFormat.Pcm32:
                BinaryPrimitives.WriteInt32LittleEndian(
                    destination,
                    (int)Quantize(sample, 2147483648.0, int.MinValue, int.MaxValue, dither, ref rng));
                break;
            case WavSampleFormat.Float32:
                BinaryPrimitives.WriteSingleLittleEndian(destination, sample);
                break;
            case WavSampleFormat.Float64:
                BinaryPrimitives.WriteDoubleLittleEndian(destination, sample);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(format), format, "Unknown sample format.");
        }
    }

    /// <summary>
    /// Clamps to full scale, optionally adds ±1 LSB of triangular dither, then rounds half away
    /// from zero — the rounding the 24-bit tests pin.
    /// </summary>
    private static long Quantize(float sample, double scale, long minimum, long maximum, bool dither, ref TpdfDither rng)
    {
        var value = float.IsNaN(sample) ? 0.0 : Math.Clamp(sample, -1.0f, 1.0f);
        var scaled = value * scale;
        if (dither)
        {
            scaled += rng.Next();
        }

        var rounded = (long)Math.Round(scaled, MidpointRounding.AwayFromZero);
        return Math.Clamp(rounded, minimum, maximum);
    }

    /// <summary>Deterministic triangular-PDF dither in units of one LSB (range −1..1).</summary>
    private struct TpdfDither
    {
        private uint _state;

        public TpdfDither(uint seed)
        {
            _state = seed == 0 ? 0x9E37_79B9u : seed;
        }

        public double Next()
        {
            var first = NextUniform();
            var second = NextUniform();
            return first - second;
        }

        private double NextUniform()
        {
            _state ^= _state << 13;
            _state ^= _state >> 17;
            _state ^= _state << 5;
            return (_state >> 8) * (1.0 / 16777216.0);
        }
    }
}
