using System.Text.Json;
using ConflictResolutionEngine.Audio.Json;
using ConflictResolutionEngine.Audio.Wav;
using ConflictResolutionEngine.Core.Model;
using ConflictResolutionEngine.Native.Io;

namespace ConflictResolutionEngine.Audio.Stems;

/// <summary>Outcome of a garbage-collection pass over the stem blob directory.</summary>
public sealed record StemGcResult(
    IReadOnlyList<string> DeletedBlobs,
    IReadOnlyList<string> MissingBlobs,
    long FreedBytes,
    bool DryRun);

/// <summary>
/// Content-addressed stem store under <c>&lt;repo&gt;/.dawmerge/audio</c>: a
/// <c>manifest.json</c> index and <c>blobs/&lt;sha256&gt;.wav</c> payloads. Adding a stem reads the
/// WAV header, stores the bytes by SHA-256 (deduplicated, written atomically) and upserts the
/// manifest entry with the same id — a re-render replaces the entry and leaves the old blob for
/// <see cref="Gc"/>.
/// </summary>
public sealed class StemStore
{
    public const string ManifestFileName = "manifest.json";
    public const string BlobsDirectoryName = "blobs";
    public const string BlobExtension = ".wav";

    public StemStore(string repositoryRoot)
    {
        if (string.IsNullOrWhiteSpace(repositoryRoot))
        {
            throw new ArgumentException("Repository root must not be empty.", nameof(repositoryRoot));
        }

        RepositoryRoot = Path.GetFullPath(repositoryRoot);
        AudioDirectory = Path.Combine(RepositoryRoot, ".dawmerge", "audio");
        ManifestPath = Path.Combine(AudioDirectory, ManifestFileName);
        BlobsDirectory = Path.Combine(AudioDirectory, BlobsDirectoryName);
    }

    public string RepositoryRoot { get; }

    public string AudioDirectory { get; }

    public string ManifestPath { get; }

    public string BlobsDirectory { get; }

    public StemManifest LoadManifest()
    {
        if (!File.Exists(ManifestPath))
        {
            return StemManifest.Empty;
        }

        try
        {
            var bytes = File.ReadAllBytes(ManifestPath);
            var manifest = JsonSerializer.Deserialize(bytes, AudioJsonContext.Default.StemManifest);
            return manifest ?? StemManifest.Empty;
        }
        catch (JsonException exception)
        {
            throw new InvalidOperationException($"Stem manifest '{ManifestPath}' is not readable: {exception.Message}", exception);
        }
    }

    public void SaveManifest(StemManifest manifest)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        Directory.CreateDirectory(AudioDirectory);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(manifest, AudioJsonContext.Default.StemManifest);
        AtomicFile.WriteAllBytes(ManifestPath, bytes);
    }

    /// <summary>Path of a blob file; the name must be a bare file name inside the blob directory.</summary>
    public string BlobPath(string blobFile)
    {
        ArgumentException.ThrowIfNullOrEmpty(blobFile);
        if (blobFile.Contains('/', StringComparison.Ordinal)
            || blobFile.Contains('\\', StringComparison.Ordinal)
            || blobFile.Contains("..", StringComparison.Ordinal))
        {
            throw new ArgumentException($"Blob file '{blobFile}' must be a bare file name.", nameof(blobFile));
        }

        return Path.Combine(BlobsDirectory, blobFile);
    }

    /// <summary>
    /// Stores <paramref name="wavBytes"/> and upserts <paramref name="entry"/>. The entry's
    /// <see cref="StemEntry.Format"/>, <see cref="StemEntry.BlobFile"/> and
    /// <see cref="StemEntry.BlobHash"/> are filled from the bytes; everything else is preserved.
    /// </summary>
    /// <exception cref="ArgumentException">The bytes are not a supported WAV container.</exception>
    public StemEntry Add(byte[] wavBytes, StemEntry entry)
    {
        ArgumentNullException.ThrowIfNull(wavBytes);
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentException.ThrowIfNullOrEmpty(entry.Id);
        ArgumentException.ThrowIfNullOrEmpty(entry.ProjectPath);
        ArgumentException.ThrowIfNullOrEmpty(entry.TrackKey);

        WavInfo info;
        try
        {
            using var stream = new MemoryStream(wavBytes, writable: false);
            info = WavReader.ReadInfo(stream);
        }
        catch (FormatException exception)
        {
            throw new ArgumentException(
                "The stem payload is not a supported WAV file: " + exception.Message,
                nameof(wavBytes),
                exception);
        }

        var hash = ContentHash.Of(wavBytes);
        var blobFile = hash.ToString() + BlobExtension;
        var blobPath = BlobPath(blobFile);
        if (!File.Exists(blobPath))
        {
            Directory.CreateDirectory(BlobsDirectory);
            AtomicFile.WriteAllBytes(blobPath, wavBytes);
        }

        var stored = entry with
        {
            Format = StemFormat.FromWavFormat(info.Format),
            BlobFile = blobFile,
            BlobHash = hash,
        };
        SaveManifest(LoadManifest().Upsert(stored));
        return stored;
    }

    /// <summary>Reads a stored blob's bytes, or <c>null</c> when the blob file is missing.</summary>
    public byte[]? ReadBlob(StemEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (string.IsNullOrEmpty(entry.BlobFile))
        {
            return null;
        }

        var path = BlobPath(entry.BlobFile);
        return File.Exists(path) ? File.ReadAllBytes(path) : null;
    }

    /// <summary>
    /// Deletes (or with <paramref name="dryRun"/> lists) every blob no manifest entry references.
    /// Entries whose blob file is missing are reported in <see cref="StemGcResult.MissingBlobs"/>.
    /// </summary>
    public StemGcResult Gc(bool dryRun = false)
    {
        var manifest = LoadManifest();
        var referenced = new HashSet<string>(StringComparer.Ordinal);
        var missing = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var entry in manifest.Entries)
        {
            if (string.IsNullOrEmpty(entry.BlobFile))
            {
                continue;
            }

            referenced.Add(entry.BlobFile);
            if (!File.Exists(BlobPath(entry.BlobFile)))
            {
                missing.Add(entry.BlobFile);
            }
        }

        var deleted = new List<string>();
        long freed = 0;
        if (Directory.Exists(BlobsDirectory))
        {
            var files = Directory.GetFiles(BlobsDirectory, "*" + BlobExtension);
            Array.Sort(files, StringComparer.Ordinal);
            foreach (var file in files)
            {
                var name = Path.GetFileName(file);
                if (referenced.Contains(name))
                {
                    continue;
                }

                freed += new FileInfo(file).Length;
                if (!dryRun)
                {
                    File.Delete(file);
                }

                deleted.Add(name);
            }
        }

        return new StemGcResult(deleted, [.. missing], freed, dryRun);
    }
}
