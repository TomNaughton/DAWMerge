using ConflictResolutionEngine.Core.Model;

namespace ConflictResolutionEngine.Core.Diff;

/// <summary>Classification of an <see cref="EntityChange"/>.</summary>
public enum EntityChangeType
{
    Added,
    Removed,
    Modified,
    Moved,
    Reordered,
}

/// <summary>
/// One entity-level change between two project graphs, matched by <see cref="EntityId"/>.
/// <see cref="EntityChangeType.Modified"/> carries field changes; <see cref="EntityChangeType.Moved"/>
/// carries a parent change (<see cref="PreviousParent"/> → <see cref="Parent"/>);
/// <see cref="EntityChangeType.Reordered"/> carries sibling indices inside the same parent. An entity
/// that was both reordered/moved and modified keeps its field changes in <see cref="Fields"/>.
/// </summary>
public sealed record EntityChange(
    EntityId EntityId,
    EntityKind Kind,
    EntityChangeType ChangeType,
    string KeyPath,
    string DisplayPath,
    IReadOnlyList<FieldChange> Fields,
    EntityId? Parent = null,
    EntityId? PreviousParent = null,
    int? BeforeIndex = null,
    int? AfterIndex = null);
