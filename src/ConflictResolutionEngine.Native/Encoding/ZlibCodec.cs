using System.Buffers.Binary;
using System.IO.Compression;

namespace ConflictResolutionEngine.Native.Codecs;

/// <summary>zlib container codec: validates the CMF/FLG header and inflates with <see cref="ZLibStream"/>.</summary>
public static class ZlibCodec
{
    /// <summary>Default inflate cap: 1 GiB.</summary>
    public const int DefaultMaxOutputBytes = 1 << 30;

    /// <summary>
    /// Attempts to inflate a zlib stream. Returns <c>false</c> (and an empty output) when the header is
    /// invalid, a preset dictionary is requested, the payload is corrupt or truncated, or the output
    /// would exceed <paramref name="maxOut"/> bytes.
    /// </summary>
    public static bool TryDecompress(ReadOnlySpan<byte> data, out byte[] inflated, int maxOut = DefaultMaxOutputBytes)
    {
        inflated = [];
        if (maxOut <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maxOut), maxOut, "Maximum output size must be positive.");
        }

        if (data.Length < 2)
        {
            return false;
        }

        var cmf = data[0];
        var flg = data[1];
        if ((cmf & 0x0F) != 8)
        {
            return false;
        }

        if ((cmf >> 4) > 7)
        {
            return false;
        }

        if (((cmf << 8) | flg) % 31 != 0)
        {
            return false;
        }

        if ((flg & 0x20) != 0)
        {
            return false;
        }

        try
        {
            using var input = new MemoryStream(data.ToArray(), writable: false);
            using var zlib = new ZLibStream(input, CompressionMode.Decompress);
            using var output = new MemoryStream();
            var buffer = new byte[81920];
            int read;
            while ((read = zlib.Read(buffer, 0, buffer.Length)) > 0)
            {
                if (output.Length + read > maxOut)
                {
                    return false;
                }

                output.Write(buffer, 0, read);
            }

            inflated = output.ToArray();
            if (data.Length < 6 || BinaryPrimitives.ReadUInt32BigEndian(data[^4..]) != Adler32(inflated))
            {
                // Truncated or corrupted Adler-32 trailer.
                inflated = [];
                return false;
            }

            return true;
        }
        catch (InvalidDataException)
        {
            return false;
        }
    }

    /// <summary>Compresses <paramref name="data"/> into a zlib stream (optimal deflate).</summary>
    public static byte[] Compress(ReadOnlySpan<byte> data)
    {
        using var output = new MemoryStream();
        using (var zlib = new ZLibStream(output, CompressionLevel.Optimal, leaveOpen: true))
        {
            zlib.Write(data);
        }

        if (output.Length == 0)
        {
            // ZLibStream writes nothing for empty input; emit a valid empty zlib stream instead.
            return [0x78, 0x9C, 0x03, 0x00, 0x00, 0x00, 0x00, 0x01];
        }

        return output.ToArray();
    }

    /// <summary>Attempts compression; provided for symmetry with <see cref="TryDecompress"/>.</summary>
    public static bool TryCompress(ReadOnlySpan<byte> data, out byte[] compressed)
    {
        compressed = Compress(data);
        return true;
    }

    private static uint Adler32(ReadOnlySpan<byte> data)
    {
        const uint Modulus = 65521;
        uint low = 1;
        uint high = 0;
        foreach (var value in data)
        {
            low = (low + value) % Modulus;
            high = (high + low) % Modulus;
        }

        return (high << 16) | low;
    }
}
