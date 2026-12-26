using ConflictResolutionEngine.Core.Model;

namespace ConflictResolutionEngine.Audio.Stems;

/// <summary>
/// Lookup helpers over a <see cref="StemManifest"/>. Matching is exact on the normalised project
/// path (<c>/</c> separators), the project revision hash, the track key and the scope.
/// </summary>
public static class StemLocator
{
    /// <summary>
    /// The newest entry with the exact key, or <c>null</c>. When several renders share the key the
    /// most recently rendered entry wins; ties break on the id so the result is deterministic.
    /// </summary>
    public static StemEntry? Find(
        StemManifest manifest,
        string projectPath,
        ContentHash revision,
        string trackKey,
        StemScope scope)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        ArgumentException.ThrowIfNullOrEmpty(projectPath);
        ArgumentException.ThrowIfNullOrEmpty(trackKey);
        var normalized = Normalize(projectPath);
        StemEntry? best = null;
        foreach (var entry in manifest.Entries)
        {
            if (!Matches(entry, normalized, revision, trackKey, scope))
            {
                continue;
            }

            if (best is null || IsNewer(entry, best))
            {
                best = entry;
            }
        }

        return best;
    }

    /// <summary>All entries matching the given filters; every filter except the path is optional.</summary>
    public static IReadOnlyList<StemEntry> FindAll(
        StemManifest manifest,
        string projectPath,
        ContentHash? revision = null,
        string? trackKey = null,
        StemScope? scope = null)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        ArgumentException.ThrowIfNullOrEmpty(projectPath);
        var normalized = Normalize(projectPath);
        var matches = new List<StemEntry>();
        foreach (var entry in manifest.Entries)
        {
            if (!string.Equals(Normalize(entry.ProjectPath), normalized, StringComparison.Ordinal))
            {
                continue;
            }

            if (revision is { } expectedRevision && entry.ProjectRevision != expectedRevision)
            {
                continue;
            }

            if (trackKey is not null && !string.Equals(entry.TrackKey, trackKey, StringComparison.Ordinal))
            {
                continue;
            }

            if (scope is { } expectedScope && entry.Scope != expectedScope)
            {
                continue;
            }

            matches.Add(entry);
        }

        return matches;
    }

    public static string Normalize(string projectPath)
    {
        ArgumentException.ThrowIfNullOrEmpty(projectPath);
        var normalized = projectPath.Replace('\\', '/');
        while (normalized.StartsWith("./", StringComparison.Ordinal))
        {
            normalized = normalized[2..];
        }

        return normalized;
    }

    private static bool Matches(StemEntry entry, string normalizedPath, ContentHash revision, string trackKey, StemScope scope)
    {
        return string.Equals(Normalize(entry.ProjectPath), normalizedPath, StringComparison.Ordinal)
            && entry.ProjectRevision == revision
            && string.Equals(entry.TrackKey, trackKey, StringComparison.Ordinal)
            && entry.Scope == scope;
    }

    private static bool IsNewer(StemEntry candidate, StemEntry current)
    {
        var byTime = candidate.RenderedAtUtc.CompareTo(current.RenderedAtUtc);
        return byTime != 0 ? byTime > 0 : string.CompareOrdinal(candidate.Id, current.Id) > 0;
    }
}
