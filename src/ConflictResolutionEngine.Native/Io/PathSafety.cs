namespace ConflictResolutionEngine.Native.Io;

/// <summary>
/// Confines candidate paths to a root directory. Relative candidates are resolved against the root;
/// rooted candidates are accepted only when they resolve inside the root. Candidates containing a
/// <c>..</c> segment and paths that traverse a reparse point (symlink/junction) resolving outside the
/// root are rejected with <see cref="ArgumentException"/>.
/// </summary>
public static class PathSafety
{
    private static readonly char[] Separators = ['/', '\\'];

    /// <summary>Returns the normalised full path of <paramref name="candidate"/>, which must stay under <paramref name="root"/>.</summary>
    public static string EnsureUnder(string root, string candidate)
    {
        ArgumentException.ThrowIfNullOrEmpty(root);
        ArgumentException.ThrowIfNullOrEmpty(candidate);

        var rootFull = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        if (ContainsParentSegment(candidate))
        {
            throw new ArgumentException($"Candidate path '{candidate}' contains a '..' segment.", nameof(candidate));
        }

        var candidateFull = Path.IsPathRooted(candidate)
            ? Path.GetFullPath(candidate)
            : Path.GetFullPath(Path.Combine(rootFull, candidate));
        candidateFull = Path.TrimEndingDirectorySeparator(candidateFull);

        if (!IsUnder(rootFull, candidateFull))
        {
            throw new ArgumentException($"Candidate path '{candidate}' escapes root '{root}'.", nameof(candidate));
        }

        var relative = Path.GetRelativePath(rootFull, candidateFull);
        if (relative == ".")
        {
            return candidateFull;
        }

        var current = rootFull;
        foreach (var segment in relative.Split(Separators, StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, segment);
            if (!Directory.Exists(current) && !File.Exists(current))
            {
                continue;
            }

            FileSystemInfo info = Directory.Exists(current)
                ? new DirectoryInfo(current)
                : new FileInfo(current);
            if ((info.Attributes & FileAttributes.ReparsePoint) == 0)
            {
                continue;
            }

            var target = info.ResolveLinkTarget(returnFinalTarget: true);
            if (target is null)
            {
                throw new ArgumentException($"Candidate path '{candidate}' traverses an unresolvable link '{current}'.", nameof(candidate));
            }

            var targetFull = Path.TrimEndingDirectorySeparator(Path.GetFullPath(target.FullName));
            if (!IsUnder(rootFull, targetFull))
            {
                throw new ArgumentException($"Candidate path '{candidate}' escapes root '{root}' through link '{current}'.", nameof(candidate));
            }
        }

        return candidateFull;
    }

    private static bool ContainsParentSegment(string candidate)
    {
        foreach (var segment in candidate.Split(Separators, StringSplitOptions.None))
        {
            if (segment == "..")
            {
                return true;
            }
        }

        return false;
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
}
