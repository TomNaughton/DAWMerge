using ConflictResolutionEngine.Core.Config;
using ConflictResolutionEngine.Core.State;

namespace ConflictResolutionEngine.Engine;

/// <summary>Where a merge run originates; influences state bookkeeping only.</summary>
public enum MergeRunMode
{
    Driver,
    Cli,
    Apply,
}

/// <summary>Kinds of exit outcomes the orchestrator reports to callers.</summary>
public enum MergeExitKind
{
    Clean,
    Conflicted,
    Unsupported,
    Corrupt,
    SelfCheckFailed,
}

/// <summary>
/// Complete input of one merge run: the three input byte blobs, configuration, optional conflict
/// decisions and the state/VCS bookkeeping fields. Timestamps live only in the state record.
/// </summary>
public sealed record MergeRunRequest(
    string ProjectPath,
    byte[] BaseBytes,
    byte[] OursBytes,
    byte[] TheirsBytes,
    DawmergeConfig Config,
    IReadOnlyList<DecisionRecord>? Decisions = null,
    MergeRunMode Mode = MergeRunMode.Cli,
    string? StateDirectory = null,
    string Vcs = VcsKinds.None,
    string? VcsFile = null,
    bool AllowPluginProbe = false,
    bool RunVerification = false,
    string Actor = "dawmerge",
    DateTimeOffset? NowUtc = null);