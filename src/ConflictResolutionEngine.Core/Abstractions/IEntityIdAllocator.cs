using ConflictResolutionEngine.Core.Model;

namespace ConflictResolutionEngine.Core.Abstractions;

/// <summary>
/// Deterministic per-adapter allocation of fresh native ids for entities imported from a donor side
/// (ALS integers, DAWproject <c>idN</c>, RPP derived GUIDs).
/// </summary>
public interface IEntityIdAllocator
{
    EntityId Allocate(EntityKind kind, EntityId donorId, DonorSide side);
}
