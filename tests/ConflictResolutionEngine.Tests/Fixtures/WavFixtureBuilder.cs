using System.Buffers.Binary;
using System.Text;

namespace ConflictResolutionEngine.Tests.Fixtures;

/// <summary>
/// Hand-rolled WAV container writer used by the reader tests. It is deliberately independent of
/// <c>WavWriter</c> so the tests exercise the parser against bytes built here, not against the
/// production writer's own layout.
/// </summary>
public static class WavFixtureBuilder
{
    public const int DefaultSampleRate = 48000;

    public static byte[] Pcm16(int sampleRate, int channels, short[] samples)
    {
        ArgumentNullException.ThrowIfNull(samples);
        return Build(sampleRate, channels, 16, 1, EncodePcm16(samples), extensible: false, junk: false);
    }

    public static byte[] IeeeFloat32(int sampleRate, int channels, float[] samples)
    {
        ArgumentNullException.ThrowIfNull(samples);
        return Build(sampleRate, channels, 32, 3, EncodeFloat32(samples), extensible: false, junk: false);
    }

    public static byte[] ExtensiblePcm16(int sampleRate, int channels, short[] samples)
    {
        ArgumentNullException.ThrowIfNull(samples);
        return Build(sampleRate, channels, 16, 1, EncodePcm16(samples), extensible: true, junk: false);
    }

    public static byte[] ExtensibleFloat32(int sampleRate, int channels, float[] samples)
    {
        ArgumentNullException.ThrowIfNull(samples);
        return Build(sampleRate, channels, 32, 3, EncodeFloat32(samples), extensible: true, junk: false);
    }

    /// <summary>A PCM16 file with an odd-sized JUNK chunk before <c>data</c> (forces pad-byte skipping).</summary>
    public static byte[] Pcm16WithJunk(int sampleRate, int channels, short[] samples)
    {
        ArgumentNullException.ThrowIfNull(samples);
        return Build(sampleRate, channels, 16, 1, EncodePcm16(samples), extensible: false, junk: true);
    }

    /// <summary>An RF64 container: <c>ds64</c> carries the real size, <c>data</c> uses the sentinel.</summary>
    public static byte[] Rf64Pcm16(int sampleRate, int channels, short[] samples)
    {
        ArgumentNullException.ThrowIfNull(samples);
        var payload = EncodePcm16(samples);
        using var stream = new MemoryStream();
        stream.Write(Encoding.ASCII.GetBytes("RF64"));
        WriteUInt32(stream, 0xFFFFFFFFu);
        stream.Write(Encoding.ASCII.GetBytes("WAVE"));

        var ds64 = new byte[28];
        BinaryPrimitives.WriteUInt64LittleEndian(ds64.AsSpan(0, 8), (ulong)(80 + payload.Length));
        BinaryPrimitives.WriteUInt64LittleEndian(ds64.AsSpan(8, 8), (ulong)payload.Length);
        BinaryPrimitives.WriteUInt64LittleEndian(ds64.AsSpan(16, 8), (ulong)(samples.Length / channels));
        WriteChunk(stream, "ds64", ds64);
        WriteChunk(stream, "fmt ", FmtChunk(sampleRate, channels, 16, 1, extensible: false));
        WriteFourCc(stream, "data");
        WriteUInt32(stream, 0xFFFFFFFFu);
        stream.Write(payload);
        return stream.ToArray();
    }

    /// <summary>A RIFF/WAVE file whose <c>data</c> chunk is missing.</summary>
    public static byte[] WithoutDataChunk(int sampleRate = DefaultSampleRate, int channels = 1)
    {
        using var stream = new MemoryStream();
        WriteChunk(stream, "fmt ", FmtChunk(sampleRate, channels, 16, 1, extensible: false));
        return WrapInRiff(stream.ToArray());
    }

    public static int IndexOf(byte[] haystack, ReadOnlySpan<byte> needle)
    {
        ArgumentNullException.ThrowIfNull(haystack);
        for (var i = 0; i + needle.Length <= haystack.Length; i++)
        {
            if (haystack.AsSpan(i, needle.Length).SequenceEqual(needle))
            {
                return i;
            }
        }

        return -1;
    }

    private static byte[] Build(
        int sampleRate,
        int channels,
        int bitsPerSample,
        int formatTag,
        byte[] payload,
        bool extensible,
        bool junk)
    {
        using var stream = new MemoryStream();
        WriteChunk(stream, "fmt ", FmtChunk(sampleRate, channels, bitsPerSample, formatTag, extensible));
        if (junk)
        {
            // An odd payload length forces the reader to skip a pad byte.
            WriteChunk(stream, "JUNK", new byte[13]);
        }

        WriteChunk(stream, "data", payload);
        return WrapInRiff(stream.ToArray());
    }

    private static byte[] WrapInRiff(byte[] chunks)
    {
        using var stream = new MemoryStream();
        WriteFourCc(stream, "RIFF");
        WriteUInt32(stream, (uint)(4 + chunks.Length));
        WriteFourCc(stream, "WAVE");
        stream.Write(chunks);
        return stream.ToArray();
    }

    private static byte[] FmtChunk(int sampleRate, int channels, int bitsPerSample, int formatTag, bool extensible)
    {
        var fmt = new byte[extensible ? 40 : 16];
        var blockAlign = channels * bitsPerSample / 8;
        BinaryPrimitives.WriteUInt16LittleEndian(fmt.AsSpan(0, 2), (ushort)(extensible ? 0xFFFE : formatTag));
        BinaryPrimitives.WriteUInt16LittleEndian(fmt.AsSpan(2, 2), (ushort)channels);
        BinaryPrimitives.WriteInt32LittleEndian(fmt.AsSpan(4, 4), sampleRate);
        BinaryPrimitives.WriteInt32LittleEndian(fmt.AsSpan(8, 4), sampleRate * blockAlign);
        BinaryPrimitives.WriteUInt16LittleEndian(fmt.AsSpan(12, 2), (ushort)blockAlign);
        BinaryPrimitives.WriteUInt16LittleEndian(fmt.AsSpan(14, 2), (ushort)bitsPerSample);
        if (extensible)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(fmt.AsSpan(16, 2), 22);
            BinaryPrimitives.WriteUInt16LittleEndian(fmt.AsSpan(18, 2), (ushort)bitsPerSample);
            BinaryPrimitives.WriteInt32LittleEndian(fmt.AsSpan(20, 4), 3);
            BinaryPrimitives.WriteUInt16LittleEndian(fmt.AsSpan(24, 2), (ushort)formatTag);
            // Tail of the KSDATAFORMAT_SUBTYPE_* GUID.
            byte[] tail = [0x00, 0x00, 0x00, 0x00, 0x10, 0x00, 0x80, 0x00, 0x00, 0xAA, 0x00, 0x38, 0x9B, 0x71];
            tail.CopyTo(fmt, 26);
        }

        return fmt;
    }

    private static byte[] EncodePcm16(short[] samples)
    {
        var payload = new byte[samples.Length * 2];
        for (var i = 0; i < samples.Length; i++)
        {
            BinaryPrimitives.WriteInt16LittleEndian(payload.AsSpan(i * 2, 2), samples[i]);
        }

        return payload;
    }

    private static byte[] EncodeFloat32(float[] samples)
    {
        var payload = new byte[samples.Length * 4];
        for (var i = 0; i < samples.Length; i++)
        {
            BinaryPrimitives.WriteSingleLittleEndian(payload.AsSpan(i * 4, 4), samples[i]);
        }

        return payload;
    }

    private static void WriteChunk(Stream stream, string fourCc, byte[] payload)
    {
        WriteFourCc(stream, fourCc);
        WriteUInt32(stream, (uint)payload.Length);
        stream.Write(payload);
        if ((payload.Length & 1) != 0)
        {
            stream.WriteByte(0);
        }
    }

    private static void WriteFourCc(Stream stream, string fourCc)
    {
        stream.Write(Encoding.ASCII.GetBytes(fourCc));
    }

    private static void WriteUInt32(Stream stream, uint value)
    {
        Span<byte> buffer = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(buffer, value);
        stream.Write(buffer);
    }
}
