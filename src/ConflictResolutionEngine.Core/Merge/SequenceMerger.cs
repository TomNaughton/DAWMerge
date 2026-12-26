using ConflictResolutionEngine.Core.Conflicts;
using ConflictResolutionEngine.Core.Model;

namespace ConflictResolutionEngine.Core.Merge;

/// <summary>
/// Merges an ordered child list three ways. Surviving common children keep the base relative order
/// (or the reordering side's order); additions are anchored after the nearest preceding surviving
/// base child, with ours additions before theirs additions at the same anchor. Deterministic and
/// free of any format knowledge.
/// </summary>
public static class SequenceMerger
{
    public static SequenceMergeResult Merge(
        EntityId parent,
        IReadOnlyList<EntityId> baseChildren,
        IReadOnlyList<EntityId> oursChildren,
        IReadOnlyList<EntityId> theirsChildren,
        IReadOnlyList<EntityId> additionsOurs,
        IReadOnlyList<EntityId> additionsTheirs)
    {
        return Merge(parent, parent.ToString(), baseChildren, oursChildren, theirsChildren, additionsOurs, additionsTheirs, null);
    }

    public static SequenceMergeResult Merge(
        EntityId parent,
        string parentKey,
        IReadOnlyList<EntityId> baseChildren,
        IReadOnlyList<EntityId> oursChildren,
        IReadOnlyList<EntityId> theirsChildren,
        IReadOnlyList<EntityId> additionsOurs,
        IReadOnlyList<EntityId> additionsTheirs,
        Func<Conflict, string?>? optionResolver)
    {
        ArgumentNullException.ThrowIfNull(baseChildren);
        ArgumentNullException.ThrowIfNull(oursChildren);
        ArgumentNullException.ThrowIfNull(theirsChildren);
        ArgumentNullException.ThrowIfNull(additionsOurs);
        ArgumentNullException.ThrowIfNull(additionsTheirs);

        var oursSet = new HashSet<EntityId>(oursChildren);
        var theirsSet = new HashSet<EntityId>(theirsChildren);
        var baseCommon = new List<EntityId>();
        foreach (var child in baseChildren)
        {
            if (oursSet.Contains(child) && theirsSet.Contains(child))
            {
                baseCommon.Add(child);
            }
        }

        var commonSet = new HashSet<EntityId>(baseCommon);
        var oursCommon = Filter(oursChildren, commonSet);
        var theirsCommon = Filter(theirsChildren, commonSet);

        var oursReordered = !SequenceEqual(oursCommon, baseCommon);
        var theirsReordered = !SequenceEqual(theirsCommon, baseCommon);
        var conflict = oursReordered && theirsReordered && !SequenceEqual(oursCommon, theirsCommon)
            ? MergeConflictFactory.CreateEntityConflict(
                parent,
                parentKey,
                ConflictKind.Reorder,
                "Both sides reordered the same child list differently.")
            : null;

        var chosenCommon = oursCommon;
        if (conflict is not null)
        {
            var optionId = optionResolver?.Invoke(conflict);
            if (string.Equals(optionId, MergeConflictFactory.OptionTheirs, StringComparison.Ordinal))
            {
                chosenCommon = theirsCommon;
            }
            else if (string.Equals(optionId, MergeConflictFactory.OptionBase, StringComparison.Ordinal))
            {
                chosenCommon = baseCommon;
            }
        }
        else if (theirsReordered && !oursReordered)
        {
            chosenCommon = theirsCommon;
        }

        var order = BuildOrder(chosenCommon, oursChildren, theirsChildren, additionsOurs, additionsTheirs, commonSet);
        var oursOrder = BuildOrder(oursCommon, oursChildren, theirsChildren, additionsOurs, additionsTheirs, commonSet);
        var theirsOrder = BuildOrder(theirsCommon, oursChildren, theirsChildren, additionsOurs, additionsTheirs, commonSet);
        var baseOrder = BuildOrder(baseCommon, oursChildren, theirsChildren, additionsOurs, additionsTheirs, commonSet);

        return new SequenceMergeResult(order, conflict, oursOrder, theirsOrder, baseOrder);
    }

    private static List<EntityId> BuildOrder(
        List<EntityId> commonOrder,
        IReadOnlyList<EntityId> oursChildren,
        IReadOnlyList<EntityId> theirsChildren,
        IReadOnlyList<EntityId> additionsOurs,
        IReadOnlyList<EntityId> additionsTheirs,
        HashSet<EntityId> survivingCommon)
    {
        var beforeFirst = new List<EntityId>();
        var anchored = new Dictionary<EntityId, List<EntityId>>();
        AddAnchored(additionsOurs, oursChildren, survivingCommon, beforeFirst, anchored);
        AddAnchored(additionsTheirs, theirsChildren, survivingCommon, beforeFirst, anchored);

        var result = new List<EntityId>(commonOrder.Count + beforeFirst.Count);
        result.AddRange(beforeFirst);
        foreach (var common in commonOrder)
        {
            result.Add(common);
            if (anchored.TryGetValue(common, out var additions))
            {
                result.AddRange(additions);
            }
        }

        return result;
    }

    private static void AddAnchored(
        IReadOnlyList<EntityId> additions,
        IReadOnlyList<EntityId> sideChildren,
        HashSet<EntityId> survivingCommon,
        List<EntityId> beforeFirst,
        Dictionary<EntityId, List<EntityId>> anchored)
    {
        var seen = new HashSet<EntityId>();
        foreach (var addition in additions)
        {
            if (!seen.Add(addition))
            {
                continue;
            }

            var anchor = FindAnchor(addition, sideChildren, survivingCommon);
            if (anchor is null)
            {
                beforeFirst.Add(addition);
                continue;
            }

            if (!anchored.TryGetValue(anchor.Value, out var list))
            {
                list = [];
                anchored[anchor.Value] = list;
            }

            list.Add(addition);
        }
    }

    private static EntityId? FindAnchor(
        EntityId addition,
        IReadOnlyList<EntityId> sideChildren,
        HashSet<EntityId> survivingCommon)
    {
        EntityId? anchor = null;
        foreach (var child in sideChildren)
        {
            if (child == addition)
            {
                break;
            }

            if (survivingCommon.Contains(child))
            {
                anchor = child;
            }
        }

        return anchor;
    }

    private static List<EntityId> Filter(IReadOnlyList<EntityId> children, HashSet<EntityId> allowed)
    {
        var result = new List<EntityId>(children.Count);
        foreach (var child in children)
        {
            if (allowed.Contains(child))
            {
                result.Add(child);
            }
        }

        return result;
    }

    private static bool SequenceEqual(List<EntityId> left, List<EntityId> right)
    {
        if (left.Count != right.Count)
        {
            return false;
        }

        for (var index = 0; index < left.Count; index++)
        {
            if (left[index] != right[index])
            {
                return false;
            }
        }

        return true;
    }
}
