using System.Buffers.Binary;

namespace ConflictResolutionEngine.Audio.Wav;

/// <summary>
/// Writes RF64/WAVE files: an <c>RF64</c> container with a <c>ds64</c> chunk carrying the 64-bit
/// payload size, followed by the canonical <c>fmt </c> and <c>data</c> chunks (the latter with the
/// 0xFFFFFFFF sentinel). The container is valid for small payloads too, which is how the tests
/// exercise it without allocating four gigabytes.
/// </summary>
public static class Rf64Writer
{
    public const int HeaderSize = 80;

    private const uint SizeSentinel = 0xFFFFFFFFu;

    public static void Write(Stream stream, AudioBuffer buffer, WavSampleFormat format, WavWriteOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(buffer);
        var wavFormat = WavFormat.ForSampleFormat(buffer.SampleRate, buffer.Channels, format);
        var dataSize = buffer.FrameCount * wavFormat.BlockAlign;
        var pad = dataSize & 1;

        Span<byte> header = stackalloc byte[HeaderSize];
        WavWriter.WriteFourCc(header[0..4], "RF64");
        BinaryPrimitives.WriteUInt32LittleEndian(header[4..8], SizeSentinel);
        WavWriter.WriteFourCc(header[8..12], "WAVE");
        WavWriter.WriteFourCc(header[12..16], "ds64");
        BinaryPrimitives.WriteUInt32LittleEndian(header[16..20], 28);
        BinaryPrimitives.WriteUInt64LittleEndian(header[20..28], (ulong)(72 + dataSize + pad));
        BinaryPrimitives.WriteUInt64LittleEndian(header[28..36], (ulong)dataSize);
        BinaryPrimitives.WriteUInt64LittleEndian(header[36..44], (ulong)buffer.FrameCount);
        BinaryPrimitives.WriteUInt32LittleEndian(header[44..48], 0);
        WavWriter.WriteFmtChunkBody(header[48..72], wavFormat);
        WavWriter.WriteFourCc(header[72..76], "data");
        BinaryPrimitives.WriteUInt32LittleEndian(header[76..80], SizeSentinel);
        stream.Write(header);

        WavWriter.WritePayload(stream, buffer, format, options);
        WavWriter.WritePadByte(stream, dataSize);
    }
}
