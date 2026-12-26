using ConflictResolutionEngine.Core.Merge;
using ConflictResolutionEngine.Core.Model;

namespace ConflictResolutionEngine.Tests.Core;

public sealed class ReferenceIntegrityTests
{
    private static readonly EntityId SessionId = new(EntityKind.Session, "session:1");
    private static readonly EntityId TrackId = new(EntityKind.Track, "track:1");

    [Fact]
    public void CleanGraph_HasNoViolations()
    {
        var entities = new Dictionary<EntityId, ProjectEntity>
        {
            [SessionId] = Entity(SessionId, EntityKind.Session, null, [TrackId]),
            [TrackId] = Entity(TrackId, EntityKind.Track, SessionId, []),
        };

        var report = ReferenceIntegrityChecker.Check(entities, new HashSet<EntityId>(), SessionId);

        Assert.True(report.IsClean);
    }

    [Fact]
    public void DanglingReference_IsReported()
    {
        var missing = new EntityId(EntityKind.Track, "track:missing");
        var fields = new Dictionary<string, FieldValue> { ["selected"] = new ReferenceFieldValue(missing) };
        var entities = new Dictionary<EntityId, ProjectEntity>
        {
            [SessionId] = new ProjectEntity(SessionId, EntityKind.Session, null, "S", [], fields, null, ContentHash.OfString("s"), false),
        };

        var report = ReferenceIntegrityChecker.Check(entities, new HashSet<EntityId>(), SessionId);

        var violation = Assert.Single(report.Violations);
        Assert.Equal("reference.dangling", violation.Code);
        Assert.Equal("selected", violation.Field);

        var withExternal = ReferenceIntegrityChecker.Check(entities, new HashSet<EntityId> { missing }, SessionId);
        Assert.True(withExternal.IsClean);
    }

    [Fact]
    public void MissingParent_AndSymmetryViolations_AreReported()
    {
        var missingParent = new EntityId(EntityKind.Track, "track:gone");
        var orphan = new EntityId(EntityKind.Clip, "clip:1");
        var entities = new Dictionary<EntityId, ProjectEntity>
        {
            [orphan] = Entity(orphan, EntityKind.Clip, missingParent, []),
        };

        var report = ReferenceIntegrityChecker.Check(entities, new HashSet<EntityId>());

        Assert.Contains(report.Violations, violation => violation.Code == "parent.missing" && violation.Entity == orphan);
    }

    [Fact]
    public void DuplicateChild_IsReported()
    {
        var entities = new Dictionary<EntityId, ProjectEntity>
        {
            [SessionId] = Entity(SessionId, EntityKind.Session, null, [TrackId, TrackId]),
            [TrackId] = Entity(TrackId, EntityKind.Track, SessionId, []),
        };

        var report = ReferenceIntegrityChecker.Check(entities, new HashSet<EntityId>(), SessionId);

        Assert.Contains(report.Violations, violation => violation.Code == "child.duplicate");
    }

    private static ProjectEntity Entity(EntityId id, EntityKind kind, EntityId? parent, IReadOnlyList<EntityId> children)
    {
        return new ProjectEntity(
            id,
            kind,
            parent,
            id.LocalId,
            children,
            new Dictionary<string, FieldValue>(StringComparer.Ordinal),
            null,
            ContentHash.OfString(id.ToString()),
            false);
    }
}
