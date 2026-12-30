using System.Text;

namespace DAWMerge.Native.Io;

/// <summary>
/// Atomic file writes: content goes to a uniquely named temp file next to the target
/// (<c>.&lt;name&gt;.dawmerge.tmp.&lt;guid&gt;</c>), is flushed to disk, then moved over the target with
/// overwrite. The temp file is removed on any failure so no partial target is ever visible.
/// </summary>
public static class AtomicFile
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    public static void WriteAllBytes(string path, ReadOnlySpan<byte> bytes)
        => WriteBytes(path, bytes, overwrite: true);

    /// <summary>Publish a new file without replacing an existing or concurrently created target.</summary>
    public static void WriteNewBytes(string path, ReadOnlySpan<byte> bytes)
        => WriteBytes(path, bytes, overwrite: false);

    private static void WriteBytes(string path, ReadOnlySpan<byte> bytes, bool overwrite)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        var fullPath = Path.GetFullPath(path);
        var directory = Path.GetDirectoryName(fullPath);
        if (string.IsNullOrEmpty(directory))
        {
            throw new ArgumentException($"Path '{path}' has no parent directory.", nameof(path));
        }

        var fileName = Path.GetFileName(fullPath);
        var tempPath = Path.Combine(directory, "." + fileName + ".dawmerge.tmp." + Guid.NewGuid().ToString("N"));
        try
        {
            using (var stream = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(bytes);
                stream.Flush(flushToDisk: true);
            }

            File.Move(tempPath, fullPath, overwrite);
        }
        catch
        {
            TryDelete(tempPath);
            throw;
        }
    }

    public static void WriteAllText(string path, string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        WriteAllBytes(path, Utf8NoBom.GetBytes(text));
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (IOException)
        {
            // Best-effort cleanup of the temp file.
        }
        catch (UnauthorizedAccessException)
        {
            // Best-effort cleanup of the temp file.
        }
    }
}
