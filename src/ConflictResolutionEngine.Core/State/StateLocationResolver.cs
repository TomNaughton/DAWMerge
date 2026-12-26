namespace ConflictResolutionEngine.Core.State;

/// <summary>
/// Resolves where merge state lives: an explicit directory wins, otherwise
/// <c>&lt;gitDir&gt;/dawmerge/state</c> when the repository is inside a Git worktree, otherwise
/// <c>&lt;repoRoot&gt;/.dawmerge/state</c>. Callers in the VCS layer pass
/// <c>git rev-parse --absolute-git-dir</c> through <paramref name="gitDirResolver"/>; the structural
/// fallback reads <c>.git</c> directories/files so Core needs no process launch.
/// </summary>
public static class StateLocationResolver
{
    public const string RelativeStateDirectory = ".dawmerge/state";

    public static string Resolve(string repoRoot, string? explicitDirectory = null)
    {
        return Resolve(repoRoot, explicitDirectory, gitDirResolver: null);
    }

    public static string Resolve(string repoRoot, string? explicitDirectory, Func<string, string?>? gitDirResolver)
    {
        ArgumentNullException.ThrowIfNull(repoRoot);
        if (!string.IsNullOrWhiteSpace(explicitDirectory))
        {
            return Path.GetFullPath(explicitDirectory);
        }

        var gitDirectory = gitDirResolver?.Invoke(repoRoot) ?? TryFindGitDirectory(repoRoot);
        if (!string.IsNullOrWhiteSpace(gitDirectory))
        {
            return Path.GetFullPath(Path.Combine(gitDirectory, "dawmerge", "state"));
        }

        return Path.GetFullPath(Path.Combine(repoRoot, ".dawmerge", "state"));
    }

    /// <summary>
    /// Locates the git directory of <paramref name="repoRoot"/> (or its nearest ancestor) without
    /// launching git: a <c>.git</c> directory is used directly and a <c>.git</c> file is parsed for
    /// its <c>gitdir:</c> pointer (worktrees and submodules).
    /// </summary>
    public static string? TryFindGitDirectory(string repoRoot)
    {
        ArgumentNullException.ThrowIfNull(repoRoot);
        var directory = new DirectoryInfo(Path.GetFullPath(repoRoot));
        while (directory is not null)
        {
            var dotGit = Path.Combine(directory.FullName, ".git");
            if (Directory.Exists(dotGit))
            {
                return Path.GetFullPath(dotGit);
            }

            if (File.Exists(dotGit))
            {
                var target = ReadGitDirPointer(dotGit, directory.FullName);
                if (!string.IsNullOrWhiteSpace(target))
                {
                    return target;
                }
            }

            directory = directory.Parent;
        }

        return null;
    }

    private static string? ReadGitDirPointer(string dotGitFile, string directory)
    {
        try
        {
            foreach (var line in File.ReadLines(dotGitFile))
            {
                if (!line.StartsWith("gitdir:", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var raw = line["gitdir:".Length..].Trim();
                if (raw.Length == 0)
                {
                    return null;
                }

                var candidate = Path.IsPathRooted(raw) ? raw : Path.Combine(directory, raw);
                return Directory.Exists(candidate) ? Path.GetFullPath(candidate) : null;
            }
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }

        return null;
    }
}
