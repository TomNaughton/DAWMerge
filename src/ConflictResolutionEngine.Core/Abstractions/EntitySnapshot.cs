using ConflictResolutionEngine.Core.Model;

namespace ConflictResolutionEngine.Core.Abstractions;

/// <summary>
/// Captures an entity and its whole subtree so a donor-side addition can be imported independently of
/// the donor graph.
/// </summary>
public sealed record EntitySnapshot(
    ProjectEntity Entity,
    IReadOnlyList<EntitySnapshot> Children)
{
    public static EntitySnapshot Capture(ProjectGraph graph, EntityId entityId)
    {
        ArgumentNullException.ThrowIfNull(graph);
        var entity = graph.Entity(entityId);
        var children = new List<EntitySnapshot>(entity.Children.Count);
        foreach (var childId in entity.Children)
        {
            children.Add(Capture(graph, childId));
        }

        return new EntitySnapshot(entity, children);
    }
}
