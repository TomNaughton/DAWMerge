using System.Text;
using ConflictResolutionEngine.Core.Abstractions;
using ConflictResolutionEngine.Native.Text;

namespace ConflictResolutionEngine.Formats.Reaper;

/// <summary>
/// Codec for REAPER project files (<c>.rpp</c>): plain UTF-8 chunk text whose root is a
/// <c>&lt;REAPER_PROJECT</c> chunk. The lossless chunk document preserves the BOM, line endings
/// and every raw line through spans, so a no-op encode reproduces the input byte for byte.
/// </summary>
public sealed class RppCodec : IFormatCodec
{
    public const string FormatIdValue = "reaper.rpp";
    public const string StreamId = "rpp:text";
    public const string ContainerKind = "rpp-text";

    private static readonly byte[] ProjectPrefix = Encoding.ASCII.GetBytes("<REAPER_PROJECT");

    public string FormatId => FormatIdValue;

    public IReadOnlyList<string> Extensions { get; } = [".rpp"];

    public bool CanHandle(ReadOnlySpan<byte> bytes, string? fileName)
    {
        var start = HasUtf8Bom(bytes) ? 3 : 0;
        while (start < bytes.Length && IsTextWhitespace(bytes[start]))
        {
            start++;
        }

        return bytes.Length - start >= ProjectPrefix.Length
            && bytes[start..(start + ProjectPrefix.Length)].SequenceEqual(ProjectPrefix);
    }

    public NativeDocument Decode(ReadOnlySpan<byte> bytes, string? fileName)
    {
        var text = Encoding.UTF8.GetString(bytes);
        var document = LosslessChunkParser.Parse(text, StreamId, FormatIdValue, ContainerKind);
        if (!document.Nodes.OfType<RppChunkNode>().Any(static chunk => string.Equals(chunk.Token, "REAPER_PROJECT", StringComparison.Ordinal)))
        {
            throw new FormatException("RPP text does not contain a <REAPER_PROJECT> chunk.");
        }

        return document;
    }

    public byte[] Encode(NativeDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        return document switch
        {
            LosslessChunkDocument chunk => chunk.Encode(),
            _ => throw new ArgumentException(
                $"Cannot encode '{document.GetType().Name}' with the RPP codec.",
                nameof(document)),
        };
    }

    private static bool HasUtf8Bom(ReadOnlySpan<byte> bytes)
    {
        return bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF;
    }

    private static bool IsTextWhitespace(byte value)
    {
        return value is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n';
    }
}
