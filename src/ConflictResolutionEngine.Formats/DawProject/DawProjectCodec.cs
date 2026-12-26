using System.IO.Compression;
using ConflictResolutionEngine.Core.Abstractions;
using ConflictResolutionEngine.Native.Text;

namespace ConflictResolutionEngine.Formats.DawProject;

/// <summary>
/// Codec for DAWproject files (<c>.dawproject</c>): a ZIP archive containing <c>project.xml</c>
/// (parsed losslessly, stream id <c>zip:project.xml</c>), <c>metadata.xml</c>, media and plugin state
/// entries preserved untouched. A no-op decode/encode round-trip reproduces the archive bytes.
/// </summary>
public sealed class DawProjectCodec : IFormatCodec
{
    public const string FormatIdValue = "dawproject";
    public const string StreamId = ZipProjectDocument.ProjectXmlStreamId;
    public const string ContainerKind = "zip";

    public string FormatId => FormatIdValue;

    public IReadOnlyList<string> Extensions { get; } = [".dawproject"];

    public bool CanHandle(ReadOnlySpan<byte> bytes, string? fileName)
    {
        if (bytes.Length < 4 || bytes[0] != 0x50 || bytes[1] != 0x4B || bytes[2] != 0x03 || bytes[3] != 0x04)
        {
            return false;
        }

        try
        {
            using var stream = new MemoryStream(bytes.ToArray(), writable: false);
            using var archive = new ZipArchive(stream, ZipArchiveMode.Read);
            return archive.Entries.Any(static entry =>
                string.Equals(entry.FullName, ZipProjectDocument.ProjectXmlEntryName, StringComparison.Ordinal));
        }
        catch (InvalidDataException)
        {
            return false;
        }
    }

    public NativeDocument Decode(ReadOnlySpan<byte> bytes, string? fileName)
    {
        var document = ZipProjectDocument.Decode(bytes.ToArray(), formatId: FormatIdValue, containerKind: ContainerKind);
        if (document.TryGetEntry(ZipProjectDocument.ProjectXmlEntryName)?.Xml is null)
        {
            throw new FormatException("DAWproject archive has no project.xml entry.");
        }

        return document;
    }

    public byte[] Encode(NativeDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        return document switch
        {
            ZipProjectDocument zip => zip.Encode(),
            _ => throw new ArgumentException(
                $"Cannot encode '{document.GetType().Name}' with the DAWproject codec.",
                nameof(document)),
        };
    }
}
