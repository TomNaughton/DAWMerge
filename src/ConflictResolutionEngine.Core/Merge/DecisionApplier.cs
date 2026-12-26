using ConflictResolutionEngine.Core.State;

namespace ConflictResolutionEngine.Core.Merge;

/// <summary>
/// Applies conflict decisions to a merge result and returns the rebuilt result with each chosen
/// option recorded on its conflict and the status recomputed (resolved conflicts no longer force
/// <c>Conflicted</c>). Operation choices (take theirs/base, keep both, merged plugin blob, custom
/// value) are re-evaluated by the merge engine with the decision set.
/// </summary>
public static class DecisionApplier
{
    public static MergeResult Apply(MergeResult result, IReadOnlyList<DecisionRecord> decisions)
    {
        ArgumentNullException.ThrowIfNull(result);
        ArgumentNullException.ThrowIfNull(decisions);
        var options = result.Options with { Decisions = decisions };
        return ThreeWayMergeEngine.Merge(result.Base, result.Ours, result.Theirs, options);
    }
}
