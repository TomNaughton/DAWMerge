using System.Text;
using ConflictResolutionEngine.Core.Abstractions;
using ConflictResolutionEngine.Native.Codecs;
using ConflictResolutionEngine.Native.Text;

namespace ConflictResolutionEngine.Formats.Ableton;

/// <summary>
/// A decoded ALS document: the lossless XML text plus the gzip header template so re-encoding a
/// no-op document reproduces the original file bytes.
/// </summary>
public sealed class AlsDocument : NativeDocument
{
    private readonly LosslessXmlDocument _xml;

    public AlsDocument(LosslessXmlDocument xml, GzipHeader? header)
    {
        ArgumentNullException.ThrowIfNull(xml);
        _xml = xml;
        Header = header;
    }

    /// <summary>The lossless XML document whose stream id is <see cref="AlsCodec.StreamId"/>.</summary>
    public LosslessXmlDocument Xml => _xml;

    /// <summary>The gzip header template read during <see cref="AlsCodec.Decode"/>; <c>null</c> for synthesized documents.</summary>
    public GzipHeader? Header { get; }

    public override string FormatId => AlsCodec.FormatIdValue;

    public override string ContainerKind => AlsCodec.ContainerKind;

    public override IReadOnlyList<NativeTextStream> Streams => _xml.Streams;

    public override NativeDocument Apply(IReadOnlyList<TextSplice> splices)
    {
        ArgumentNullException.ThrowIfNull(splices);
        return new AlsDocument(_xml.Apply(splices), Header);
    }

    public override byte[] Encode()
    {
        return GzipCodec.Compress(Encoding.UTF8.GetBytes(_xml.Text), Header);
    }
}

/// <summary>
/// Codec for Ableton Live Set (<c>.als</c>) files: gzip-compressed XML with an <c>Ableton</c> root.
/// </summary>
public sealed class AlsCodec : IFormatCodec
{
    public const string FormatIdValue = "ableton.als";
    public const string StreamId = "als:xml";
    public const string ContainerKind = "gzip-xml";

    private const int SniffWindow = 4096;

    public string FormatId => FormatIdValue;

    public IReadOnlyList<string> Extensions { get; } = [".als"];

    public bool CanHandle(ReadOnlySpan<byte> bytes, string? fileName)
    {
        if (bytes.Length < 2 || bytes[0] != 0x1F || bytes[1] != 0x8B)
        {
            return false;
        }

        if (!GzipCodec.TryReadHeader(bytes, out _))
        {
            return false;
        }

        byte[] payload;
        try
        {
            payload = GzipCodec.Decompress(bytes);
        }
        catch (FormatException)
        {
            return false;
        }

        var text = Encoding.UTF8.GetString(payload);
        var window = text.Length > SniffWindow ? text[..SniffWindow] : text;
        return window.Contains("<Ableton", StringComparison.Ordinal);
    }

    public NativeDocument Decode(ReadOnlySpan<byte> bytes, string? fileName)
    {
        if (!GzipCodec.TryReadHeader(bytes, out var header))
        {
            throw new FormatException("ALS file is not a gzip stream.");
        }

        var payload = GzipCodec.Decompress(bytes);
        var text = Encoding.UTF8.GetString(payload);
        var xml = LosslessXmlParser.Parse(text, StreamId, FormatIdValue, ContainerKind);
        return new AlsDocument(xml, header);
    }

    public byte[] Encode(NativeDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        return document switch
        {
            AlsDocument als => als.Encode(),
            LosslessXmlDocument xml => GzipCodec.Compress(Encoding.UTF8.GetBytes(xml.Text), null),
            _ => throw new ArgumentException(
                $"Cannot encode '{document.GetType().Name}' with the ALS codec.",
                nameof(document)),
        };
    }
}
