using ConflictResolutionEngine.Core.Model;

namespace ConflictResolutionEngine.Core.Abstractions;

/// <summary>
/// One step in the ordered list that transforms the base graph into the merged graph. Operations are
/// format-independent; adapters translate them into native splices.
/// </summary>
public abstract record MergeOperation;

public sealed record SetFieldOperation(
    EntityId Entity,
    string Field,
    FieldValue Value,
    string Source) : MergeOperation;

public sealed record AddEntityOperation(
    EntityId Entity,
    EntityId Parent,
    int Index,
    EntitySnapshot Snapshot,
    DonorSide Donor,
    IReadOnlyDictionary<string, FieldValue>? Overrides = null) : MergeOperation;

public sealed record RemoveEntityOperation(EntityId Entity) : MergeOperation;

public sealed record MoveEntityOperation(
    EntityId Entity,
    EntityId NewParent,
    int Index) : MergeOperation;

public sealed record ReorderOperation(
    EntityId Parent,
    IReadOnlyList<EntityId> NewChildOrder) : MergeOperation;

public sealed record SetPluginStateOperation(
    EntityId Device,
    PluginStateAssignment Assignment) : MergeOperation;

/// <summary>
/// Replace <see cref="Entity"/>'s native subtree with the donor side's element. A <c>null</c>
/// <see cref="Donor"/> means the base side (restoring the entity to its base native content).
/// </summary>
public sealed record ReplaceNativeSubtreeOperation(
    EntityId Entity,
    DonorSide? Donor) : MergeOperation;
