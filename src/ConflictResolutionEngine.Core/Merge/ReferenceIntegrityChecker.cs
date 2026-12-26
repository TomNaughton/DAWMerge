using ConflictResolutionEngine.Core.Model;

namespace ConflictResolutionEngine.Core.Merge;

/// <summary>One structural or reference-integrity violation in an assembled merged graph.</summary>
public sealed record ReferenceIntegrityViolation(
    EntityId Entity,
    string? Field,
    string Code,
    string Message);

/// <summary>Report returned by <see cref="ReferenceIntegrityChecker"/>.</summary>
public sealed record ReferenceIntegrityReport(IReadOnlyList<ReferenceIntegrityViolation> Violations)
{
    public static ReferenceIntegrityReport Clean { get; } = new([]);

    public bool IsClean => Violations.Count == 0;
}

/// <summary>
/// Verifies the structural and reference integrity of a candidate merged entity set: every
/// reference target exists (or is external), parent/child symmetry holds and no child is listed
/// twice.
/// </summary>
public static class ReferenceIntegrityChecker
{
    public static ReferenceIntegrityReport Check(
        IReadOnlyDictionary<EntityId, ProjectEntity> entities,
        IReadOnlySet<EntityId> externalReferences,
        EntityId? rootId = null)
    {
        ArgumentNullException.ThrowIfNull(entities);
        ArgumentNullException.ThrowIfNull(externalReferences);
        var violations = new List<ReferenceIntegrityViolation>();
        foreach (var pair in entities)
        {
            var entity = pair.Value;
            CheckParent(entities, entity, violations);
            CheckChildren(entities, entity, violations);
            CheckReferences(entities, externalReferences, entity, violations);
        }

        if (rootId is { } root)
        {
            if (!entities.TryGetValue(root, out var rootEntity) || rootEntity.Parent is not null)
            {
                violations.Add(new ReferenceIntegrityViolation(
                    root,
                    null,
                    "root.missing",
                    $"Root entity '{root}' is missing or declares a parent."));
            }
        }

        return violations.Count == 0 ? ReferenceIntegrityReport.Clean : new ReferenceIntegrityReport(violations);
    }

    private static void CheckParent(
        IReadOnlyDictionary<EntityId, ProjectEntity> entities,
        ProjectEntity entity,
        List<ReferenceIntegrityViolation> violations)
    {
        if (entity.Parent is not { } parentId)
        {
            return;
        }

        if (!entities.TryGetValue(parentId, out var parent))
        {
            violations.Add(new ReferenceIntegrityViolation(
                entity.Id,
                null,
                "parent.missing",
                $"Entity '{entity.Id}' declares missing parent '{parentId}'."));
            return;
        }

        if (!Contains(parent.Children, entity.Id))
        {
            violations.Add(new ReferenceIntegrityViolation(
                entity.Id,
                null,
                "parent.not-listing-child",
                $"Parent '{parentId}' does not list child '{entity.Id}'."));
        }
    }

    private static void CheckChildren(
        IReadOnlyDictionary<EntityId, ProjectEntity> entities,
        ProjectEntity entity,
        List<ReferenceIntegrityViolation> violations)
    {
        var seen = new HashSet<EntityId>();
        foreach (var childId in entity.Children)
        {
            if (!seen.Add(childId))
            {
                violations.Add(new ReferenceIntegrityViolation(
                    entity.Id,
                    null,
                    "child.duplicate",
                    $"Entity '{entity.Id}' lists child '{childId}' more than once."));
                continue;
            }

            if (!entities.TryGetValue(childId, out var child))
            {
                violations.Add(new ReferenceIntegrityViolation(
                    entity.Id,
                    null,
                    "child.missing",
                    $"Entity '{entity.Id}' lists missing child '{childId}'."));
                continue;
            }

            if (child.Parent != entity.Id)
            {
                violations.Add(new ReferenceIntegrityViolation(
                    childId,
                    null,
                    "child.parent-mismatch",
                    $"Child '{childId}' of '{entity.Id}' declares parent '{child.Parent?.ToString() ?? "<none>"}'."));
            }
        }
    }

    private static void CheckReferences(
        IReadOnlyDictionary<EntityId, ProjectEntity> entities,
        IReadOnlySet<EntityId> externalReferences,
        ProjectEntity entity,
        List<ReferenceIntegrityViolation> violations)
    {
        foreach (var field in entity.Fields)
        {
            if (field.Value is not ReferenceFieldValue reference)
            {
                continue;
            }

            if (!entities.ContainsKey(reference.Target) && !externalReferences.Contains(reference.Target))
            {
                violations.Add(new ReferenceIntegrityViolation(
                    entity.Id,
                    field.Key,
                    "reference.dangling",
                    $"Field '{field.Key}' of '{entity.Id}' references missing entity '{reference.Target}'."));
            }
        }
    }

    private static bool Contains(IReadOnlyList<EntityId> children, EntityId id)
    {
        foreach (var child in children)
        {
            if (child == id)
            {
                return true;
            }
        }

        return false;
    }
}
