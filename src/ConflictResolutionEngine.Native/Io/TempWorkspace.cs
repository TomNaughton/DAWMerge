namespace ConflictResolutionEngine.Native.Io;

/// <summary>A disposable working directory under <c>Path.GetTempPath()/dawmerge/&lt;prefix&gt;-&lt;guid&gt;</c>.</summary>
public sealed class TempWorkspace : IDisposable
{
    private TempWorkspace(string directoryPath)
    {
        DirectoryPath = directoryPath;
    }

    public string DirectoryPath { get; }

    public static TempWorkspace Create(string prefix)
    {
        if (string.IsNullOrWhiteSpace(prefix))
        {
            throw new ArgumentException("Workspace prefix is required.", nameof(prefix));
        }

        if (prefix.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || prefix.IndexOfAny(['/', '\\']) >= 0)
        {
            throw new ArgumentException($"Workspace prefix '{prefix}' contains invalid path characters.", nameof(prefix));
        }

        var root = Path.Combine(Path.GetTempPath(), "dawmerge");
        var directory = Path.Combine(root, prefix + "-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        return new TempWorkspace(directory);
    }

    /// <summary>Resolves a path inside the workspace.</summary>
    public string PathOf(string relativePath)
    {
        ArgumentException.ThrowIfNullOrEmpty(relativePath);
        return Path.Combine(DirectoryPath, relativePath);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(DirectoryPath))
            {
                Directory.Delete(DirectoryPath, recursive: true);
            }
        }
        catch (IOException)
        {
            // Best-effort cleanup of the temporary workspace.
        }
        catch (UnauthorizedAccessException)
        {
            // Best-effort cleanup of the temporary workspace.
        }

        GC.SuppressFinalize(this);
    }
}
