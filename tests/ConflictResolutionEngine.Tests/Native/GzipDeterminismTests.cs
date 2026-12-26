using System.Buffers.Binary;
using System.Text;
using ConflictResolutionEngine.Native.Codecs;

namespace ConflictResolutionEngine.Tests.Native;

public sealed class GzipDeterminismTests
{
    [Fact]
    public void RoundTrip_PreservesPayload()
    {
        var payload = Encoding.UTF8.GetBytes(
            string.Concat(Enumerable.Repeat("<Ableton><LiveSet><Tracks/></LiveSet></Ableton>", 40)));

        var compressed = GzipCodec.Compress(payload);

        Assert.Equal(payload, GzipCodec.Decompress(compressed));
        Assert.Empty(GzipCodec.Decompress(GzipCodec.Compress([])));
    }

    [Fact]
    public void Compress_IsDeterministic_ForSameInput()
    {
        var payload = Encoding.UTF8.GetBytes(new string('x', 5000) + "abc");
        var template = new GzipHeader(0, 0x11223344, 0, 3, null, null, null);

        Assert.Equal(GzipCodec.Compress(payload), GzipCodec.Compress(payload));
        Assert.Equal(GzipCodec.Compress(payload, template), GzipCodec.Compress(payload, template));
    }

    [Fact]
    public void Compress_PreservesTemplateMTimeAndOs_WithFixedHeaderFlags()
    {
        var templateBytes = BuildHeader(Payload: false, mtime: 0x11223344, xfl: 2, os: 3, flags: 0);
        Assert.True(GzipCodec.TryReadHeader(templateBytes, out var template));
        Assert.Equal(0x11223344u, template.MTime);
        Assert.Equal((byte)3, template.OsByte);

        var payload = Encoding.UTF8.GetBytes("payload");
        var compressed = GzipCodec.Compress(payload, template);

        Assert.True(GzipCodec.TryReadHeader(compressed, out var header));
        Assert.Equal((byte)0, header.Flags);
        Assert.Equal((byte)0, header.XFlags);
        Assert.Equal(0x11223344u, header.MTime);
        Assert.Equal((byte)3, header.OsByte);
        Assert.Null(header.Extra);
        Assert.Null(header.FileName);
        Assert.Null(header.Comment);
        Assert.Equal(10, header.HeaderLength);
        Assert.Equal(payload, GzipCodec.Decompress(compressed));
        Assert.Equal(compressed, GzipCodec.Compress(payload, template));
    }

    [Fact]
    public void TryReadHeader_ParsesOptionalFields()
    {
        var bytes = BuildHeader(
            Payload: false,
            mtime: 0xAABBCCDD,
            xfl: 2,
            os: 0xFF,
            flags: GzipHeader.FlagHeaderCrc | GzipHeader.FlagExtra | GzipHeader.FlagName | GzipHeader.FlagComment,
            extra: [1, 2, 3],
            fileName: "file.als",
            comment: "a comment",
            headerCrc: true);

        Assert.True(GzipCodec.TryReadHeader(bytes, out var header));
        Assert.Equal(0xAABBCCDDu, header.MTime);
        Assert.Equal((byte)2, header.XFlags);
        Assert.Equal((byte)0xFF, header.OsByte);
        byte[] expectedExtra = [1, 2, 3];
        Assert.Equal(expectedExtra, header.Extra);
        Assert.Equal("file.als", header.FileName);
        Assert.Equal("a comment", header.Comment);
        Assert.Equal(bytes.Length, header.HeaderLength);
    }

    [Fact]
    public void TryReadHeader_ReturnsFalseForNonGzipAndTruncatedHeaders()
    {
        Assert.False(GzipCodec.TryReadHeader([], out _));
        Assert.False(GzipCodec.TryReadHeader("PK\u0003\u0004not gzip"u8, out _));

        var valid = GzipCodec.Compress("hi"u8);
        Assert.False(GzipCodec.TryReadHeader(valid.AsSpan(0, 8), out _));

        var withName = BuildHeader(Payload: false, mtime: 0, xfl: 0, os: 3, flags: GzipHeader.FlagName, fileName: "x");
        Assert.False(GzipCodec.TryReadHeader(withName.AsSpan(0, withName.Length - 2), out _));

        Assert.Throws<FormatException>(() => GzipCodec.Decompress("not gzip"u8));
    }

    [Fact]
    public void Decompress_ThrowsOnCrcMismatch()
    {
        var compressed = GzipCodec.Compress("the quick brown fox"u8);
        compressed[^5] ^= 0xFF;

        var exception = Assert.Throws<FormatException>(() => GzipCodec.Decompress(compressed));
        Assert.Contains("corrupt", exception.Message, StringComparison.OrdinalIgnoreCase);
    }

    private static byte[] BuildHeader(
        bool Payload,
        uint mtime,
        byte xfl,
        byte os,
        byte flags,
        byte[]? extra = null,
        string? fileName = null,
        string? comment = null,
        bool headerCrc = false)
    {
        var bytes = new List<byte> { 0x1F, 0x8B, 8, flags };
        Span<byte> buffer = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(buffer, mtime);
        bytes.AddRange(buffer.ToArray());
        bytes.Add(xfl);
        bytes.Add(os);

        if (extra is not null)
        {
            bytes.AddRange([(byte)(extra.Length & 0xFF), (byte)(extra.Length >> 8)]);
            bytes.AddRange(extra);
        }

        if (fileName is not null)
        {
            bytes.AddRange(Encoding.Latin1.GetBytes(fileName));
            bytes.Add(0);
        }

        if (comment is not null)
        {
            bytes.AddRange(Encoding.Latin1.GetBytes(comment));
            bytes.Add(0);
        }

        if (headerCrc)
        {
            bytes.AddRange([0x34, 0x12]);
        }

        if (Payload)
        {
            bytes.AddRange(GzipCodec.Compress("payload"u8).Skip(10));
        }

        return bytes.ToArray();
    }
}
