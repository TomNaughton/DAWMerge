using ConflictResolutionEngine.Core.Model;
using ConflictResolutionEngine.Core.State;

namespace ConflictResolutionEngine.Vcs.Perforce;

/// <summary>Per-file outcome of <c>dawmerge p4 resolve</c>.</summary>
public enum P4ResolveOutcome
{
    /// <summary>Merged cleanly (or auto-resolved), written to the workspace and accepted with <c>p4 resolve -ay</c>.</summary>
    Merged,

    /// <summary>Merged with unresolved conflicts: partial project written, Perforce left unresolved.</summary>
    Conflicted,

    /// <summary>No adapter handles the file; the workspace file is left untouched for the user.</summary>
    Unsupported,

    /// <summary>Fetch failed, corrupt input, self-check failed or a p4 failure; nothing was written.</summary>
    Failed,
}

/// <summary>Result of one client file in a Perforce resolve run.</summary>
public sealed record P4ResolveFileResult(
    string ClientFile,
    string? DepotPath,
    P4ResolveOutcome Outcome,
    StateId? StateId,
    ContentHash? MergedHash,
    int ConflictCount,
    VerificationVerdict? Verdict,
    string? Next,
    string? Message);

/// <summary>Report of <c>dawmerge p4 resolve</c>: exit 0 only when every file merged.</summary>
public sealed record P4ResolveReport(
    IReadOnlyList<P4ResolveFileResult> Files,
    bool DryRun)
{
    public int ExitCode => Files.All(static file => file.Outcome == P4ResolveOutcome.Merged) ? 0 : 1;
}
