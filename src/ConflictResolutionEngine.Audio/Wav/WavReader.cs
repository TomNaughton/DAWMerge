using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using ConflictResolutionEngine.Core.Model;

namespace ConflictResolutionEngine.Audio.Wav;

/// <summary>
/// RIFF/WAVE and RF64/WAVE reader. Only documented container features are interpreted: the
/// <c>fmt </c>, <c>ds64</c> and <c>data</c> chunks; unknown chunks are skipped. Sample payloads are
/// decoded to interleaved floats without resampling or dithering.
/// </summary>
public static class WavReader
{
    private const uint Rf64SizeSentinel = 0xFFFFFFFFu;
    private const int ChunkHeaderSize = 8;

    /// <summary>Reads the header of a WAV stream without decoding the payload.</summary>
    /// <exception cref="FormatException">The stream is not a supported WAV container.</exception>
    public static WavInfo ReadInfo(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        return Parse(stream);
    }

    /// <summary>
    /// Decodes the whole payload. The returned buffer carries the source format and the
    /// <see cref="AudioBuffer.SourcePcmHash"/> of the payload, so bit identity can be asserted later.
    /// </summary>
    public static AudioBuffer ReadAll(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        var info = Parse(stream);
        return ReadFrames(stream, info, 0, info.FrameCount, hashPayload: true);
    }

    /// <summary>
    /// Decodes <paramref name="frameCount"/> frames starting at <paramref name="startFrame"/>,
    /// clamped to the payload. Regions are read through the same decoder as <see cref="ReadAll"/>
    /// but carry no PCM hash.
    /// </summary>
    public static AudioBuffer ReadRegion(Stream stream, long startFrame, long frameCount)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentOutOfRangeException.ThrowIfNegative(startFrame);
        ArgumentOutOfRangeException.ThrowIfNegative(frameCount);
        var info = Parse(stream);
        return ReadFrames(stream, info, startFrame, frameCount, hashPayload: false);
    }

    private static WavInfo Parse(Stream stream)
    {
        if (!stream.CanSeek)
        {
            throw new ArgumentException("WAV streams must be seekable.", nameof(stream));
        }

        stream.Position = 0;
        Span<byte> header = stackalloc byte[12];
        ReadExact(stream, header);
        var containerId = Encoding.ASCII.GetString(header[..4]);
        var formId = Encoding.ASCII.GetString(header[8..12]);
        var isRf64 = containerId switch
        {
            "RIFF" => false,
            "RF64" => true,
            _ => throw new FormatException($"Unsupported RIFF container '{containerId}'."),
        };

        if (!string.Equals(formId, "WAVE", StringComparison.Ordinal))
        {
            throw new FormatException($"Unsupported RIFF form '{formId}' (expected 'WAVE').");
        }

        WavFormat? format = null;
        long dataOffset = -1;
        long dataSizeBytes = -1;
        long? dataSize64 = null;
        long? sampleCount64 = null;

        Span<byte> chunkHeader = stackalloc byte[ChunkHeaderSize];
        while (true)
        {
            if (!TryReadExact(stream, chunkHeader))
            {
                break;
            }

            var chunkId = Encoding.ASCII.GetString(chunkHeader[..4]);
            long chunkSize = BinaryPrimitives.ReadUInt32LittleEndian(chunkHeader[4..8]);
            var payloadStart = stream.Position;

            switch (chunkId)
            {
                case "ds64":
                    ReadDs64(stream, ref dataSize64, ref sampleCount64);
                    break;
                case "fmt ":
                    format = ReadFormat(stream);
                    break;
                case "data":
                    if (chunkSize == Rf64SizeSentinel)
                    {
                        if (dataSize64 is null)
                        {
                            throw new FormatException("RF64 data chunk has no ds64 size.");
                        }

                        chunkSize = dataSize64.Value;
                    }

                    dataOffset = payloadStart;
                    dataSizeBytes = chunkSize;
                    goto Done;
                default:
                    // Unknown chunks are skipped; their payload is opaque.
                    break;
            }

            stream.Position = payloadStart + chunkSize + (chunkSize & 1);
        }

    Done:
        if (format is null)
        {
            throw new FormatException("WAV stream has no 'fmt ' chunk.");
        }

        if (dataOffset < 0)
        {
            throw new FormatException("WAV stream has no 'data' chunk.");
        }

        var available = stream.Length - dataOffset;
        if (dataSizeBytes > available)
        {
            dataSizeBytes = available;
        }

        var frameCount = dataSizeBytes / format.BlockAlign;
        return new WavInfo(format, dataOffset, dataSizeBytes, frameCount, isRf64, sampleCount64);
    }

    private static void ReadDs64(Stream stream, ref long? dataSize64, ref long? sampleCount64)
    {
        Span<byte> chunk = stackalloc byte[28];
        ReadExact(stream, chunk);
        dataSize64 = (long)BinaryPrimitives.ReadUInt64LittleEndian(chunk[8..16]);
        sampleCount64 = (long)BinaryPrimitives.ReadUInt64LittleEndian(chunk[16..24]);
    }

    private static WavFormat ReadFormat(Stream stream)
    {
        Span<byte> fmt = stackalloc byte[16];
        ReadExact(stream, fmt);
        var formatTag = BinaryPrimitives.ReadUInt16LittleEndian(fmt[0..2]);
        var channels = BinaryPrimitives.ReadUInt16LittleEndian(fmt[2..4]);
        var sampleRate = BinaryPrimitives.ReadInt32LittleEndian(fmt[4..8]);
        var bitsPerSample = BinaryPrimitives.ReadUInt16LittleEndian(fmt[14..16]);

        if (formatTag == 0xFFFE)
        {
            // WAVE_FORMAT_EXTENSIBLE: cbSize, valid bits, channel mask and a GUID whose first
            // two bytes carry the real format tag.
            Span<byte> extension = stackalloc byte[24];
            ReadExact(stream, extension);
            formatTag = BinaryPrimitives.ReadUInt16LittleEndian(extension[8..10]);
        }

        if (channels == 0 || sampleRate <= 0)
        {
            throw new FormatException($"Invalid WAV format: {channels} channel(s) at {sampleRate} Hz.");
        }

        var encoding = formatTag switch
        {
            1 => WavEncoding.Pcm,
            3 => WavEncoding.IeeeFloat,
            _ => throw new FormatException($"Unsupported WAV format tag 0x{formatTag:X4}."),
        };

        return new WavFormat(sampleRate, channels, bitsPerSample, encoding);
    }

    private static AudioBuffer ReadFrames(Stream stream, WavInfo info, long startFrame, long frameCount, bool hashPayload)
    {
        var format = info.Format;
        var blockAlign = format.BlockAlign;
        var start = Math.Clamp(startFrame, 0, info.FrameCount);
        var frames = Math.Min(frameCount, info.FrameCount - start);
        var sampleCount = frames * format.Channels;
        if (sampleCount > int.MaxValue)
        {
            throw new InvalidOperationException(
                $"Cannot decode {frames} frames of {format.Channels} channel(s) into a single buffer.");
        }

        var interleaved = new float[sampleCount];
        stream.Position = info.DataOffset + (start * blockAlign);
        ContentHash? payloadHash = null;

        if (hashPayload)
        {
            var payloadBytes = frames * blockAlign;
            if (payloadBytes > int.MaxValue)
            {
                throw new InvalidOperationException($"Payload of {payloadBytes} bytes is too large to hash in memory.");
            }

            var payload = new byte[payloadBytes];
            ReadExact(stream, payload);
            Decode(payload, format, interleaved);
            payloadHash = ContentHash.OfStream(new ConcatReadStream(FormatPrefix(format), payload));
        }
        else
        {
            var chunk = new byte[ChunkFramesForHashless * blockAlign];
            long remaining = frames;
            var written = 0;
            while (remaining > 0)
            {
                var chunkFrames = (int)Math.Min(ChunkFramesForHashless, remaining);
                var chunkBytes = chunkFrames * blockAlign;
                ReadExact(stream, chunk.AsSpan(0, chunkBytes));
                Decode(chunk.AsSpan(0, chunkBytes), format, interleaved.AsSpan(written, chunkFrames * format.Channels));
                written += chunkFrames * format.Channels;
                remaining -= chunkFrames;
            }
        }

        return new AudioBuffer(format.SampleRate, format.Channels, interleaved, frames, format, payloadHash);
    }

    private const int ChunkFramesForHashless = 4096;

    private static byte[] FormatPrefix(WavFormat format)
    {
        var prefix = new byte[16];
        BinaryPrimitives.WriteInt32LittleEndian(prefix.AsSpan(0, 4), (int)format.Encoding);
        BinaryPrimitives.WriteInt32LittleEndian(prefix.AsSpan(4, 4), format.SampleRate);
        BinaryPrimitives.WriteInt32LittleEndian(prefix.AsSpan(8, 4), format.Channels);
        BinaryPrimitives.WriteInt32LittleEndian(prefix.AsSpan(12, 4), format.BitsPerSample);
        return prefix;
    }

    private static void Decode(ReadOnlySpan<byte> raw, WavFormat format, Span<float> destination)
    {
        switch (format.Encoding, format.BitsPerSample)
        {
            case (WavEncoding.Pcm, 16):
                for (var i = 0; i < destination.Length; i++)
                {
                    destination[i] = BinaryPrimitives.ReadInt16LittleEndian(raw.Slice(i * 2, 2)) / 32768f;
                }

                break;
            case (WavEncoding.Pcm, 24):
                for (var i = 0; i < destination.Length; i++)
                {
                    var offset = i * 3;
                    var value = raw[offset] | (raw[offset + 1] << 8) | (raw[offset + 2] << 16);
                    if ((value & 0x800000) != 0)
                    {
                        value |= unchecked((int)0xFF000000);
                    }

                    destination[i] = value / 8388608f;
                }

                break;
            case (WavEncoding.Pcm, 32):
                for (var i = 0; i < destination.Length; i++)
                {
                    destination[i] = BinaryPrimitives.ReadInt32LittleEndian(raw.Slice(i * 4, 4)) / 2147483648f;
                }

                break;
            case (WavEncoding.IeeeFloat, 32):
                for (var i = 0; i < destination.Length; i++)
                {
                    destination[i] = BinaryPrimitives.ReadSingleLittleEndian(raw.Slice(i * 4, 4));
                }

                break;
            case (WavEncoding.IeeeFloat, 64):
                for (var i = 0; i < destination.Length; i++)
                {
                    destination[i] = (float)BinaryPrimitives.ReadDoubleLittleEndian(raw.Slice(i * 8, 8));
                }

                break;
            default:
                throw new FormatException(
                    $"Unsupported WAV sample encoding: {format.Encoding} at {format.BitsPerSample} bits per sample.");
        }
    }

    private static void ReadExact(Stream stream, Span<byte> buffer)
    {
        if (!TryReadExact(stream, buffer))
        {
            throw new FormatException("Unexpected end of WAV data.");
        }
    }

    private static bool TryReadExact(Stream stream, Span<byte> buffer)
    {
        var read = 0;
        while (read < buffer.Length)
        {
            var count = stream.Read(buffer[read..]);
            if (count == 0)
            {
                return false;
            }

            read += count;
        }

        return true;
    }

    /// <summary>
    /// Reads <c>prefix || payload</c> as one stream so the PCM hash is a single SHA-256 over the
    /// format descriptor followed by the raw payload bytes.
    /// </summary>
    private sealed class ConcatReadStream(byte[] prefix, byte[] payload) : Stream
    {
        private int _prefixPosition;
        private int _payloadPosition;

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            return Read(buffer.AsSpan(offset, count));
        }

        public override int Read(Span<byte> buffer)
        {
            var written = 0;
            if (_prefixPosition < prefix.Length)
            {
                var count = Math.Min(buffer.Length, prefix.Length - _prefixPosition);
                prefix.AsSpan(_prefixPosition, count).CopyTo(buffer);
                _prefixPosition += count;
                written += count;
            }

            if (written < buffer.Length && _payloadPosition < payload.Length)
            {
                var count = Math.Min(buffer.Length - written, payload.Length - _payloadPosition);
                payload.AsSpan(_payloadPosition, count).CopyTo(buffer[written..]);
                _payloadPosition += count;
                written += count;
            }

            return written;
        }

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
