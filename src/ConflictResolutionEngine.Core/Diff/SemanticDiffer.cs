using ConflictResolutionEngine.Core.Abstractions;
using ConflictResolutionEngine.Core.Model;

namespace ConflictResolutionEngine.Core.Diff;

/// <summary>
/// Format-independent semantic diff between two lifted project graphs. Entities are matched by
/// <see cref="EntityId"/> only (no fuzzy pairing); fields are compared per entity using
/// <see cref="FieldValueComparer"/> with the field descriptor's tolerance when enabled.
/// </summary>
public static class SemanticDiffer
{
    private const string PluginStateField = "plugin.state";
    private const string PluginStateMediaType = "plugin-state";

    private static readonly IReadOnlyDictionary<string, FieldValue> EmptyFields =
        new Dictionary<string, FieldValue>(StringComparer.Ordinal);

    public static SemanticDiff Diff(ProjectGraph left, ProjectGraph right, DiffOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(left);
        ArgumentNullException.ThrowIfNull(right);
        options ??= DiffOptions.Default;
        if (!string.Equals(left.FormatId, right.FormatId, StringComparison.Ordinal))
        {
            throw new ArgumentException(
                $"Cannot diff project graphs of different formats ('{left.FormatId}' vs '{right.FormatId}').",
                nameof(right));
        }

        var rightOrder = PreOrder(right);
        var leftOrder = PreOrder(left);
        var order = new List<EntityId>(rightOrder.Count + leftOrder.Count);
        order.AddRange(rightOrder);
        var known = new HashSet<EntityId>(rightOrder);
        foreach (var id in leftOrder)
        {
            if (known.Add(id))
            {
                order.Add(id);
            }
        }

        var reorders = options.DetectReorders ? ComputeReorders(left, right) : null;
        var changes = new List<EntityChange>();
        foreach (var id in order)
        {
            left.TryGetEntity(id, out var leftEntity);
            right.TryGetEntity(id, out var rightEntity);
            if (leftEntity is null && rightEntity is null)
            {
                continue;
            }

            if (leftEntity is null)
            {
                changes.Add(CreateAdded(right, rightEntity!, options.PluginStateDiffHook));
                continue;
            }

            if (rightEntity is null)
            {
                changes.Add(CreateRemoved(left, leftEntity, options.PluginStateDiffHook));
                continue;
            }

            var fieldChanges = CompareFields(leftEntity.Fields, rightEntity.Fields, options.Tolerant, options.PluginStateDiffHook);
            var parentChanged = leftEntity.Parent != rightEntity.Parent;
            var reordered = reorders is not null && reorders.Contains(id);
            if (fieldChanges.Count == 0 && !parentChanged && !reordered)
            {
                continue;
            }

            var changeType = parentChanged
                ? EntityChangeType.Moved
                : reordered ? EntityChangeType.Reordered : EntityChangeType.Modified;
            changes.Add(new EntityChange(
                id,
                rightEntity.Kind,
                changeType,
                right.PathOf(id).KeyString(),
                right.DisplayPath(id),
                fieldChanges,
                rightEntity.Parent,
                parentChanged ? leftEntity.Parent : null,
                IndexInParent(left, id),
                IndexInParent(right, id)));
        }

        return new SemanticDiff(right.FormatId, changes, Summarize(changes));
    }

    private static EntityChange CreateAdded(ProjectGraph right, ProjectEntity entity, IPluginStateDiffHook? pluginStateHook)
    {
        var fields = CompareFields(EmptyFields, entity.Fields, tolerant: true, pluginStateHook);
        return new EntityChange(
            entity.Id,
            entity.Kind,
            EntityChangeType.Added,
            right.PathOf(entity.Id).KeyString(),
            right.DisplayPath(entity.Id),
            fields,
            entity.Parent,
            null,
            null,
            IndexInParent(right, entity.Id));
    }

    private static EntityChange CreateRemoved(ProjectGraph left, ProjectEntity entity, IPluginStateDiffHook? pluginStateHook)
    {
        var fields = CompareFields(entity.Fields, EmptyFields, tolerant: true, pluginStateHook);
        return new EntityChange(
            entity.Id,
            entity.Kind,
            EntityChangeType.Removed,
            left.PathOf(entity.Id).KeyString(),
            left.DisplayPath(entity.Id),
            fields,
            entity.Parent,
            null,
            IndexInParent(left, entity.Id),
            null);
    }

    private static List<FieldChange> CompareFields(
        IReadOnlyDictionary<string, FieldValue> before,
        IReadOnlyDictionary<string, FieldValue> after,
        bool tolerant,
        IPluginStateDiffHook? pluginStateHook)
    {
        var changes = new List<FieldChange>();
        var visited = new HashSet<string>(StringComparer.Ordinal);
        foreach (var name in before.Keys)
        {
            visited.Add(name);
            var hasBefore = before.TryGetValue(name, out var beforeValue);
            var hasAfter = after.TryGetValue(name, out var afterValue);
            if (hasBefore && hasAfter)
            {
                var descriptor = DescriptorFor(name, afterValue ?? beforeValue);
                var comparer = tolerant ? FieldValueComparer.Tolerant(descriptor) : FieldValueComparer.Exact;
                if (comparer.Equals(beforeValue, afterValue))
                {
                    continue;
                }

                changes.Add(CreateFieldChange(name, beforeValue, afterValue, descriptor, pluginStateHook));
            }
            else if (hasBefore)
            {
                changes.Add(CreateFieldChange(name, beforeValue, null, DescriptorFor(name, beforeValue), pluginStateHook));
            }
            else if (hasAfter)
            {
                changes.Add(CreateFieldChange(name, null, afterValue, DescriptorFor(name, afterValue), pluginStateHook));
            }
        }

        foreach (var pair in after)
        {
            if (!visited.Add(pair.Key))
            {
                continue;
            }

            changes.Add(CreateFieldChange(pair.Key, null, pair.Value, DescriptorFor(pair.Key, pair.Value), pluginStateHook));
        }

        return changes;
    }

    private static FieldChange CreateFieldChange(
        string fieldName,
        FieldValue? before,
        FieldValue? after,
        FieldDescriptor descriptor,
        IPluginStateDiffHook? pluginStateHook)
    {
        var pluginState = BuildPluginStateChange(fieldName, before, after);
        if (pluginState is not null && pluginStateHook is not null)
        {
            pluginState = pluginStateHook.Describe(pluginState, before as BlobFieldValue, after as BlobFieldValue);
        }

        return new FieldChange(
            fieldName,
            before,
            after,
            descriptor,
            FieldValueDisplay.Format(before),
            FieldValueDisplay.Format(after),
            pluginState);
    }

    private static PluginStateChange? BuildPluginStateChange(string fieldName, FieldValue? before, FieldValue? after)
    {
        var beforeBlob = before as BlobFieldValue;
        var afterBlob = after as BlobFieldValue;
        var isPluginState = string.Equals(fieldName, PluginStateField, StringComparison.Ordinal)
            || string.Equals(beforeBlob?.MediaType, PluginStateMediaType, StringComparison.Ordinal)
            || string.Equals(afterBlob?.MediaType, PluginStateMediaType, StringComparison.Ordinal);
        if (!isPluginState || (beforeBlob is null && afterBlob is null))
        {
            return null;
        }

        return new PluginStateChange(
            fieldName,
            afterBlob?.NativeEncoding ?? beforeBlob?.NativeEncoding,
            afterBlob?.MediaType ?? beforeBlob?.MediaType,
            beforeBlob?.Hash,
            afterBlob?.Hash,
            beforeBlob?.Length,
            afterBlob?.Length);
    }

    private static FieldDescriptor DescriptorFor(string fieldName, FieldValue? value)
    {
        var unit = value is NumberFieldValue number ? number.Unit : ValueUnit.None;
        return new FieldDescriptor(fieldName, unit);
    }


    private static int? IndexInParent(ProjectGraph graph, EntityId id)
    {
        var entity = graph.Entity(id);
        if (entity.Parent is not { } parentId)
        {
            return null;
        }

        var siblings = graph.Entity(parentId).Children;
        for (var index = 0; index < siblings.Count; index++)
        {
            if (siblings[index] == id)
            {
                return index;
            }
        }

        return null;
    }

    /// <summary>
    /// Returns the ids of shared entities whose relative order among the shared siblings changed.
    /// Insertions/removals alone do not count as reorders.
    /// </summary>
    private static HashSet<EntityId> ComputeReorders(ProjectGraph left, ProjectGraph right)
    {
        var result = new HashSet<EntityId>();
        foreach (var pair in left.Entities)
        {
            var parentId = pair.Key;
            var leftChildren = pair.Value.Children;
            if (leftChildren.Count < 2 || !right.TryGetEntity(parentId, out var rightParent) || rightParent is null)
            {
                continue;
            }

            var rightChildren = rightParent.Children;
            var rightSet = new HashSet<EntityId>(rightChildren);
            var leftSet = new HashSet<EntityId>(leftChildren);
            var leftCommon = new List<EntityId>();
            foreach (var child in leftChildren)
            {
                if (rightSet.Contains(child))
                {
                    leftCommon.Add(child);
                }
            }

            if (leftCommon.Count < 2)
            {
                continue;
            }

            var rightCommon = new List<EntityId>();
            foreach (var child in rightChildren)
            {
                if (leftSet.Contains(child))
                {
                    rightCommon.Add(child);
                }
            }

            if (SequencesEqual(leftCommon, rightCommon))
            {
                continue;
            }

            for (var index = 0; index < leftCommon.Count; index++)
            {
                if (leftCommon[index] != rightCommon[index])
                {
                    result.Add(leftCommon[index]);
                }
            }
        }

        return result;
    }

    private static bool SequencesEqual(List<EntityId> left, List<EntityId> right)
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

    private static List<EntityId> PreOrder(ProjectGraph graph)
    {
        var order = new List<EntityId>(graph.Entities.Count);
        Visit(graph, graph.RootId, order, new HashSet<EntityId>());
        return order;
    }

    private static void Visit(ProjectGraph graph, EntityId id, List<EntityId> order, HashSet<EntityId> seen)
    {
        if (!seen.Add(id) || !graph.TryGetEntity(id, out var entity) || entity is null)
        {
            return;
        }

        order.Add(id);
        foreach (var child in entity.Children)
        {
            Visit(graph, child, order, seen);
        }
    }

    private static DiffSummary Summarize(IReadOnlyList<EntityChange> changes)
    {
        var added = 0;
        var removed = 0;
        var modified = 0;
        var moved = 0;
        var reordered = 0;
        var fieldChanges = 0;
        var pluginStateChanges = 0;
        foreach (var change in changes)
        {
            switch (change.ChangeType)
            {
                case EntityChangeType.Added:
                    added++;
                    break;
                case EntityChangeType.Removed:
                    removed++;
                    break;
                case EntityChangeType.Modified:
                    modified++;
                    break;
                case EntityChangeType.Moved:
                    moved++;
                    break;
                case EntityChangeType.Reordered:
                    reordered++;
                    break;
                default:
                    break;
            }

            fieldChanges += change.Fields.Count;
            foreach (var field in change.Fields)
            {
                if (field.PluginState is not null)
                {
                    pluginStateChanges++;
                }
            }
        }

        return new DiffSummary(added, removed, modified, moved, reordered, fieldChanges, pluginStateChanges);
    }
}

