using ConflictResolutionEngine.Core.Conflicts;
using ConflictResolutionEngine.Core.Model;

namespace ConflictResolutionEngine.Core.Merge;

/// <summary>
/// Result of merging one parent's child sequence: the final order, the reorder conflict (when both
/// sides reordered differently) and the candidate orders for each resolution option.
/// </summary>
public sealed record SequenceMergeResult(
    IReadOnlyList<EntityId> Order,
    Conflict? Conflict,
    IReadOnlyList<EntityId> OursOrder,
    IReadOnlyList<EntityId> TheirsOrder,
    IReadOnlyList<EntityId> BaseOrder)
{
    public bool HasReorderConflict => Conflict is not null;
}
