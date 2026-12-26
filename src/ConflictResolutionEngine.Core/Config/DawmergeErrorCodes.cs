namespace ConflictResolutionEngine.Core.Config;

/// <summary>
/// The machine-readable error code taxonomy shared by every <c>dawmerge</c> verb. Codes appear in
/// the JSON error envelope (<c>error.code</c>), in merge-state records and in doctor checks.
/// </summary>
public static class DawmergeErrorCodes
{
    public const string Usage = "usage";
    public const string Config = "config";
    public const string NotARepository = "not-a-repository";
    public const string UnsupportedFormat = "unsupported-format";
    public const string CorruptProject = "corrupt-project";
    public const string StateNotFound = "state-not-found";
    public const string StateIncomplete = "state-incomplete";
    public const string SelfCheckFailed = "self-check-failed";
    public const string ProbeDenied = "probe-denied";
    public const string ProbeTimeout = "probe-timeout";
    public const string ProbeCrashed = "probe-crashed";
    public const string P4Unavailable = "p4-unavailable";
    public const string P4Failed = "p4-failed";
    public const string GitUnavailable = "git-unavailable";
    public const string Io = "io";
    public const string Internal = "internal";

    /// <summary>Every defined code, in documentation order.</summary>
    public static IReadOnlyList<string> All { get; } =
    [
        Usage,
        Config,
        NotARepository,
        UnsupportedFormat,
        CorruptProject,
        StateNotFound,
        StateIncomplete,
        SelfCheckFailed,
        ProbeDenied,
        ProbeTimeout,
        ProbeCrashed,
        P4Unavailable,
        P4Failed,
        GitUnavailable,
        Io,
        Internal,
    ];
}
