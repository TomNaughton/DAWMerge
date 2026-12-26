using ConflictResolutionEngine.Core.Merge;
using ConflictResolutionEngine.Core.State;

namespace ConflictResolutionEngine.Engine;

/// <summary>Outcome of one merge run: merged bytes, merge result, state and exit classification.</summary>
public sealed record MergeRunResult(
    byte[] MergedBytes,
    MergeResult? Result,
    MergeState? State,
    IReadOnlyList<string> Warnings,
    bool SelfCheckPassed,
    MergeExitKind ExitKind,
    string? ErrorCode = null,
    string? ErrorMessage = null)
{
    public bool IsClean => ExitKind == MergeExitKind.Clean;
}

/// <summary>
/// The acoustic verification pillar seen by <see cref="MergeOrchestrator"/>: acoustic
/// pre-decisions before the merge is emitted, then full verification of the emitted merge. The
/// orchestrator invokes it only when the run asks for verification and records the returned
/// summary in the merge state.
/// </summary>
public interface IVerificationHook
{
    /// <summary>
    /// Returns the acoustic pre-decisions for the conflicts of <paramref name="mergeResult"/>. Each
    /// decision needs trusted audio evidence; an empty list leaves the merge untouched.
    /// </summary>
    IReadOnlyList<AcousticAutoResolution> DecideAcousticEquivalence(
        MergeRunRequest request,
        MergeResult mergeResult,
        CancellationToken cancellationToken);

    /// <summary>Verifies the emitted merge and returns the summary, or <c>null</c> when unavailable.</summary>
    AcousticVerificationSummary? Verify(
        MergeRunRequest request,
        MergeResult mergeResult,
        byte[] mergedBytes,
        CancellationToken cancellationToken);
}