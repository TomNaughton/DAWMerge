using System.Buffers.Binary;
using System.Text;

namespace ConflictResolutionEngine.PluginState.Vst3;

/// <summary>
/// Parser and canonical writer for the documented VST3 preset container. Validation is strict:
/// exact <c>VST3</c>/<c>List</c> ids, version 1, 32-byte ASCII class id, four printable ASCII chunk
/// ids, chunk ranges inside the file and outside the header and chunk list, no overlaps, at most
/// <see cref="Vst3PresetContainer.MaxChunks"/> chunks and a total size cap. Malformed input returns
/// <c>false</c> with a message and never throws.
/// </summary>
public static class Vst3PresetParser
{
    private const int ChunkEntrySize = 4 + 8 + 8;

    public static bool TryParse(byte[]? blob, out Vst3PresetContainer? container, out string? error)
    {
        return TryParse(blob, out container, out error, Vst3PresetContainer.MaxBlobBytes);
    }

    /// <summary>Parses a container with an explicit maximum blob size (defaults to <see cref="Vst3PresetContainer.MaxBlobBytes"/>).</summary>
    public static bool TryParse(byte[]? blob, out Vst3PresetContainer? container, out string? error, int maxBlobBytes)
    {
        container = null;
        error = null;
        if (maxBlobBytes <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maxBlobBytes), maxBlobBytes, "Maximum blob size must be positive.");
        }

        if (blob is null)
        {
            error = "preset bytes are missing";
            return false;
        }

        if (blob.Length > maxBlobBytes)
        {
            error = $"preset of {blob.Length} bytes exceeds the {maxBlobBytes}-byte cap";
            return false;
        }

        if (blob.Length < Vst3PresetContainer.HeaderSize)
        {
            error = $"preset is truncated ({blob.Length} bytes)";
            return false;
        }

        if (!HasId(blob.AsSpan(0, 4), "VST3"))
        {
            error = "missing 'VST3' header id";
            return false;
        }

        var version = BinaryPrimitives.ReadInt32LittleEndian(blob.AsSpan(4, 4));
        if (version != Vst3PresetContainer.SupportedVersion)
        {
            error = $"unsupported VST3 preset version {version}";
            return false;
        }

        var classIdBytes = blob.AsSpan(8, 32);
        if (!IsClassIdRange(classIdBytes))
        {
            error = "class id is not ASCII";
            return false;
        }

        var classId = Encoding.ASCII.GetString(classIdBytes);
        var listOffset = BinaryPrimitives.ReadInt64LittleEndian(blob.AsSpan(40, 8));
        if (listOffset < Vst3PresetContainer.HeaderSize || listOffset > blob.Length - 8)
        {
            error = $"chunk list offset {listOffset} is outside the file";
            return false;
        }

        var listStart = (int)listOffset;
        if (!HasId(blob.AsSpan(listStart, 4), "List"))
        {
            error = "missing 'List' chunk-list id";
            return false;
        }

        var count = BinaryPrimitives.ReadInt32LittleEndian(blob.AsSpan(listStart + 4, 4));
        if (count < 0 || count > Vst3PresetContainer.MaxChunks)
        {
            error = $"chunk count {count} is outside 0..{Vst3PresetContainer.MaxChunks}";
            return false;
        }

        var entriesStart = listOffset + 8;
        var listEnd = entriesStart + ((long)count * ChunkEntrySize);
        if (listEnd > blob.Length)
        {
            error = "chunk list is truncated";
            return false;
        }

        var chunks = new List<Vst3Chunk>(count);
        var seenIds = new HashSet<string>(StringComparer.Ordinal);
        var ranges = new List<(long Start, long End)>(count);
        long total = 0;
        for (var index = 0; index < count; index++)
        {
            var entry = entriesStart + ((long)index * ChunkEntrySize);
            var idSpan = blob.AsSpan((int)entry, 4);
            if (!IsAsciiRange(idSpan))
            {
                error = $"chunk entry {index} has an invalid id";
                return false;
            }

            var id = Encoding.ASCII.GetString(idSpan);
            if (!seenIds.Add(id))
            {
                error = $"duplicate chunk id '{id}'";
                return false;
            }

            var offset = BinaryPrimitives.ReadInt64LittleEndian(blob.AsSpan((int)entry + 4, 8));
            var size = BinaryPrimitives.ReadInt64LittleEndian(blob.AsSpan((int)entry + 12, 8));
            if (size < 0 || offset < Vst3PresetContainer.HeaderSize || offset > blob.Length - size)
            {
                error = $"chunk '{id}' range [{offset}, {offset + size}) is outside the data area";
                return false;
            }

            var end = offset + size;
            if (offset < listEnd && end > listStart)
            {
                error = $"chunk '{id}' overlaps the chunk list";
                return false;
            }

            for (var previous = 0; previous < ranges.Count; previous++)
            {
                var other = ranges[previous];
                if (offset < other.End && end > other.Start)
                {
                    error = $"chunk '{id}' overlaps chunk '{chunks[previous].Id}'";
                    return false;
                }
            }

            total += size;
            if (total > maxBlobBytes)
            {
                error = $"total chunk size {total} exceeds the {maxBlobBytes}-byte cap";
                return false;
            }

            ranges.Add((offset, end));
            chunks.Add(new Vst3Chunk(id, blob.AsSpan((int)offset, (int)size).ToArray()));
        }

        container = new Vst3PresetContainer(version, classId, chunks);
        return true;
    }

    /// <summary>Writes <paramref name="container"/> in the canonical layout: header, chunks from offset 48 in order, chunk list last.</summary>
    public static byte[] Write(Vst3PresetContainer container)
    {
        ArgumentNullException.ThrowIfNull(container);
        long dataSize = 0;
        foreach (var chunk in container.Chunks)
        {
            dataSize += chunk.Size;
        }

        var listOffset = Vst3PresetContainer.HeaderSize + dataSize;
        var listSize = 8 + ((long)container.Chunks.Count * ChunkEntrySize);
        var output = new byte[checked((int)(listOffset + listSize))];
        Encoding.ASCII.GetBytes("VST3", output.AsSpan(0, 4));
        BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(4, 4), container.Version);
        Encoding.ASCII.GetBytes(container.ClassId, output.AsSpan(8, 32));
        BinaryPrimitives.WriteInt64LittleEndian(output.AsSpan(40, 8), listOffset);
        var cursor = (long)Vst3PresetContainer.HeaderSize;
        foreach (var chunk in container.Chunks)
        {
            chunk.Data.CopyTo(output.AsSpan((int)cursor, chunk.Size));
            cursor += chunk.Size;
        }

        Encoding.ASCII.GetBytes("List", output.AsSpan((int)listOffset, 4));
        BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan((int)listOffset + 4, 4), container.Chunks.Count);
        var entry = listOffset + 8;
        cursor = Vst3PresetContainer.HeaderSize;
        foreach (var chunk in container.Chunks)
        {
            Encoding.ASCII.GetBytes(chunk.Id, output.AsSpan((int)entry, 4));
            BinaryPrimitives.WriteInt64LittleEndian(output.AsSpan((int)entry + 4, 8), cursor);
            BinaryPrimitives.WriteInt64LittleEndian(output.AsSpan((int)entry + 12, 8), chunk.Size);
            cursor += chunk.Size;
            entry += ChunkEntrySize;
        }

        return output;
    }

    internal static bool IsValidChunkId(string? id)
    {
        if (id is null || id.Length != 4)
        {
            return false;
        }

        foreach (var character in id)
        {
            if (character < 0x20 || character > 0x7E)
            {
                return false;
            }
        }

        return true;
    }

    private static bool HasId(ReadOnlySpan<byte> bytes, string expected)
    {
        if (bytes.Length != expected.Length)
        {
            return false;
        }

        for (var index = 0; index < expected.Length; index++)
        {
            if (bytes[index] != (byte)expected[index])
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsAsciiRange(ReadOnlySpan<byte> bytes)
    {
        foreach (var value in bytes)
        {
            if (value < 0x20 || value > 0x7E)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// The 32-byte class id is an ASCII fixed-width string: printable characters, optionally NUL-padded.
    /// </summary>
    private static bool IsClassIdRange(ReadOnlySpan<byte> bytes)
    {
        foreach (var value in bytes)
        {
            if (value != 0 && (value < 0x20 || value > 0x7E))
            {
                return false;
            }
        }

        return true;
    }
}
