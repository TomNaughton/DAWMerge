namespace ConflictResolutionEngine.Vcs.Git;

/// <summary>Outcome of <see cref="GitInstaller.InstallAsync"/> and <see cref="GitInstaller.UninstallAsync"/>.</summary>
public sealed record GitInstallReport(
    string AttributesPath,
    bool BlockAdded,
    IReadOnlyList<string> ConfigKeysSet,
    IReadOnlyList<string> Warnings);

/// <summary>Installed state of the Git integration for one scope (local repository or global).</summary>
public sealed record GitInstallStatus(
    bool Global,
    string? RepoRoot,
    string AttributesPath,
    bool AttributesBlockPresent,
    string? Name,
    string? DriverCommand,
    string? TextConvCommand,
    IReadOnlyList<string> Warnings)
{
    public bool Installed =>
        AttributesBlockPresent
        && !string.IsNullOrEmpty(DriverCommand)
        && !string.IsNullOrEmpty(TextConvCommand);
}