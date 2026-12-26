using ConflictResolutionEngine.Core.Conflicts;
using ConflictResolutionEngine.Core.Merge;
using ConflictResolutionEngine.Core.Model;

namespace ConflictResolutionEngine.Tests.Core;

public sealed class MergeConflictFactoryTests
{
    private static readonly EntityId TrackId = new(EntityKind.Track, "track:1");

    [Fact]
    public void ConflictId_IsStable_AndDependsOnKindEntityAndField()
    {
        var first = DeterministicId.ConflictId(ConflictKind.FieldValue, "Session:s/Track:t", "volume");
        var second = DeterministicId.ConflictId(ConflictKind.FieldValue, "Session:s/Track:t", "volume");
        var otherKind = DeterministicId.ConflictId(ConflictKind.DeleteModify, "Session:s/Track:t", "volume");
        var otherField = DeterministicId.ConflictId(ConflictKind.FieldValue, "Session:s/Track:t", "pan");

        Assert.Equal(first, second);
        Assert.StartsWith("C-", first, StringComparison.Ordinal);
        Assert.Equal(12, first.Length);
        Assert.NotEqual(first, otherKind);
        Assert.NotEqual(first, otherField);
    }

    [Fact]
    public void Options_MatchEachConflictKind()
    {
        Assert.Equal(["ours", "theirs", "base"], ids(ConflictKind.FieldValue));
        Assert.Equal(["ours", "theirs", "base"], ids(ConflictKind.DeleteModify));
        Assert.Equal(["ours", "theirs", "both"], ids(ConflictKind.AddAdd));
        Assert.Equal(["ours", "theirs", "base"], ids(ConflictKind.Reorder));
        Assert.Equal(["ours", "theirs"], ids(ConflictKind.OpaqueChange));
        Assert.Equal(["ours", "theirs"], ids(ConflictKind.ReferenceIntegrity));
        Assert.Equal(["ours", "theirs"], ids(ConflictKind.PluginOpaqueState));
        Assert.Equal(["ours", "theirs"], ids(ConflictKind.PluginResidualState));
        Assert.Equal(["ours", "theirs", "merged-blob"], ids(ConflictKind.PluginResidualState, hasMergedBlob: true));

        static string[] ids(ConflictKind kind, bool hasMergedBlob = false)
        {
            return MergeConflictFactory.OptionsFor(kind, hasMergedBlob).Select(option => option.Id).ToArray();
        }
    }

    [Fact]
    public void FieldConflict_CarriesStableIdOptionsAndValues()
    {
        var baseValue = new NumberFieldValue(0.5, ValueUnit.LinearGain, "0.5");
        var oursValue = new NumberFieldValue(0.75, ValueUnit.LinearGain, "0.75");
        var theirsValue = new NumberFieldValue(0.25, ValueUnit.LinearGain, "0.25");
        var first = MergeConflictFactory.CreateFieldConflict(TrackId, "Session:s/Track:1", "volume", baseValue, oursValue, theirsValue);
        var second = MergeConflictFactory.CreateFieldConflict(TrackId, "Session:s/Track:1", "volume", baseValue, oursValue, theirsValue);

        Assert.Equal(first.Id, second.Id);
        Assert.Equal(ConflictKind.FieldValue, first.Kind);
        Assert.Equal(baseValue, first.BaseValue);
        Assert.Equal(oursValue, first.OursValue);
        Assert.Equal(theirsValue, first.TheirsValue);
        Assert.Equal(3, first.Options.Count);
        Assert.False(first.IsResolved);
    }

    [Fact]
    public void EveryConflictKind_HasOptions_AndCanBeResolved()
    {
        foreach (var kind in Enum.GetValues<ConflictKind>())
        {
            var conflict = MergeConflictFactory.CreateEntityConflict(TrackId, "Session:s/Track:1", kind, "test");
            Assert.NotEmpty(conflict.Options);
            var option = conflict.Options[0];
            var resolved = conflict.Resolve(new ConflictResolution(
                option.Id,
                option.Action,
                "tester",
                DateTimeOffset.UnixEpoch));
            Assert.True(resolved.IsResolved);
            Assert.Equal(option.Id, resolved.Resolution!.OptionId);
        }
    }

    [Fact]
    public void AcousticScope_IncludesTrackAndClipWindow_AndCosmeticIsNotAudible()
    {
        var sessionId = new EntityId(EntityKind.Session, "session:1");
        var clipId = new EntityId(EntityKind.Clip, "clip:1");
        var builder = new ProjectGraphBuilder("test.format", "1", 1)
            .AddEntity(sessionId, EntityKind.Session)
            .AddEntity(TrackId, EntityKind.Track, sessionId, "Drums")
            .AddEntity(clipId, EntityKind.Clip, TrackId, "Kick")
            .AddChild(sessionId, TrackId)
            .AddChild(TrackId, clipId)
            .SetField(clipId, "clip.start", new NumberFieldValue(4, ValueUnit.Beats, "4"))
            .SetField(clipId, "clip.end", new NumberFieldValue(8, ValueUnit.Beats, "8"));
        var graph = builder.Build().WithTimeline(new TimelineProjection([], 16));

        var volumeScope = MergeConflictFactory.BuildScope(graph, clipId, "volume", new FieldDescriptor("volume"));
        Assert.Contains(TrackId, volumeScope.TrackIds);
        Assert.Equal(4, volumeScope.StartSeconds);
        Assert.Equal(8, volumeScope.EndSeconds);
        Assert.True(volumeScope.RequiresAudibleCheck);

        var nameScope = MergeConflictFactory.BuildScope(
            graph,
            clipId,
            "name",
            new FieldDescriptor("name", Sensitivity: FieldSensitivity.Cosmetic));
        Assert.False(nameScope.RequiresAudibleCheck);

        var trackScope = MergeConflictFactory.BuildScope(graph, TrackId, "volume", null);
        Assert.Equal(0, trackScope.StartSeconds);
        Assert.Equal(16, trackScope.EndSeconds);
    }
}
