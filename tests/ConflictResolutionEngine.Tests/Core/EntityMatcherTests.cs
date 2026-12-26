using ConflictResolutionEngine.Core.Merge;
using ConflictResolutionEngine.Core.Model;

namespace ConflictResolutionEngine.Tests.Core;

public sealed class EntityMatcherTests
{
    private static readonly EntityId SessionId = new(EntityKind.Session, "session:1");

    [Fact]
    public void Match_ReturnsTriplesAndSideOnlyLists()
    {
        var trackA = new EntityId(EntityKind.Track, "track:A");
        var trackB = new EntityId(EntityKind.Track, "track:B");
        var trackC = new EntityId(EntityKind.Track, "track:C");
        var baseGraph = BuildGraph([trackA]);
        var ours = BuildGraph([trackA, trackB]);
        var theirs = BuildGraph([trackA, trackC]);

        var matching = EntityMatcher.Match(baseGraph, ours, theirs);

        Assert.Equal(2, matching.Triples.Count);
        Assert.Contains(matching.Triples, triple => triple.Id == SessionId);
        Assert.Contains(matching.Triples, triple => triple.Id == trackA && triple.Base is not null && triple.Ours is not null && triple.Theirs is not null);
        var oursOnly = Assert.Single(matching.OursOnly);
        Assert.Equal(trackB, oursOnly.Id);
        Assert.NotNull(oursOnly.Ours);
        Assert.Null(oursOnly.Base);
        Assert.Null(oursOnly.Theirs);
        var theirsOnly = Assert.Single(matching.TheirsOnly);
        Assert.Equal(trackC, theirsOnly.Id);
    }

    [Fact]
    public void Match_MarksAddAdd_WhenIdPresentInOursAndTheirsButNotBase()
    {
        var track = new EntityId(EntityKind.Track, "track:new");
        var matching = EntityMatcher.Match(BuildGraph([]), BuildGraph([track]), BuildGraph([track]));

        var triple = matching.FindTriple(track);
        Assert.NotNull(triple);
        Assert.True(triple!.IsAddAdd);
        Assert.Null(triple.Base);
        Assert.NotNull(triple.Ours);
        Assert.NotNull(triple.Theirs);
        Assert.Empty(matching.OursOnly);
        Assert.Empty(matching.TheirsOnly);
    }

    [Fact]
    public void Match_DoesNotFuzzyPairRemovedWithDifferentAddedEntity()
    {
        var removed = new EntityId(EntityKind.Track, "track:A");
        var added = new EntityId(EntityKind.Track, "track:B");
        var matching = EntityMatcher.Match(BuildGraph([removed]), BuildGraph([]), BuildGraph([added]));

        var triple = matching.FindTriple(removed);
        Assert.NotNull(triple);
        Assert.NotNull(triple!.Base);
        Assert.Null(triple.Ours);
        Assert.Null(triple.Theirs);
        var theirsOnly = Assert.Single(matching.TheirsOnly);
        Assert.Equal(added, theirsOnly.Id);
        Assert.Empty(matching.OursOnly);
    }

    [Fact]
    public void Match_ChildOfAddedParent_IsCarriedInSnapshotOnly()
    {
        var track = new EntityId(EntityKind.Track, "track:new");
        var clip = new EntityId(EntityKind.Clip, "clip:new");
        var builder = new ProjectGraphBuilder("test.format", "1", 1)
            .AddEntity(SessionId, EntityKind.Session)
            .AddEntity(track, EntityKind.Track, SessionId, "New")
            .AddEntity(clip, EntityKind.Clip, track, "Clip")
            .AddChild(SessionId, track)
            .AddChild(track, clip);
        var ours = builder.Build();
        var matching = EntityMatcher.Match(BuildGraph([]), ours, BuildGraph([]));

        var oursOnly = Assert.Single(matching.OursOnly);
        Assert.Equal(track, oursOnly.Id);
        Assert.DoesNotContain(matching.OursOnly, entry => entry.Id == clip);
        Assert.DoesNotContain(matching.Triples, entry => entry.Id == clip);
    }

    private static ProjectGraph BuildGraph(EntityId[] trackIds)
    {
        var builder = new ProjectGraphBuilder("test.format", "1", 1)
            .AddEntity(SessionId, EntityKind.Session);
        foreach (var trackId in trackIds)
        {
            builder
                .AddEntity(trackId, EntityKind.Track, SessionId, trackId.LocalId)
                .AddChild(SessionId, trackId);
        }

        return builder.Build();
    }
}
