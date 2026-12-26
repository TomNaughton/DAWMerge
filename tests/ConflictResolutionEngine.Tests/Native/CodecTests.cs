using System.Text;
using ConflictResolutionEngine.Native.Codecs;

namespace ConflictResolutionEngine.Tests.Native;

public sealed class CodecTests
{
    [Fact]
    public void HexLines_RoundTrip_AndWrap()
    {
        byte[] data = [0x00, 0x0F, 0xAB, 0xCD, 0xEF, 0x12, 0x34, 0x56];
        var encoded = HexLinesCodec.Encode(data, wrapChars: 8);

        Assert.Equal("000FABCD\nEF123456", encoded);
        Assert.Equal(data, HexLinesCodec.Decode(encoded));
        Assert.Equal("  000FABCD\n  EF123456", HexLinesCodec.Encode(data, wrapChars: 8, indent: "  "));
        Assert.Equal("000FABCDEF123456", HexLinesCodec.Encode(data, wrapChars: 64));
        Assert.Equal(string.Empty, HexLinesCodec.Encode([]));
        Assert.Empty(HexLinesCodec.Decode(" \n\t "));

        Assert.Equal(data, HexLinesCodec.Decode(" 00 0f\n ab CD\r\n\tef 123456 "));
        Assert.Throws<FormatException>(() => HexLinesCodec.Decode("0"));
        Assert.Throws<FormatException>(() => HexLinesCodec.Decode("GG"));
        Assert.Throws<ArgumentOutOfRangeException>(() => HexLinesCodec.Encode(data, wrapChars: 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => HexLinesCodec.Encode(data, wrapChars: 7));
    }

    [Fact]
    public void Base64Lines_RoundTrip_AndWrap()
    {
        var hello = Base64LinesCodec.Encode("hello world"u8.ToArray(), lineWidth: 8, indent: "  ");

        Assert.Equal("  aGVsbG8g\n  d29ybGQ=", hello);
        Assert.Equal("hello world"u8.ToArray(), Base64LinesCodec.Decode(hello));

        var data = Encoding.UTF8.GetBytes("hello world, this is a synthetic plugin state payload");
        var encoded = Base64LinesCodec.Encode(data, lineWidth: 16, indent: "  ");
        foreach (var line in encoded.Split('\n'))
        {
            Assert.StartsWith("  ", line, StringComparison.Ordinal);
            Assert.True(line.Length - 2 <= 16);
        }

        Assert.Equal(data, Base64LinesCodec.Decode(encoded));
        Assert.Equal(data, Base64LinesCodec.Decode(encoded.Split('\n').Select(static line => " " + line + "\t")));
        Assert.Equal(string.Empty, Base64LinesCodec.Encode([]));
        Assert.Empty(Base64LinesCodec.Decode(" \n "));

        Assert.Throws<FormatException>(() => Base64LinesCodec.Decode("abc"));
        Assert.Throws<FormatException>(() => Base64LinesCodec.Decode("ab$d"));
        Assert.Throws<ArgumentOutOfRangeException>(() => Base64LinesCodec.Encode(data, lineWidth: 0));
    }

    [Fact]
    public void Crc32_MatchesKnownVectors_AndIncrementalUpdate()
    {
        Assert.Equal(0u, Crc32.Compute([]));
        Assert.Equal(0xCBF43926u, Crc32.Compute(Encoding.ASCII.GetBytes("123456789")));

        var fox = Encoding.ASCII.GetBytes("The quick brown fox jumps over the lazy dog");
        Assert.Equal(0x414FA339u, Crc32.Compute(fox));

        var partial = Crc32.Update(0u, fox.AsSpan(0, 10));
        Assert.Equal(Crc32.Compute(fox), Crc32.Update(partial, fox.AsSpan(10)));
    }

    [Fact]
    public void Zlib_RoundTrip_AndRejectsInvalidStreams()
    {
        var payload = Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat("synthetic-state-", 100)));
        Assert.True(ZlibCodec.TryCompress(payload, out var compressed));
        Assert.True(ZlibCodec.TryDecompress(compressed, out var inflated));
        Assert.Equal(payload, inflated);

        Assert.True(ZlibCodec.TryDecompress(ZlibCodec.Compress([]), out var empty));
        Assert.Empty(empty);

        Assert.False(ZlibCodec.TryDecompress([], out _));
        Assert.False(ZlibCodec.TryDecompress([0x78], out _));
        Assert.False(ZlibCodec.TryDecompress([0x00, 0x00, 0x00, 0x00], out _));
        Assert.False(ZlibCodec.TryDecompress(compressed.AsSpan(0, compressed.Length - 3), out _));

        var corrupt = compressed.ToArray();
        corrupt[^1] ^= 0xFF;
        Assert.False(ZlibCodec.TryDecompress(corrupt, out _));

        Assert.False(ZlibCodec.TryDecompress(compressed, out _, maxOut: 16));

        var withDictionary = compressed.ToArray();
        withDictionary[1] = (byte)((withDictionary[1] | 0x20) & 0xE0);
        var remainder = ((withDictionary[0] << 8) | withDictionary[1]) % 31;
        if (remainder != 0)
        {
            withDictionary[1] += (byte)(31 - remainder);
        }

        Assert.False(ZlibCodec.TryDecompress(withDictionary, out _));
        Assert.Throws<ArgumentOutOfRangeException>(() => ZlibCodec.TryDecompress(compressed, out _, maxOut: 0));
    }
}
