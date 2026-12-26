using System.Text;

namespace ConflictResolutionEngine.Native.Text;

/// <summary>
/// One entry of a <see cref="ZipProjectDocument"/>. Text entries (XML streams) expose <see cref="Text"/>
/// and optionally a parsed <see cref="Xml"/> document; binary entries expose their uncompressed
/// <see cref="Bytes"/>. Order, timestamps and external attributes are preserved through re-encoding.
/// </summary>
public sealed class ZipEntryDocument
{
    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

    private ZipEntryDocument(
        string name,
        DateTimeOffset lastWriteTime,
        int externalAttributes,
        bool isText,
        string? text,
        byte[]? bytes,
        LosslessXmlDocument? xml)
    {
        Name = name;
        LastWriteTime = lastWriteTime;
        ExternalAttributes = externalAttributes;
        IsText = isText;
        Text = text;
        Bytes = bytes;
        Xml = xml;
    }

    public string Name { get; }

    public DateTimeOffset LastWriteTime { get; }

    public int ExternalAttributes { get; }

    public bool IsText { get; }

    public string? Text { get; }

    public byte[]? Bytes { get; }

    /// <summary>Parsed lossless XML document when this entry is an XML text stream that was parsed (for example <c>project.xml</c>).</summary>
    public LosslessXmlDocument? Xml { get; }

    /// <summary>Stream id used for splices: <c>"zip:&lt;entry name&gt;"</c> for text entries, otherwise <c>null</c>.</summary>
    public string? StreamId => IsText ? ZipProjectDocument.TextStreamId(Name) : null;

    public static ZipEntryDocument CreateText(
        string name,
        string text,
        DateTimeOffset lastWriteTime,
        int externalAttributes = 0,
        LosslessXmlDocument? xml = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        ArgumentNullException.ThrowIfNull(text);
        if (xml is not null && !string.Equals(xml.Text, text, StringComparison.Ordinal))
        {
            throw new ArgumentException("XML document text must match the entry text.", nameof(xml));
        }

        return new ZipEntryDocument(name, lastWriteTime, externalAttributes, isText: true, text, bytes: null, xml);
    }

    public static ZipEntryDocument CreateBinary(
        string name,
        byte[] bytes,
        DateTimeOffset lastWriteTime,
        int externalAttributes = 0)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        ArgumentNullException.ThrowIfNull(bytes);
        return new ZipEntryDocument(name, lastWriteTime, externalAttributes, isText: false, text: null, [.. bytes], xml: null);
    }

    internal byte[] GetContentBytes()
    {
        if (IsText)
        {
            return Utf8.GetBytes(Text ?? string.Empty);
        }

        return Bytes ?? [];
    }

    internal ZipEntryDocument WithText(string text, LosslessXmlDocument? xml)
    {
        return new ZipEntryDocument(Name, LastWriteTime, ExternalAttributes, isText: true, text, bytes: null, xml);
    }
}
