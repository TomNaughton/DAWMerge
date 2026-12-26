using ConflictResolutionEngine.Audio.Wav;
using ConflictResolutionEngine.Native.Text;

namespace ConflictResolutionEngine.Audio.Render;

/// <summary>
/// Resolves <c>zip:&lt;entry&gt;</c> media paths inside a decoded DAWproject archive
/// (<see cref="ZipProjectDocument"/>). Non-<c>zip:</c> sources return <c>null</c>; a missing entry
/// fails with <see cref="MediaReasons.Missing"/> and a non-WAV entry fails with
/// <see cref="MediaReasons.Unreadable"/>. Results are cached per source string.
/// </summary>
public sealed class ZipMediaResolver : IMediaResolver
{
    private readonly ZipProjectDocument _document;
    private readonly Dictionary<string, ResolvedMedia> _cache = new(StringComparer.Ordinal);

    public ZipMediaResolver(ZipProjectDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        _document = document;
    }

    public ResolvedMedia? Resolve(string source)
    {
        if (string.IsNullOrWhiteSpace(source))
        {
            return ResolvedMedia.Failure(MediaReasons.Missing);
        }

        if (!source.StartsWith("zip:", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        if (_cache.TryGetValue(source, out var cached))
        {
            return cached;
        }

        var resolved = ResolveCore(source["zip:".Length..]);
        _cache[source] = resolved;
        return resolved;
    }

    private ResolvedMedia ResolveCore(string entryName)
    {
        var normalized = entryName.Replace('\\', '/');
        var entry = _document.TryGetEntry(normalized);
        if (entry is null)
        {
            return ResolvedMedia.Failure(MediaReasons.Missing);
        }

        if (entry.IsText || entry.Bytes is null)
        {
            return ResolvedMedia.Failure(MediaReasons.Unreadable);
        }

        try
        {
            using var stream = new MemoryStream(entry.Bytes, writable: false);
            return ResolvedMedia.Success(WavReader.ReadAll(stream));
        }
        catch (FormatException)
        {
            return ResolvedMedia.Failure(MediaReasons.Unreadable);
        }
    }
}
