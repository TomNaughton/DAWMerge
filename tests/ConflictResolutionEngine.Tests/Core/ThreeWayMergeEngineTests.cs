using ConflictResolutionEngine.Core.Abstractions;
using ConflictResolutionEngine.Core.Conflicts;
using ConflictResolutionEngine.Core.Merge;
using ConflictResolutionEngine.Core.Model;
using ConflictResolutionEngine.Core.State;

namespace ConflictResolutionEngine.Tests.Core;

public sealed class ThreeWayMergeEngineTests
{
    private static readonly EntityId TrackId = new(EntityKind.Track, "track:1");

    [Fact]
    public void DisjointFieldEdits_MergeCleanly()
    {
        var baseGraph = MergeTestGraphs.Build([Track(volume: 0.5, pan: 0.0)]);
        var ours = MergeTestGraphs.Build([Track(volume: 0.75, pan: 0.0)]);
        var theirs = MergeTestGraphs.Build([Track(volume: 0.5, pan: 0.5)]);

        var result = ThreeWayMergeEngine.Merge(baseGraph, ours, theirs);

        Assert.Equal(MergeStateStatus.Clean, result.Status);
        Assert.Empty(result.Conflicts);
        var mergedTrack = result.Merged.Entity(TrackId);
        Assert.Equal(0.75, Assert.IsType<NumberFieldValue>(mergedTrack.Fields["volume"]).Value);
        Assert.Equal(0.5, Assert.IsType<NumberFieldValue>(mergedTrack.Fields["pan"]).Value);
        Assert.Equal(2, result.Operations.OfType<SetFieldOperation>().Count());
        Assert.Equal(1, result.Stats.ModifiedEntities);
        Assert.Equal(2, result.Stats.FieldsMerged);
    }

    [Fact]
    public void SameFieldConflict_UnresolvedDefaultsOurs_AndIdIsStable()
    {
        var baseGraph = MergeTestGraphs.Build([Track(volume: 0.5)]);
        var ours = MergeTestGraphs.Build([Track(volume: 0.75)]);
        var theirs = MergeTestGraphs.Build([Track(volume: 0.25)]);

        var first = ThreeWayMergeEngine.Merge(baseGraph, ours, theirs);
        var second = ThreeWayMergeEngine.Merge(baseGraph, ours, theirs);

        var conflict = Assert.Single(first.Conflicts);
        Assert.Equal(conflict.Id, Assert.Single(second.Conflicts).Id);
        Assert.Equal(ConflictKind.FieldValue, conflict.Kind);
        Assert.Equal(TrackId, conflict.Entity);
        Assert.Equal("volume", conflict.Field);
        Assert.Equal(MergeStateStatus.Conflicted, first.Status);
        Assert.Equal(0.75, Assert.IsType<NumberFieldValue>(first.Merged.Entity(TrackId).Fields["volume"]).Value);
        Assert.Equal(["ours", "theirs", "base"], conflict.Options.Select(option => option.Id).ToArray());
    }

    [Fact]
    public void DeleteUntouchedEntity_RemovesCleanly()
    {
        var baseGraph = MergeTestGraphs.Build([Track("track:1"), Track("track:2")]);
        var ours = MergeTestGraphs.Build([Track("track:1"), Track("track:2")]);
        var theirs = MergeTestGraphs.Build([Track("track:1")]);

        var result = ThreeWayMergeEngine.Merge(baseGraph, ours, theirs);

        Assert.Equal(MergeStateStatus.Clean, result.Status);
        Assert.False(result.Merged.TryGetEntity(new EntityId(EntityKind.Track, "track:2"), out _));
        Assert.Single(result.Operations.OfType<RemoveEntityOperation>());
        Assert.Equal(1, result.Stats.RemovedEntities);
    }

    [Fact]
    public void DeleteModifiedEntity_ReportsDeleteModifyConflict()
    {
        var baseGraph = MergeTestGraphs.Build([Track("track:1"), Track("track:2", volume: 0.5)]);
        var ours = MergeTestGraphs.Build([Track("track:1"), Track("track:2", volume: 0.75)]);
        var theirs = MergeTestGraphs.Build([Track("track:1")]);

        var result = ThreeWayMergeEngine.Merge(baseGraph, ours, theirs);

        var conflict = Assert.Single(result.Conflicts);
        Assert.Equal(ConflictKind.DeleteModify, conflict.Kind);
        Assert.Equal(MergeStateStatus.Conflicted, result.Status);
        Assert.True(result.Merged.TryGetEntity(new EntityId(EntityKind.Track, "track:2"), out _));
    }

    [Fact]
    public void AddOnOneSide_ImportsSnapshotWithAllocatedId()
    {
        var baseGraph = MergeTestGraphs.Build([]);
        var ours = MergeTestGraphs.Build([]);
        var theirs = MergeTestGraphs.Build([Track("track:C", volume: 0.8)]);

        var result = ThreeWayMergeEngine.Merge(baseGraph, ours, theirs);

        Assert.Equal(MergeStateStatus.Clean, result.Status);
        var added = Assert.Single(result.Operations.OfType<AddEntityOperation>());
        Assert.Equal(DonorSide.Theirs, added.Donor);
        Assert.StartsWith("~merge:", added.Entity.LocalId, StringComparison.Ordinal);
        var mergedTrack = result.Merged.Entity(added.Entity);
        Assert.Equal(0.8, Assert.IsType<NumberFieldValue>(mergedTrack.Fields["volume"]).Value);
        Assert.Equal(1, result.Stats.AddedEntities);
    }

    [Fact]
    public void AddAdd_ReportsConflictAndDefaultsToOurs()
    {
        var baseGraph = MergeTestGraphs.Build([]);
        var ours = MergeTestGraphs.Build([Track("track:X", volume: 1)]);
        var theirs = MergeTestGraphs.Build([Track("track:X", volume: 2)]);

        var result = ThreeWayMergeEngine.Merge(baseGraph, ours, theirs);

        var conflict = Assert.Single(result.Conflicts);
        Assert.Equal(ConflictKind.AddAdd, conflict.Kind);
        Assert.Equal(["ours", "theirs", "both"], conflict.Options.Select(option => option.Id).ToArray());
        Assert.Equal(MergeStateStatus.Conflicted, result.Status);
        var added = result.Operations.OfType<AddEntityOperation>().Single();
        var mergedTrack = result.Merged.Entity(added.Entity);
        Assert.Equal(1, Assert.IsType<NumberFieldValue>(mergedTrack.Fields["volume"]).Value);
    }

    [Fact]
    public void CoverageGapOnTheirs_ReplacesNativeSubtree()
    {
        var baseGraph = MergeTestGraphs.Build([MergeTestGraphs.Track("track:1", MergeTestGraphs.Fields(("volume", MergeTestGraphs.Number(0.5))), "base")]);
        var ours = MergeTestGraphs.Build([MergeTestGraphs.Track("track:1", MergeTestGraphs.Fields(("volume", MergeTestGraphs.Number(0.5))), "base")]);
        var theirs = MergeTestGraphs.Build([MergeTestGraphs.Track("track:1", MergeTestGraphs.Fields(("volume", MergeTestGraphs.Number(0.5))), "theirs")]);

        var result = ThreeWayMergeEngine.Merge(baseGraph, ours, theirs);

        Assert.Equal(MergeStateStatus.AutoResolved, result.Status);
        Assert.Empty(result.Conflicts);
        var replace = Assert.Single(result.Operations.OfType<ReplaceNativeSubtreeOperation>());
        Assert.Equal(DonorSide.Theirs, replace.Donor);
        Assert.Equal(ContentHash.OfString("theirs"), result.Merged.Entity(TrackId).NativeDigest);
        Assert.Contains(result.AutoResolutions, auto => auto.RuleId == "coverage.theirs");
    }

    [Fact]
    public void OpaqueEntityChangedOnBothSides_ReportsOpaqueChangeConflict()
    {
        var baseGraph = MergeTestGraphs.Build([MergeTestGraphs.Track("track:1", MergeTestGraphs.Fields(("volume", MergeTestGraphs.Number(0.5))), "base", opaque: true)]);
        var ours = MergeTestGraphs.Build([MergeTestGraphs.Track("track:1", MergeTestGraphs.Fields(("volume", MergeTestGraphs.Number(0.5))), "ours", opaque: true)]);
        var theirs = MergeTestGraphs.Build([MergeTestGraphs.Track("track:1", MergeTestGraphs.Fields(("volume", MergeTestGraphs.Number(0.5))), "theirs", opaque: true)]);

        var result = ThreeWayMergeEngine.Merge(baseGraph, ours, theirs);

        var conflict = Assert.Single(result.Conflicts);
        Assert.Equal(ConflictKind.OpaqueChange, conflict.Kind);
        Assert.Equal(MergeStateStatus.Conflicted, result.Status);
        Assert.Equal(ContentHash.OfString("ours"), result.Merged.Entity(TrackId).NativeDigest);
    }

    [Fact]
    public void ReorderConflict_WhenBothSidesReorderDifferently()
    {
        var baseGraph = MergeTestGraphs.Build([Track("track:A"), Track("track:B"), Track("track:C")]);
        var ours = MergeTestGraphs.Build([Track("track:B"), Track("track:A"), Track("track:C")]);
        var theirs = MergeTestGraphs.Build([Track("track:A"), Track("track:C"), Track("track:B")]);

        var result = ThreeWayMergeEngine.Merge(baseGraph, ours, theirs);

        var conflict = Assert.Single(result.Conflicts);
        Assert.Equal(ConflictKind.Reorder, conflict.Kind);
        Assert.Equal(MergeTestGraphs.SessionId, conflict.Entity);
        Assert.Equal(MergeStateStatus.Conflicted, result.Status);
        Assert.Equal(
            [new EntityId(EntityKind.Track, "track:B"), new EntityId(EntityKind.Track, "track:A"), new EntityId(EntityKind.Track, "track:C")],
            result.Merged.Entity(MergeTestGraphs.SessionId).Children);
    }

    [Fact]
    public void DanglingReference_ReportsReferenceIntegrityConflict()
    {
        var trackId = new EntityId(EntityKind.Track, "track:1");
        var baseGraph = MergeTestGraphs.Build([Track("track:1")]);
        var ours = MergeTestGraphs.Build(
            [Track("track:1")],
            [("selected", new ReferenceFieldValue(trackId))]);
        var theirs = MergeTestGraphs.Build([]);

        var result = ThreeWayMergeEngine.Merge(baseGraph, ours, theirs);

        Assert.Contains(result.Conflicts, conflict => conflict.Kind == ConflictKind.ReferenceIntegrity);
        Assert.Equal(MergeStateStatus.Conflicted, result.Status);
        Assert.False(result.Merged.TryGetEntity(trackId, out _));
    }

    [Fact]
    public void Merge_IsDeterministic_ForIdenticalInputs()
    {
        var baseGraph = MergeTestGraphs.Build([Track("track:1", volume: 0.5), Track("track:2")]);
        var ours = MergeTestGraphs.Build([Track("track:1", volume: 0.75), Track("track:2")]);
        var theirs = MergeTestGraphs.Build([Track("track:1", volume: 0.25), Track("track:3")]);

        var first = ThreeWayMergeEngine.Merge(baseGraph, ours, theirs);
        var second = ThreeWayMergeEngine.Merge(baseGraph, ours, theirs);

        Assert.Equal(first.Status, second.Status);
        Assert.Equal(first.Conflicts.Select(conflict => conflict.Id), second.Conflicts.Select(conflict => conflict.Id));
        Assert.Equal(first.Operations.Count, second.Operations.Count);
        Assert.Equal(first.Operations.Select(op => op.GetType().Name), second.Operations.Select(op => op.GetType().Name));
        Assert.Equal(first.Merged.Entities.Count, second.Merged.Entities.Count);
        Assert.Equal(first.AutoResolutions.Select(auto => auto.RuleId), second.AutoResolutions.Select(auto => auto.RuleId));
    }

    private static MergeTestGraphs.TrackSpec Track(string localId = "track:1", double? volume = null, double? pan = null, string digest = "base", bool opaque = false)
    {
        var fields = new Dictionary<string, FieldValue>(StringComparer.Ordinal);
        if (volume is { } volumeValue)
        {
            fields["volume"] = MergeTestGraphs.Number(volumeValue);
        }

        if (pan is { } panValue)
        {
            fields["pan"] = MergeTestGraphs.Number(panValue);
        }

        return MergeTestGraphs.Track(localId, fields, digest, opaque);
    }
}
