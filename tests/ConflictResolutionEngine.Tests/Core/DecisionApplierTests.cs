using ConflictResolutionEngine.Core.Merge;
using ConflictResolutionEngine.Core.Model;
using ConflictResolutionEngine.Core.State;

namespace ConflictResolutionEngine.Tests.Core;

public sealed class DecisionApplierTests
{
    private static readonly DateTimeOffset When = new(2026, 12, 26, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Apply_TakeTheirs_TakeBase_TakeOurs_SubstitutesFieldValueAndResolvesConflict()
    {
        var baseGraph = MergeTestGraphs.Build([MergeTestGraphs.Track("track:1", MergeTestGraphs.Fields(("volume", MergeTestGraphs.Number(0.5))))]);
        var ours = MergeTestGraphs.Build([MergeTestGraphs.Track("track:1", MergeTestGraphs.Fields(("volume", MergeTestGraphs.Number(0.75))))]);
        var theirs = MergeTestGraphs.Build([MergeTestGraphs.Track("track:1", MergeTestGraphs.Fields(("volume", MergeTestGraphs.Number(0.25))))]);
        var result = ThreeWayMergeEngine.Merge(baseGraph, ours, theirs);
        var conflict = Assert.Single(result.Conflicts);
        Assert.Equal(MergeStateStatus.Conflicted, result.Status);

        foreach (var (optionId, expected) in new[] { ("theirs", 0.25), ("base", 0.5), ("ours", 0.75) })
        {
            var decided = DecisionApplier.Apply(result, [Decision(conflict.Id, optionId)]);
            var mergedConflict = Assert.Single(decided.Conflicts);
            Assert.True(mergedConflict.IsResolved);
            Assert.Equal(optionId, mergedConflict.Resolution!.OptionId);
            Assert.Equal(MergeStateStatus.AutoResolved, decided.Status);
            var track = decided.Merged.Entity(new EntityId(EntityKind.Track, "track:1"));
            Assert.Equal(expected, Assert.IsType<NumberFieldValue>(track.Fields["volume"]).Value);
        }
    }

    [Fact]
    public void Apply_KeepBoth_KeepsBothAddedEntities()
    {
        var empty = MergeTestGraphs.Build([]);
        var ours = MergeTestGraphs.Build([MergeTestGraphs.Track("track:X", MergeTestGraphs.Fields(("volume", MergeTestGraphs.Number(1))))]);
        var theirs = MergeTestGraphs.Build([MergeTestGraphs.Track("track:X", MergeTestGraphs.Fields(("volume", MergeTestGraphs.Number(2))))]);
        var result = ThreeWayMergeEngine.Merge(empty, ours, theirs);
        var conflict = Assert.Single(result.Conflicts);
        Assert.Equal("both", conflict.Options[2].Id);

        var decided = DecisionApplier.Apply(result, [Decision(conflict.Id, "both")]);

        Assert.Equal(MergeStateStatus.AutoResolved, decided.Status);
        var addedTracks = decided.Merged.Entities.Values.Where(entity => entity.Kind == EntityKind.Track).ToArray();
        Assert.Equal(2, addedTracks.Length);
        Assert.Contains(addedTracks, entity => Assert.IsType<NumberFieldValue>(entity.Fields["volume"]).Value == 1);
        Assert.Contains(addedTracks, entity => Assert.IsType<NumberFieldValue>(entity.Fields["volume"]).Value == 2);
    }

    [Fact]
    public void Apply_WithoutDecision_LeavesUnresolvedConflictConflicted()
    {
        var baseGraph = MergeTestGraphs.Build([MergeTestGraphs.Track("track:1", MergeTestGraphs.Fields(("volume", MergeTestGraphs.Number(0.5))))]);
        var ours = MergeTestGraphs.Build([MergeTestGraphs.Track("track:1", MergeTestGraphs.Fields(("volume", MergeTestGraphs.Number(0.75))))]);
        var theirs = MergeTestGraphs.Build([MergeTestGraphs.Track("track:1", MergeTestGraphs.Fields(("volume", MergeTestGraphs.Number(0.25))))]);
        var result = ThreeWayMergeEngine.Merge(baseGraph, ours, theirs);

        var reapplied = DecisionApplier.Apply(result, []);

        Assert.Equal(MergeStateStatus.Conflicted, reapplied.Status);
        Assert.False(Assert.Single(reapplied.Conflicts).IsResolved);
    }

    private static DecisionRecord Decision(string conflictId, string optionId)
    {
        return new DecisionRecord(conflictId, optionId, "tester", When);
    }
}
