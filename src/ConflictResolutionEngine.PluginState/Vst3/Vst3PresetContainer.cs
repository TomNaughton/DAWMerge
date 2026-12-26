using ConflictResolutionEngine.Core.Model;

namespace ConflictResolutionEngine.PluginState.Vst3;

/// <summary>One documented VST3 preset chunk: a four-character id and opaque bytes that are never interpreted.</summary>
public sealed record Vst3Chunk(string Id, byte[] Data)
{
    public int Size => Data.Length;

    public ContentHash Hash => ContentHash.Of(Data);
}

/// <summary>
/// A parsed VST3 <c>.vstpreset</c> container as publicly documented in <c>vstpresetfile.h</c>: a
/// 48-byte header (<c>VST3</c>, int32 version 1, 32-byte ASCII class id, int64 chunk-list offset),
/// independent opaque chunks and a <c>List</c> chunk table. <see cref="ToBytes"/> emits the canonical
/// layout (header, chunks back-to-back from offset 48 in original order, chunk list at the end).
/// </summary>
public sealed class Vst3PresetContainer
{
    public const int HeaderSize = 48;
    public const int SupportedVersion = 1;
    public const int MaxChunks = 128;
    public const int MaxBlobBytes = 64 << 20;

    private readonly Vst3Chunk[] _chunks;

    public Vst3PresetContainer(int version, string classId, IReadOnlyList<Vst3Chunk> chunks)
    {
        ArgumentNullException.ThrowIfNull(classId);
        ArgumentNullException.ThrowIfNull(chunks);
        if (version != SupportedVersion)
        {
            throw new ArgumentOutOfRangeException(nameof(version), version, $"Only VST3 preset version {SupportedVersion} is supported.");
        }

        if (classId.Length != 32 || !IsPrintableAscii(classId))
        {
            throw new ArgumentException("The VST3 class id must be exactly 32 printable ASCII characters.", nameof(classId));
        }

        if (chunks.Count > MaxChunks)
        {
            throw new ArgumentException($"A VST3 preset holds at most {MaxChunks} chunks.", nameof(chunks));
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var copy = new Vst3Chunk[chunks.Count];
        for (var index = 0; index < chunks.Count; index++)
        {
            var chunk = chunks[index]
                ?? throw new ArgumentException("Chunks must not be null.", nameof(chunks));
            if (!Vst3PresetParser.IsValidChunkId(chunk.Id))
            {
                throw new ArgumentException($"Chunk id '{chunk.Id}' is not four printable ASCII characters.", nameof(chunks));
            }

            if (!seen.Add(chunk.Id))
            {
                throw new ArgumentException($"Duplicate chunk id '{chunk.Id}'.", nameof(chunks));
            }

            copy[index] = chunk;
        }

        Version = version;
        ClassId = classId;
        _chunks = copy;
    }

    /// <summary>The container version (always 1).</summary>
    public int Version { get; }

    /// <summary>The 32-character ASCII class id of the VST3 component described by this preset.</summary>
    public string ClassId { get; }

    /// <summary>The chunks in file order.</summary>
    public IReadOnlyList<Vst3Chunk> Chunks => _chunks;

    /// <summary>Returns the chunk with the given id, or <c>null</c>.</summary>
    public Vst3Chunk? FindChunk(string id)
    {
        ArgumentNullException.ThrowIfNull(id);
        foreach (var chunk in _chunks)
        {
            if (string.Equals(chunk.Id, id, StringComparison.Ordinal))
            {
                return chunk;
            }
        }

        return null;
    }

    /// <summary>
    /// Parses and validates a documented VST3 preset container. Malformed input returns <c>false</c>
    /// with a message and never throws.
    /// </summary>
    public static bool TryParse(byte[]? blob, out Vst3PresetContainer? container, out string? error)
    {
        return Vst3PresetParser.TryParse(blob, out container, out error);
    }

    /// <summary>Writes the container in the canonical layout (chunks from offset 48 in order, chunk list last).</summary>
    public byte[] ToBytes()
    {
        return Vst3PresetParser.Write(this);
    }

    internal static bool IsPrintableAscii(string text)
    {
        foreach (var character in text)
        {
            if (character != '\0' && (character < 0x20 || character > 0x7E))
            {
                return false;
            }
        }

        return true;
    }
}
