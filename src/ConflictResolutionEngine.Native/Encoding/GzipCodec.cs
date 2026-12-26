using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;
using System.IO.Compression;
using System.Text;

namespace ConflictResolutionEngine.Native.Codecs;

/// <summary>
/// The fixed gzip header fields that influence deterministic output. Optional header fields
/// (<see cref="Extra"/>, <see cref="FileName"/>, <see cref="Comment"/>) are parsed for inspection
/// but never emitted by <see cref="GzipCodec.Compress"/> (FLG is always 0 there).
/// </summary>
public sealed record GzipHeader(
    byte Flags,
    uint MTime,
    byte XFlags,
    byte OsByte,
    byte[]? Extra,
    string? FileName,
    string? Comment)
{
    public const byte FlagText = 0x01;
    public const byte FlagHeaderCrc = 0x02;
    public const byte FlagExtra = 0x04;
    public const byte FlagName = 0x08;
    public const byte FlagComment = 0x10;

    /// <summary>Total header length in bytes, including optional fields.</summary>
    public int HeaderLength { get; init; } = 10;
}

/// <summary>
/// Deterministic gzip compression: a fixed 10-byte header (template MTIME and OS preserved, FLG/XFL
/// zero), raw deflate at optimal level, then CRC-32 and ISIZE little-endian.
/// </summary>
public static class GzipCodec
{
    private const byte DefaultOsByte = 3;

    /// <summary>Parses a gzip header (including optional FEXTRA/FNAME/FCOMMENT/FHCRC fields). Returns <c>false</c> for non-gzip or truncated headers.</summary>
    public static bool TryReadHeader(ReadOnlySpan<byte> data, [NotNullWhen(true)] out GzipHeader? header)
    {
        header = null;
        if (data.Length < 10 || data[0] != 0x1F || data[1] != 0x8B || data[2] != 8)
        {
            return false;
        }

        var flags = data[3];
        var mtime = BinaryPrimitives.ReadUInt32LittleEndian(data[4..]);
        var xfl = data[8];
        var os = data[9];
        var position = 10;

        byte[]? extra = null;
        if ((flags & GzipHeader.FlagExtra) != 0)
        {
            if (position + 2 > data.Length)
            {
                return false;
            }

            var extraLength = BinaryPrimitives.ReadUInt16LittleEndian(data[position..]);
            position += 2;
            if (position + extraLength > data.Length)
            {
                return false;
            }

            extra = data.Slice(position, extraLength).ToArray();
            position += extraLength;
        }

        string? fileName = null;
        if ((flags & GzipHeader.FlagName) != 0 && !TryReadZeroTerminated(data, ref position, out fileName))
        {
            return false;
        }

        string? comment = null;
        if ((flags & GzipHeader.FlagComment) != 0 && !TryReadZeroTerminated(data, ref position, out comment))
        {
            return false;
        }

        if ((flags & GzipHeader.FlagHeaderCrc) != 0)
        {
            if (position + 2 > data.Length)
            {
                return false;
            }

            position += 2;
        }

        header = new GzipHeader(flags, mtime, xfl, os, extra, fileName, comment) { HeaderLength = position };
        return true;
    }

    /// <summary>Decompresses a complete gzip member; corrupt payloads, truncation and CRC mismatches throw <see cref="FormatException"/>.</summary>
    public static byte[] Decompress(ReadOnlySpan<byte> data)
    {
        if (!TryReadHeader(data, out _))
        {
            throw new FormatException("Data does not start with a valid gzip header.");
        }

        try
        {
            using var input = new MemoryStream(data.ToArray(), writable: false);
            using var gzip = new GZipStream(input, CompressionMode.Decompress);
            using var output = new MemoryStream();
            gzip.CopyTo(output);
            return output.ToArray();
        }
        catch (InvalidDataException exception)
        {
            throw new FormatException("gzip payload is corrupt: " + exception.Message, exception);
        }
    }

    /// <summary>
    /// Compresses <paramref name="payload"/> into a deterministic gzip member. When <paramref name="template"/>
    /// is given its MTIME and OS byte are preserved; all other header fields are fixed (FLG 0, XFL 0).
    /// </summary>
    public static byte[] Compress(ReadOnlySpan<byte> payload, GzipHeader? template = null)
    {
        using var output = new MemoryStream();
        Span<byte> header = stackalloc byte[10];
        header[0] = 0x1F;
        header[1] = 0x8B;
        header[2] = 8;
        header[3] = 0;
        BinaryPrimitives.WriteUInt32LittleEndian(header[4..], template?.MTime ?? 0);
        header[8] = 0;
        header[9] = template?.OsByte ?? DefaultOsByte;
        output.Write(header);

        using (var deflate = new DeflateStream(output, CompressionLevel.Optimal, leaveOpen: true))
        {
            deflate.Write(payload);
        }

        if (output.Length == 10)
        {
            // DeflateStream writes nothing for empty input; emit an empty final deflate block instead.
            output.Write([0x03, 0x00]);
        }

        Span<byte> trailer = stackalloc byte[8];
        BinaryPrimitives.WriteUInt32LittleEndian(trailer[..4], Crc32.Compute(payload));
        BinaryPrimitives.WriteUInt32LittleEndian(trailer[4..], unchecked((uint)payload.Length));
        output.Write(trailer);
        return output.ToArray();
    }

    private static bool TryReadZeroTerminated(ReadOnlySpan<byte> data, ref int position, out string? value)
    {
        var terminator = data[position..].IndexOf((byte)0);
        if (terminator < 0)
        {
            value = null;
            return false;
        }

        value = Encoding.Latin1.GetString(data.Slice(position, terminator));
        position += terminator + 1;
        return true;
    }
}
