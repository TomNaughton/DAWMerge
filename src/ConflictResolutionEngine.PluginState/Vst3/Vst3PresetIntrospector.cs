using ConflictResolutionEngine.Core.Model;

namespace ConflictResolutionEngine.PluginState.Vst3;

/// <summary>Identity, size and hash of one documented VST3 preset chunk.</summary>
public sealed record Vst3ChunkInfo(string Id, int Size, ContentHash Hash);

/// <summary>
/// Chunk-level introspection of a VST3 preset: chunk ids, sizes and hashes only. It never claims
/// parameter knowledge because chunk contents are opaque by contract.
/// </summary>
public sealed record Vst3PresetIntrospection(
    string Method,
    string ClassId,
    int Version,
    IReadOnlyList<Vst3ChunkInfo> Chunks);

/// <summary>Introspects VST3 preset containers at the documented chunk level only (<c>vst3.chunks</c>).</summary>
public static class Vst3PresetIntrospector
{
    public const string Method = "vst3.chunks";

    /// <summary>Describes the chunks of a parsed container (ids, sizes, SHA-256 hashes in file order).</summary>
    public static Vst3PresetIntrospection Introspect(Vst3PresetContainer container)
    {
        ArgumentNullException.ThrowIfNull(container);
        var chunks = new Vst3ChunkInfo[container.Chunks.Count];
        for (var index = 0; index < chunks.Length; index++)
        {
            var chunk = container.Chunks[index];
            chunks[index] = new Vst3ChunkInfo(chunk.Id, chunk.Size, chunk.Hash);
        }

        return new Vst3PresetIntrospection(Method, container.ClassId, container.Version, chunks);
    }

    /// <summary>Parses <paramref name="blob"/> as a VST3 preset container and introspects it; <c>null</c> when it is not one.</summary>
    public static Vst3PresetIntrospection? TryIntrospect(byte[]? blob)
    {
        return Vst3PresetContainer.TryParse(blob, out var container, out _) && container is not null
            ? Introspect(container)
            : null;
    }
}
