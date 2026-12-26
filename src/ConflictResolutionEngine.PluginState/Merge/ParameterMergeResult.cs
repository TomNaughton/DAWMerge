using ConflictResolutionEngine.Core.Abstractions;
using ConflictResolutionEngine.PluginState.Text;

namespace ConflictResolutionEngine.PluginState.Merge;

/// <summary>
/// Result of a three-way merge over flattened parameter snapshots: the merged parameter list,
/// leaf edits relative to base, per-parameter decisions and any conflicting parameter ids.
/// </summary>
public sealed record ParameterMergeResult(
    IReadOnlyList<PluginParameterValue> MergedParameters,
    IReadOnlyList<ParameterEdit> Edits,
    IReadOnlyList<ParameterDecision> Decisions,
    IReadOnlyList<string> ConflictingParameterIds)
{
    public bool HasConflicts => ConflictingParameterIds.Count > 0;
}
