using ConflictResolutionEngine.Audio.Wav;
using ConflictResolutionEngine.Native.Io;

namespace ConflictResolutionEngine.Audio.Render;

/// <summary>
/// Resolves WAV media paths against a base directory. Relative and absolute paths are resolved
/// first and then confined to the allowed root (the repository root): a resolved path outside the
/// root or a link that escapes it is refused unless <see cref="AllowExternalMedia"/> is set.
/// Results are cached per source string.
/// </summary>
public sealed class FileMediaResolver : IMediaResolver
{
    private readonly Dictionary<string, ResolvedMedia> _cache = new(StringComparer.Ordinal);

    public FileMediaResolver(string baseDirectory, string? allowedRoot = null, bool allowExternalMedia = false)
    {
        if (string.IsNullOrWhiteSpace(baseDirectory))
        {
            throw new ArgumentException("Base directory must not be empty.", nameof(baseDirectory));
        }

        BaseDirectory = Path.GetFullPath(baseDirectory);
        AllowedRoot = Path.GetFullPath(allowedRoot ?? baseDirectory);
        AllowExternalMedia = allowExternalMedia;
    }

    public string BaseDirectory { get; }

    public string AllowedRoot { get; }

    public bool AllowExternalMedia { get; }

    public ResolvedMedia? Resolve(string source)
    {
        if (string.IsNullOrWhiteSpace(source))
        {
            return ResolvedMedia.Failure(MediaReasons.Missing);
        }

        if (source.StartsWith("zip:", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        if (_cache.TryGetValue(source, out var cached))
        {
            return cached;
        }

        var resolved = ResolveCore(source);
        _cache[source] = resolved;
        return resolved;
    }

    private ResolvedMedia ResolveCore(string source)
    {
        var normalized = source.Replace('\\', Path.DirectorySeparatorChar);
        string fullPath;
        try
        {
            var candidate = Path.IsPathRooted(normalized)
                ? normalized
                : Path.Combine(BaseDirectory, normalized);
            fullPath = Path.GetFullPath(candidate);
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or IOException)
        {
            return ResolvedMedia.Failure(MediaReasons.Unreadable);
        }

        if (!AllowExternalMedia)
        {
            try
            {
                fullPath = PathSafety.EnsureUnder(AllowedRoot, fullPath);
            }
            catch (ArgumentException)
            {
                return ResolvedMedia.Failure(MediaReasons.OutsideRoot);
            }
        }

        if (!File.Exists(fullPath))
        {
            return ResolvedMedia.Failure(MediaReasons.Missing);
        }

        try
        {
            var bytes = File.ReadAllBytes(fullPath);
            using var stream = new MemoryStream(bytes, writable: false);
            return ResolvedMedia.Success(WavReader.ReadAll(stream));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or FormatException)
        {
            return ResolvedMedia.Failure(MediaReasons.Unreadable);
        }
    }
}
