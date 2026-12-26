using System.IO.Compression;

namespace ConflictResolutionEngine.Native.Text;

/// <summary>
/// Writes a deterministic ZIP container: entries in the given order, original timestamps and external
/// attributes preserved, no extra fields, UTF-8 names, optimal deflate, and a seekable output stream
/// (no data descriptors). Untouched entries are re-deflated from their uncompressed bytes.
/// </summary>
public static class DeterministicZipWriter
{
    public static byte[] Write(IReadOnlyList<ZipEntryDocument> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        using var buffer = new MemoryStream();
        using (var archive = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var entry in entries)
            {
                ArgumentNullException.ThrowIfNull(entry);
                var zipEntry = archive.CreateEntry(entry.Name, CompressionLevel.Optimal);
                zipEntry.LastWriteTime = entry.LastWriteTime;
                zipEntry.ExternalAttributes = entry.ExternalAttributes;
                var content = entry.GetContentBytes();
                using var target = zipEntry.Open();
                target.Write(content, 0, content.Length);
            }
        }

        return buffer.ToArray();
    }
}
