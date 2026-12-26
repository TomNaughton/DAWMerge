namespace ConflictResolutionEngine.PluginState.Clap;

/// <summary>One CLAP plugin file found under an OS plugin root.</summary>
public sealed record ClapPluginFile(string Path, long SizeBytes, DateTimeOffset ModifiedUtc);

/// <summary>
/// The CLAP plugin directories of this machine plus path validation: a plugin may only be loaded
/// from inside an allowed root, after resolving symlinks (a link that escapes its root is
/// rejected), and never from a path inside a Git work tree. Repository paths are never plugin
/// roots. Only the probe worker loads the files; the catalog itself only lists and validates.
/// </summary>
public sealed class ClapPluginCatalog
{
    public ClapPluginCatalog(IReadOnlyList<string>? roots = null)
    {
        Roots = roots is null ? DefaultRoots() : [.. roots];
    }

    public static ClapPluginCatalog Default { get; } = new();

    public IReadOnlyList<string> Roots { get; }

    /// <summary>
    /// OS plugin roots: <c>%CommonProgramFiles%\CLAP</c> on Windows, <c>/usr/lib/clap</c> and
    /// <c>~/.clap</c> on Linux, <c>~/Library/Audio/Plug-Ins/CLAP</c> and
    /// <c>/Library/Audio/Plug-Ins/CLAP</c> on macOS.
    /// </summary>
    public static IReadOnlyList<string> DefaultRoots()
    {
        var roots = new List<string>();
        if (OperatingSystem.IsWindows())
        {
            var common = Environment.GetFolderPath(Environment.SpecialFolder.CommonProgramFiles);
            if (!string.IsNullOrWhiteSpace(common))
            {
                roots.Add(Path.Combine(common, "CLAP"));
            }
        }
        else if (OperatingSystem.IsMacOS())
        {
            AddHomeRoot(roots, Path.Combine("Library", "Audio", "Plug-Ins", "CLAP"));
            roots.Add("/Library/Audio/Plug-Ins/CLAP");
        }
        else
        {
            roots.Add("/usr/lib/clap");
            AddHomeRoot(roots, ".clap");
        }

        return roots;
    }

    /// <summary>True when <paramref name="path"/> resolves under one of <see cref="Roots"/> and outside Git work trees.</summary>
    public bool IsInAllowedRoot(string path)
    {
        return TryResolveAllowedPath(path, out _, out _);
    }

    /// <summary>
    /// Resolves <paramref name="path"/> to its real (symlink-free) location and accepts it only when
    /// both the lexical path and the resolved path stay inside the same allowed root.
    /// </summary>
    public bool TryResolveAllowedPath(string path, out string resolvedPath, out string allowedRoot)
    {
        resolvedPath = string.Empty;
        allowedRoot = string.Empty;
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        string fullPath;
        string realPath;
        try
        {
            fullPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
            if (ClapProbePolicy.IsInsideGitWorkTree(fullPath))
            {
                return false;
            }

            realPath = ResolveRealPath(fullPath);
        }
        catch (Exception exception) when (exception is ArgumentException
            or NotSupportedException
            or PathTooLongException
            or IOException)
        {
            return false;
        }

        foreach (var root in Roots)
        {
            if (string.IsNullOrWhiteSpace(root))
            {
                continue;
            }

            string rootFull;
            string rootReal;
            try
            {
                rootFull = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
                rootReal = Path.TrimEndingDirectorySeparator(ResolveRealPath(rootFull));
            }
            catch (Exception exception) when (exception is ArgumentException
                or NotSupportedException
                or PathTooLongException
                or IOException)
            {
                continue;
            }

            if (IsUnder(rootFull, fullPath) && IsUnder(rootReal, realPath))
            {
                resolvedPath = realPath;
                allowedRoot = rootFull;
                return true;
            }
        }

        return false;
    }

    /// <summary>Lists every allowed plugin file with size and last-write time, sorted by path.</summary>
    public IReadOnlyList<ClapPluginFile> Enumerate()
    {
        var seen = new HashSet<string>(PathComparer);
        var files = new List<ClapPluginFile>();
        foreach (var root in Roots)
        {
            if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
            {
                continue;
            }

            List<string> candidates;
            try
            {
                candidates = Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
                    .OrderBy(static path => path, StringComparer.OrdinalIgnoreCase)
                    .ToList();
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            foreach (var candidate in candidates)
            {
                try
                {
                    if (!TryResolveAllowedPath(candidate, out var resolved, out _) || !seen.Add(resolved))
                    {
                        continue;
                    }

                    var info = new FileInfo(resolved);
                    files.Add(new ClapPluginFile(
                        resolved,
                        info.Length,
                        new DateTimeOffset(info.LastWriteTimeUtc, TimeSpan.Zero)));
                }
                catch (Exception exception) when (exception is IOException
                    or UnauthorizedAccessException
                    or ArgumentException)
                {
                    // A file that vanished or is unreadable during enumeration is skipped.
                }
            }
        }

        files.Sort(static (left, right) => string.Compare(left.Path, right.Path, StringComparison.OrdinalIgnoreCase));
        return files;
    }

    private static void AddHomeRoot(List<string> roots, string relative)
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!string.IsNullOrWhiteSpace(home))
        {
            roots.Add(Path.Combine(home, relative));
        }
    }

    /// <summary>Resolves symlinks/junctions segment by segment; unresolvable links fail with <see cref="IOException"/>.</summary>
    private static string ResolveRealPath(string fullPath)
    {
        var root = Path.GetPathRoot(fullPath);
        if (string.IsNullOrEmpty(root))
        {
            return Path.GetFullPath(fullPath);
        }

        var current = root;
        var segments = fullPath[root.Length..].Split(
            [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
            StringSplitOptions.RemoveEmptyEntries);
        for (var index = 0; index < segments.Length; index++)
        {
            current = Path.Combine(current, segments[index]);
            var isDirectory = Directory.Exists(current);
            if (!isDirectory && !File.Exists(current))
            {
                for (var rest = index + 1; rest < segments.Length; rest++)
                {
                    current = Path.Combine(current, segments[rest]);
                }

                return current;
            }

            FileSystemInfo info = isDirectory ? new DirectoryInfo(current) : new FileInfo(current);
            if ((info.Attributes & FileAttributes.ReparsePoint) == 0)
            {
                continue;
            }

            var target = info.ResolveLinkTarget(returnFinalTarget: true);
            if (target is null)
            {
                throw new IOException($"Unresolvable link '{current}'.");
            }

            current = Path.TrimEndingDirectorySeparator(Path.GetFullPath(target.FullName));
        }

        return Path.TrimEndingDirectorySeparator(current);
    }

    private static bool IsUnder(string root, string path)
    {
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (string.Equals(root, path, comparison))
        {
            return true;
        }

        var prefix = root.EndsWith(Path.DirectorySeparatorChar) ? root : root + Path.DirectorySeparatorChar;
        return path.StartsWith(prefix, comparison);
    }

    private static StringComparer PathComparer =>
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
}
