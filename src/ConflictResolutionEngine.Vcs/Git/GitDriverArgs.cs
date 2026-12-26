using System.Globalization;

namespace ConflictResolutionEngine.Vcs.Git;

/// <summary>
/// Arguments Git passes to a merge driver: <c>%O</c> (base), <c>%A</c> (ours, the worktree file the
/// driver writes), <c>%B</c> (theirs), <c>%L</c> (conflict marker size, ignored) and <c>%P</c>
/// (repository-relative path).
/// </summary>
public sealed record GitDriverArgs(
    string BasePath,
    string OursPath,
    string TheirsPath,
    int MarkerSize,
    string RepoRelativePath)
{
    public static GitDriverArgs Parse(IReadOnlyList<string> positionals)
    {
        ArgumentNullException.ThrowIfNull(positionals);
        if (positionals.Count != 5)
        {
            throw new FormatException(
                "merge-driver expects five arguments: %O %A %B %L %P.");
        }

        var markerSize = int.TryParse(positionals[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)
            ? parsed
            : 0;
        var relativePath = positionals[4].Replace('\\', '/');
        return new GitDriverArgs(positionals[0], positionals[1], positionals[2], markerSize, relativePath);
    }
}