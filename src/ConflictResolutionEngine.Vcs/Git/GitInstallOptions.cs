namespace ConflictResolutionEngine.Vcs.Git;

/// <summary>
/// Installer inputs: the local repository root (required for local installs, optional for global),
/// whether to target the global Git configuration, the dawmerge executable to record in the driver
/// command, and extra opaque-file globs to register as <c>merge=dawmerge -diff</c>.
/// </summary>
public sealed record GitInstallOptions(
    string? RepoRoot,
    bool Global = false,
    string? DawmergeExecutablePath = null,
    IReadOnlyList<string>? OpaqueGlobs = null);