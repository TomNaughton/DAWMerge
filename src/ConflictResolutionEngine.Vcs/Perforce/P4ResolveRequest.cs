using ConflictResolutionEngine.Core.Config;

namespace ConflictResolutionEngine.Vcs.Perforce;

/// <summary>
/// Input of one <c>dawmerge p4 resolve</c> run: explicit client paths/depot paths to resolve
/// (empty = every path reported by <c>p4 -ztag resolve -n</c>), configuration, dry-run mode and the
/// actor recorded on the merge states.
/// </summary>
public sealed record P4ResolveRequest(
    IReadOnlyList<string> FilePatterns,
    DawmergeConfig Config,
    bool DryRun = false,
    string Actor = "dawmerge");
