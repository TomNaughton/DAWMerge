using System.IO.Compression;
using System.Text;
using ConflictResolutionEngine.Core.Abstractions;

namespace ConflictResolutionEngine.Native.Text;

/// <summary>
/// A lossless ZIP project container: the original entry order, timestamps, external
/// attributes and uncompressed entry bytes are preserved. XML text entries (notably
/// <c>project.xml</c>, stream id <c>"zip:project.xml"</c>) accept span splices; binary entries can be
/// replaced or appended for plugin-state files.
/// </summary>
public sealed class ZipProjectDocument : NativeDocument
{
    public const string DefaultFormatId = "zip";
    public const string DefaultContainerKind = "zip";
    public const string ProjectXmlEntryName = "project.xml";
    public const string ProjectXmlStreamId = "zip:" + ProjectXmlEntryName;
    public const int DefaultMaxEntries = 10_000;
    public const long DefaultMaxTotalUncompressed = 2L << 30;
    public const long DefaultMaxEntryUncompressed = 512L << 20;
    public const long DefaultMaxCompressionRatio = 250;
    public const long DefaultMinRatioCheckBytes = 64L * 1024;

    /// <summary>Fixed timestamp assigned to entries created by <see cref="AddEntry"/> (the ZIP epoch).</summary>
    public static readonly DateTimeOffset NewEntryTimestamp = new(1980, 1, 1, 0, 0, 0, TimeSpan.Zero);

    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private readonly ZipEntryDocument[] _entries;
    private readonly NativeTextStream[] _streams;

    public ZipProjectDocument(
        IReadOnlyList<ZipEntryDocument> entries,
        string formatId = DefaultFormatId,
        string containerKind = DefaultContainerKind)
    {
        ArgumentNullException.ThrowIfNull(entries);
        ArgumentException.ThrowIfNullOrEmpty(formatId);
        ArgumentException.ThrowIfNullOrEmpty(containerKind);
        _entries = [.. entries];
        foreach (var entry in _entries)
        {
            if (entry is null)
            {
                throw new ArgumentException("ZIP entries must not be null.", nameof(entries));
            }
        }

        FormatId = formatId;
        ContainerKind = containerKind;
        var streams = new List<NativeTextStream>();
        foreach (var entry in _entries)
        {
            if (entry.IsText)
            {
                streams.Add(new NativeTextStream(TextStreamId(entry.Name), entry.Text ?? string.Empty));
            }
        }

        _streams = streams.ToArray();
    }

    public override string FormatId { get; }

    public override string ContainerKind { get; }

    public IReadOnlyList<ZipEntryDocument> Entries => _entries;

    public override IReadOnlyList<NativeTextStream> Streams => _streams;

    /// <summary>Stream id for a text entry: <c>"zip:&lt;entry name&gt;"</c>.</summary>
    public static string TextStreamId(string entryName)
    {
        ArgumentException.ThrowIfNullOrEmpty(entryName);
        return "zip:" + entryName;
    }

    /// <summary>Returns the entry with the given name, or <c>null</c>.</summary>
    public ZipEntryDocument? TryGetEntry(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        var index = FindEntryIndex(name);
        return index < 0 ? null : _entries[index];
    }

    /// <summary>
    /// Decodes a ZIP archive with zip-bomb caps. Entry names are normalised (<c>\</c> to <c>/</c>) and
    /// rooted or relative (<c>..</c>, <c>.</c>, empty segment) names are rejected. Entries ending in
    /// <c>.xml</c> that decode as UTF-8 without NUL become text entries; <c>project.xml</c> is also
    /// parsed into a <see cref="LosslessXmlDocument"/>.
    /// </summary>
    public static ZipProjectDocument Decode(
        byte[] bytes,
        int maxEntries = DefaultMaxEntries,
        long maxTotalUncompressed = DefaultMaxTotalUncompressed,
        long maxEntryUncompressed = DefaultMaxEntryUncompressed,
        string formatId = DefaultFormatId,
        string containerKind = DefaultContainerKind,
        long maxCompressionRatio = DefaultMaxCompressionRatio)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        if (maxEntries <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maxEntries), maxEntries, "Maximum entry count must be positive.");
        }

        if (maxTotalUncompressed <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maxTotalUncompressed), maxTotalUncompressed, "Maximum total uncompressed size must be positive.");
        }

        if (maxEntryUncompressed <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maxEntryUncompressed), maxEntryUncompressed, "Maximum entry uncompressed size must be positive.");
        }

        if (maxCompressionRatio <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maxCompressionRatio), maxCompressionRatio, "Maximum compression ratio must be positive.");
        }

        var entries = new List<ZipEntryDocument>();
        var seenNames = new HashSet<string>(StringComparer.Ordinal);
        long totalBytes = 0;
        try
        {
            using var stream = new MemoryStream(bytes, writable: false);
            using var archive = new ZipArchive(stream, ZipArchiveMode.Read);
            if (archive.Entries.Count > maxEntries)
            {
                throw new FormatException($"ZIP contains {archive.Entries.Count} entries, exceeding the limit of {maxEntries}.");
            }

            foreach (var archiveEntry in archive.Entries)
            {
                var name = NormalizeEntryName(archiveEntry.FullName);
                if (!seenNames.Add(name))
                {
                    throw new FormatException($"ZIP contains duplicate entry '{name}'.");
                }

                if (archiveEntry.Length > maxEntryUncompressed)
                {
                    throw new FormatException($"ZIP entry '{name}' declares {archiveEntry.Length} uncompressed bytes, exceeding the limit of {maxEntryUncompressed}.");
                }

                if (archiveEntry.Length > DefaultMinRatioCheckBytes)
                {
                    var compressed = archiveEntry.CompressedLength <= 0 ? 1 : archiveEntry.CompressedLength;
                    if (archiveEntry.Length / compressed > maxCompressionRatio)
                    {
                        throw new FormatException(
                            $"ZIP entry '{name}' has a decompression ratio of {archiveEntry.Length / compressed}, exceeding the limit of {maxCompressionRatio}.");
                    }
                }

                var content = ReadEntryBytes(archiveEntry, name, maxEntryUncompressed);
                totalBytes = checked(totalBytes + content.Length);
                if (totalBytes > maxTotalUncompressed)
                {
                    throw new FormatException($"ZIP uncompressed content exceeds the limit of {maxTotalUncompressed} bytes.");
                }

                entries.Add(CreateEntry(name, content, archiveEntry, formatId, containerKind));
            }
        }
        catch (InvalidDataException exception)
        {
            throw new FormatException("ZIP archive is malformed: " + exception.Message, exception);
        }

        return new ZipProjectDocument(entries, formatId, containerKind);
    }

    public override ZipProjectDocument Apply(IReadOnlyList<TextSplice> splices)
    {
        ArgumentNullException.ThrowIfNull(splices);
        if (splices.Count == 0)
        {
            return this;
        }

        var byStream = new Dictionary<string, List<TextSplice>>(StringComparer.Ordinal);
        foreach (var splice in splices)
        {
            if (splice is null)
            {
                throw new ArgumentException("Splice entries must not be null.", nameof(splices));
            }

            if (!byStream.TryGetValue(splice.StreamId, out var list))
            {
                list = [];
                byStream.Add(splice.StreamId, list);
            }

            list.Add(splice);
        }

        var updated = new List<ZipEntryDocument>(_entries.Length);
        foreach (var entry in _entries)
        {
            if (entry.StreamId is { } streamId && byStream.Remove(streamId, out var entrySplices))
            {
                if (entry.Xml is not null)
                {
                    var patched = entry.Xml.Apply(entrySplices);
                    updated.Add(entry.WithText(patched.Text, patched));
                }
                else
                {
                    var text = TextSplicing.Apply(entry.Text ?? string.Empty, entrySplices, streamId);
                    updated.Add(entry.WithText(text, xml: null));
                }
            }
            else
            {
                updated.Add(entry);
            }
        }

        if (byStream.Count > 0)
        {
            var unknown = byStream.Keys.First();
            throw new ArgumentException($"Splice targets unknown stream '{unknown}'.", nameof(splices));
        }

        return new ZipProjectDocument(updated, FormatId, ContainerKind);
    }

    public override byte[] Encode()
    {
        return DeterministicZipWriter.Write(_entries);
    }

    /// <summary>Returns a copy with the named entry replaced by binary content (existing timestamp and attributes kept).</summary>
    public ZipProjectDocument ReplaceEntryBytes(string name, byte[] bytes)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(bytes);
        var normalized = NormalizeEntryName(name);
        var index = FindEntryIndex(normalized);
        if (index < 0)
        {
            throw new KeyNotFoundException($"ZIP entry '{normalized}' does not exist.");
        }

        var entries = new List<ZipEntryDocument>(_entries);
        var existing = entries[index];
        entries[index] = ZipEntryDocument.CreateBinary(existing.Name, bytes, existing.LastWriteTime, existing.ExternalAttributes);
        return new ZipProjectDocument(entries, FormatId, ContainerKind);
    }

    /// <summary>Returns a copy with a new binary entry appended at the end (deterministic timestamp, no attributes).</summary>
    public ZipProjectDocument AddEntry(string name, byte[] bytes)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(bytes);
        var normalized = NormalizeEntryName(name);
        if (FindEntryIndex(normalized) >= 0)
        {
            throw new ArgumentException($"ZIP entry '{normalized}' already exists.", nameof(name));
        }

        var entries = new List<ZipEntryDocument>(_entries)
        {
            ZipEntryDocument.CreateBinary(normalized, bytes, NewEntryTimestamp),
        };
        return new ZipProjectDocument(entries, FormatId, ContainerKind);
    }

    private int FindEntryIndex(string name)
    {
        for (var index = 0; index < _entries.Length; index++)
        {
            if (string.Equals(_entries[index].Name, name, StringComparison.Ordinal))
            {
                return index;
            }
        }

        return -1;
    }

    private static string NormalizeEntryName(string rawName)
    {
        if (string.IsNullOrEmpty(rawName))
        {
            throw new FormatException("ZIP entry name is empty.");
        }

        var normalized = rawName.Replace('\\', '/');
        if (normalized.StartsWith('/'))
        {
            throw new FormatException($"ZIP entry name '{rawName}' is rooted.");
        }

        if (normalized.Length >= 2 && normalized[1] == ':' && char.IsAsciiLetter(normalized[0]))
        {
            throw new FormatException($"ZIP entry name '{rawName}' is rooted.");
        }

        foreach (var segment in normalized.Split('/'))
        {
            if (segment.Length == 0)
            {
                throw new FormatException($"ZIP entry name '{rawName}' contains an empty path segment.");
            }

            if (segment == "." || segment == "..")
            {
                throw new FormatException($"ZIP entry name '{rawName}' contains a relative path segment.");
            }
        }

        return normalized;
    }

    private static byte[] ReadEntryBytes(ZipArchiveEntry archiveEntry, string name, long maxEntryUncompressed)
    {
        using var input = archiveEntry.Open();
        using var output = new MemoryStream();
        var buffer = new byte[81920];
        int read;
        while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
        {
            if (output.Length + read > maxEntryUncompressed)
            {
                throw new FormatException($"ZIP entry '{name}' expands beyond the limit of {maxEntryUncompressed} bytes.");
            }

            output.Write(buffer, 0, read);
        }

        return output.ToArray();
    }

    private static ZipEntryDocument CreateEntry(
        string name,
        byte[] content,
        ZipArchiveEntry archiveEntry,
        string formatId,
        string containerKind)
    {
        var lastWriteTime = archiveEntry.LastWriteTime;
        var externalAttributes = archiveEntry.ExternalAttributes;
        if (name.EndsWith(".xml", StringComparison.OrdinalIgnoreCase) && TryDecodeUtf8(content, out var text))
        {
            if (string.Equals(name, ProjectXmlEntryName, StringComparison.Ordinal))
            {
                var xml = LosslessXmlParser.Parse(text, ProjectXmlStreamId, formatId, containerKind);
                return ZipEntryDocument.CreateText(name, text, lastWriteTime, externalAttributes, xml);
            }

            return ZipEntryDocument.CreateText(name, text, lastWriteTime, externalAttributes);
        }

        return ZipEntryDocument.CreateBinary(name, content, lastWriteTime, externalAttributes);
    }

    private static bool TryDecodeUtf8(byte[] content, out string text)
    {
        try
        {
            text = StrictUtf8.GetString(content);
            return text.IndexOf('\0') < 0;
        }
        catch (DecoderFallbackException)
        {
            text = string.Empty;
            return false;
        }
    }
}
