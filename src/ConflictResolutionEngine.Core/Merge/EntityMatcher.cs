using ConflictResolutionEngine.Core.Model;

namespace ConflictResolutionEngine.Core.Merge;

/// <summary>One entity as it appears on each side of the merge (any side may be <c>null</c>).</summary>
public sealed record EntityTriple(
    EntityId Id,
    ProjectEntity? Base,
    ProjectEntity? Ours,
    ProjectEntity? Theirs)
{
    public bool IsAddAdd => Base is null && Ours is not null && Theirs is not null;
}

/// <summary>
/// Output of <see cref="EntityMatcher"/>: matched triples plus side-only additions. Children of a
/// side-only added parent are captured by that parent's snapshot and are not listed again.
/// </summary>
public sealed record EntityMatching(
    IReadOnlyList<EntityTriple> Triples,
    IReadOnlyList<EntityTriple> OursOnly,
    IReadOnlyList<EntityTriple> TheirsOnly)
{
    public EntityTriple? FindTriple(EntityId id)
    {
        foreach (var triple in Triples)
        {
            if (triple.Id == id)
            {
                return triple;
            }
        }

        return null;
    }
}

/// <summary>
/// Matches entities purely by full <see cref="EntityId"/> (no fuzzy pairing). Entities present in
/// ours and theirs but not base are marked AddAdd; entities only on one side become additions, with
/// descendants of an added parent carried in that parent's snapshot.
/// </summary>
public static class EntityMatcher
{
    public static EntityMatching Match(ProjectGraph baseGraph, ProjectGraph ours, ProjectGraph theirs)
    {
        ArgumentNullException.ThrowIfNull(baseGraph);
        ArgumentNullException.ThrowIfNull(ours);
        ArgumentNullException.ThrowIfNull(theirs);

        var order = new List<EntityId>();
        var seen = new HashSet<EntityId>();
        AddOrder(baseGraph, order, seen);
        AddOrder(ours, order, seen);
        AddOrder(theirs, order, seen);

        var triples = new List<EntityTriple>();
        var oursOnlyRaw = new List<EntityTriple>();
        var theirsOnlyRaw = new List<EntityTriple>();
        foreach (var id in order)
        {
            baseGraph.TryGetEntity(id, out var baseEntity);
            ours.TryGetEntity(id, out var oursEntity);
            theirs.TryGetEntity(id, out var theirsEntity);
            var hasBase = baseEntity is not null;
            var hasOurs = oursEntity is not null;
            var hasTheirs = theirsEntity is not null;
            if (hasBase || (hasOurs && hasTheirs))
            {
                triples.Add(new EntityTriple(id, baseEntity, oursEntity, theirsEntity));
            }
            else if (hasOurs)
            {
                oursOnlyRaw.Add(new EntityTriple(id, null, oursEntity, null));
            }
            else if (hasTheirs)
            {
                theirsOnlyRaw.Add(new EntityTriple(id, null, null, theirsEntity));
            }
        }

        var oursOnly = FilterCarried(oursOnlyRaw);
        var theirsOnly = FilterCarried(theirsOnlyRaw);
        return new EntityMatching(triples, oursOnly, theirsOnly);
    }

    private static List<EntityTriple> FilterCarried(List<EntityTriple> candidates)
    {
        var ids = new HashSet<EntityId>();
        foreach (var candidate in candidates)
        {
            ids.Add(candidate.Id);
        }

        var result = new List<EntityTriple>(candidates.Count);
        foreach (var candidate in candidates)
        {
            var entity = candidate.Ours ?? candidate.Theirs;
            if (entity?.Parent is { } parentId && ids.Contains(parentId))
            {
                continue;
            }

            result.Add(candidate);
        }

        return result;
    }

    private static void AddOrder(ProjectGraph graph, List<EntityId> order, HashSet<EntityId> seen)
    {
        Visit(graph, graph.RootId, order, seen, new HashSet<EntityId>());
    }

    private static void Visit(
        ProjectGraph graph,
        EntityId id,
        List<EntityId> order,
        HashSet<EntityId> seen,
        HashSet<EntityId> local)
    {
        if (!local.Add(id))
        {
            return;
        }

        if (seen.Add(id))
        {
            order.Add(id);
        }

        if (!graph.TryGetEntity(id, out var entity) || entity is null)
        {
            return;
        }

        foreach (var child in entity.Children)
        {
            Visit(graph, child, order, seen, local);
        }
    }
}
