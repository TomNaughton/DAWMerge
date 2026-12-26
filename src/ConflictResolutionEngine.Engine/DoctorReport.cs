using ConflictResolutionEngine.Core.Config;
using ConflictResolutionEngine.PluginState.Clap;

namespace ConflictResolutionEngine.Engine;

/// <summary>Outcome severity of one doctor check.</summary>
public enum DoctorStatus
{
    Ok,
    Warn,
    Fail,
}

/// <summary>Result of one doctor check: a stable name, a severity and a human-readable detail line.</summary>
public sealed record DoctorCheck(string Name, DoctorStatus Status, string Detail);

/// <summary>Git facts collected by the CLI layer (Engine does not launch processes or reference Vcs).</summary>
public sealed record DoctorGitInfo(
    bool Available,
    string? Version,
    bool InsideWorkTree,
    bool AttributesBlockPresent,
    string? DriverCommand)
{
    public static DoctorGitInfo Unavailable { get; } = new(false, null, false, false, null);
}

/// <summary>Perforce facts collected by the CLI layer; purely informational for doctor.</summary>
public sealed record DoctorP4Info(bool Available, string? Version)
{
    public static DoctorP4Info Unavailable { get; } = new(false, null);
}

/// <summary>Everything <see cref="DoctorService.Run(DoctorRequest)"/> inspects for one repository.</summary>
public sealed record DoctorRequest(
    string RepoRoot,
    DawmergeConfig Config,
    string? ConfigFilePath = null,
    IReadOnlyList<string>? ConfigWarnings = null,
    string? ConfigError = null,
    string? StateDirectory = null,
    string? ExecutablePath = null,
    string? ToolVersion = null,
    DoctorGitInfo? Git = null,
    DoctorP4Info? P4 = null,
    ClapPluginCatalog? PluginCatalog = null);

/// <summary>Ordered doctor checks. <see cref="IsOk"/> ignores warnings; <see cref="IsStrictOk"/> does not.</summary>
public sealed record DoctorReport(IReadOnlyList<DoctorCheck> Checks)
{
    public int FailureCount => Checks.Count(static check => check.Status == DoctorStatus.Fail);

    public int WarningCount => Checks.Count(static check => check.Status == DoctorStatus.Warn);

    public bool IsOk => FailureCount == 0;

    public bool IsStrictOk => FailureCount == 0 && WarningCount == 0;
}
