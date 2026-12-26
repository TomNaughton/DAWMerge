using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;
using ConflictResolutionEngine.Core.Json;

namespace ConflictResolutionEngine.Core.Model;

/// <summary>
/// A 32-byte SHA-256 digest. <see cref="ToString"/> emits lower-case hex; <see cref="ShortHex"/>
/// is the first 12 characters.
/// </summary>
[JsonConverter(typeof(ContentHashJsonConverter))]
public readonly struct ContentHash : IEquatable<ContentHash>
{
    public const int ByteLength = 32;
    public const int ShortHexLength = 12;

    private static readonly byte[] ZeroBytes = new byte[ByteLength];

    private readonly byte[]? _bytes;

    private ContentHash(byte[] bytes)
    {
        _bytes = bytes;
    }

    public static ContentHash Of(ReadOnlySpan<byte> data)
    {
        return new ContentHash(SHA256.HashData(data));
    }

    public static ContentHash OfString(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return Of(Encoding.UTF8.GetBytes(text));
    }

    public static ContentHash OfStream(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        return new ContentHash(SHA256.HashData(stream));
    }

    public static bool TryParseHex(string? hex, out ContentHash hash)
    {
        hash = default;
        if (hex is null || hex.Length != ByteLength * 2)
        {
            return false;
        }

        byte[] bytes;
        try
        {
            bytes = Convert.FromHexString(hex);
        }
        catch (FormatException)
        {
            return false;
        }

        if (bytes.Length != ByteLength)
        {
            return false;
        }

        hash = new ContentHash(bytes);
        return true;
    }

    public static ContentHash ParseHex(string hex)
    {
        ArgumentNullException.ThrowIfNull(hex);
        if (!TryParseHex(hex, out var hash))
        {
            throw new FormatException($"'{hex}' is not a {ByteLength * 2}-character hexadecimal SHA-256 hash.");
        }

        return hash;
    }

    public ReadOnlySpan<byte> AsSpan()
    {
        return _bytes ?? ZeroBytes;
    }

    public byte[] ToArray()
    {
        return AsSpan().ToArray();
    }

    public string ShortHex => ToString()[..ShortHexLength];

    public bool Equals(ContentHash other)
    {
        return AsSpan().SequenceEqual(other.AsSpan());
    }

    public override bool Equals(object? obj)
    {
        return obj is ContentHash other && Equals(other);
    }

    public override int GetHashCode()
    {
        var span = AsSpan();
        var hash = new HashCode();
        hash.Add(BinaryPrimitives.ReadInt32LittleEndian(span));
        hash.Add(BinaryPrimitives.ReadInt32LittleEndian(span[4..]));
        hash.Add(BinaryPrimitives.ReadInt32LittleEndian(span[8..]));
        hash.Add(BinaryPrimitives.ReadInt32LittleEndian(span[12..]));
        hash.Add(BinaryPrimitives.ReadInt32LittleEndian(span[16..]));
        hash.Add(BinaryPrimitives.ReadInt32LittleEndian(span[20..]));
        hash.Add(BinaryPrimitives.ReadInt32LittleEndian(span[24..]));
        hash.Add(BinaryPrimitives.ReadInt32LittleEndian(span[28..]));
        return hash.ToHashCode();
    }

    public override string ToString()
    {
        return Convert.ToHexStringLower(AsSpan());
    }

    public static bool operator ==(ContentHash left, ContentHash right) => left.Equals(right);

    public static bool operator !=(ContentHash left, ContentHash right) => !left.Equals(right);
}
