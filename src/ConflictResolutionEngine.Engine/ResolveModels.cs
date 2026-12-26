using ConflictResolutionEngine.Core.Model;
using ConflictResolutionEngine.Core.State;

namespace ConflictResolutionEngine.Engine;

/// <summary>One selectable resolution option on a conflict, projected for listing.</summary>
public sealed record ResolveOptionModel(string Id, string Label, string Action, DonorSide? Donor = null);

/// <summary>A conflict with its options and current recorded resolution.</summary>
public sealed record ResolveConflictModel(
    string Id,
    string Kind,
    EntityId Entity,
    string? Field,
    string EntityKey,
    string Explanation,
    IReadOnlyList<ResolveOptionModel> Options,
    string? ResolvedOptionId,
    string? ResolvedAction,
    bool IsResolved);

/// <summary>Everything <c>dawmerge resolve --list</c> prints for one stored merge state.</summary>
public sealed record ResolveListModel(
    MergeState State,
    IReadOnlyList<ResolveConflictModel> Conflicts,
    IReadOnlyList<AutoResolutionRecord> AutoResolutions,
    VerificationSummary? Verification,
    string? ReportPath,
    IReadOnlyList<string> UndecidedConflictIds)
{
    public StateId StateId => State.Id;

    public bool IsFullyDecided => UndecidedConflictIds.Count == 0;
}

/// <summary>
/// Perforce acceptance hook used by <c>dawmerge resolve --apply --p4-accept</c>: marks the client
/// file resolved with yours (<c>p4 resolve -ay</c>) after the final merged bytes are written. The
/// Engine layer does not reference the VCS project, so the CLI supplies an implementation.
/// </summary>
public interface IP4ResolveAcceptHook
{
    /// <summary>Calls <c>p4 resolve -ay &lt;clientFilePath&gt;</c>; returns <c>null</c> on success or the error text.</summary>
    string? AcceptYours(string clientFilePath);
}

/// <summary>Outcome of <c>dawmerge resolve --apply</c>.</summary>
public sealed record ResolveApplyResult(
    bool Applied,
    StateId StateId,
    string? TargetPath,
    ContentHash? FinalMergedHash,
    VerificationVerdict? Verdict,
    string? NextCommand,
    IReadOnlyList<string> UndecidedConflictIds,
    IReadOnlyList<string> Warnings,
    MergeExitKind? ExitKind = null,
    string? ErrorCode = null,
    string? ErrorMessage = null);