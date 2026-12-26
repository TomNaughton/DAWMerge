using ConflictResolutionEngine.Core.Abstractions;
using ConflictResolutionEngine.Core.Conflicts;
using ConflictResolutionEngine.Core.Model;
using ConflictResolutionEngine.Engine;
using Xunit;

namespace ConflictResolutionEngine.Tests.Merge;

/// <summary>
/// Cross-adapter merge scenarios: every scenario runs against ALS, RPP and DAWproject through the
/// real orchestrator (merge engine + patcher + self-check).
/// </summary>
public abstract class AllAdaptersMergeTests
{
    protected abstract IMergeFixture CreateFixture();

    private static void AssertClean(MergeRunResult result)
    {
        Assert.True(result.SelfCheckPassed, result.ErrorMessage ?? "self-check failed");
        Assert.Equal(MergeExitKind.Clean, result.ExitKind);
        Assert.NotNull(result.Result);
        Assert.False(result.Result!.HasUnresolvedConflicts);
        Assert.DoesNotContain(result.Warnings, static warning => warning.Contains("patch", StringComparison.OrdinalIgnoreCase));
    }

    private static EntityId? FindTrackByName(ProjectGraph graph, string name)
    {
        foreach (var entity in graph.Entities.Values)
        {
            if (entity.Kind == EntityKind.Track
                && entity.Fields.TryGetValue("name", out var value)
                && value is TextFieldValue text
                && string.Equals(text.Value, name, StringComparison.Ordinal))
            {
                return entity.Id;
            }
        }

        return null;
    }

    private static int FindNotePitch(ProjectGraph graph, IMergeFixture fixture, EntityId clipId, int pitch)
    {
        return MergeHarness.NoteIds(graph, clipId)
            .Count(noteId => Math.Abs(MergeHarness.NumberField(graph, noteId, fixture.NotePitchField) - pitch) < 1e-6);
    }

    private static List<EntityId> TrackChildren(ProjectGraph graph)
    {
        return graph.Entity(graph.RootId).Children
            .Where(childId => graph.TryGetEntity(childId, out var entity) && entity?.Kind == EntityKind.Track)
            .ToList();
    }

    [Fact]
    public void DisjointFields_MergeCleanlyAndSelfCheckPasses()
    {
        var fixture = CreateFixture();
        var ours = fixture.EditTrackName(fixture.Base, fixture.TrackA, "Drums Ours");
        var theirs = fixture.EditTrackVolume(fixture.Base, fixture.TrackB, 0.9);

        var result = MergeHarness.Run(fixture, ours, theirs);

        AssertClean(result);
        var merged = fixture.Lift(result.MergedBytes);
        Assert.Equal("Drums Ours", MergeHarness.TextField(merged, fixture.TrackA, "name"));
        Assert.Equal(0.9, MergeHarness.NumberField(merged, fixture.TrackB, fixture.VolumeField), 6);
    }

    [Fact]
    public void IdenticalChange_FastPathReturnsOursVerbatim()
    {
        var fixture = CreateFixture();
        var same = fixture.EditTrackName(fixture.Base, fixture.TrackA, "Same Name");

        var result = MergeHarness.Run(fixture, same, same);

        Assert.Equal(MergeExitKind.Clean, result.ExitKind);
        Assert.Equal(same, result.MergedBytes);
        Assert.Null(result.Result);
        Assert.True(result.SelfCheckPassed);
    }

    [Fact]
    public void OneSidedChange_FastPathReturnsUntouchedSide()
    {
        var fixture = CreateFixture();
        var theirs = fixture.EditTrackName(fixture.Base, fixture.TrackA, "Their Name");

        var result = MergeHarness.Run(fixture, fixture.Base, theirs);

        Assert.Equal(MergeExitKind.Clean, result.ExitKind);
        Assert.Equal(theirs, result.MergedBytes);
        Assert.Null(result.Result);
    }

    [Fact]
    public void SameFieldConflict_UnresolvedAndEveryOptionResolvesCleanly()
    {
        var fixture = CreateFixture();
        var baseVolume = MergeHarness.NumberField(fixture.Lift(fixture.Base), fixture.TrackA, fixture.VolumeField);
        var ours = fixture.EditTrackVolume(fixture.Base, fixture.TrackA, 0.2);
        var theirs = fixture.EditTrackVolume(fixture.Base, fixture.TrackA, 0.3);

        var conflicted = MergeHarness.Run(fixture, ours, theirs);
        Assert.Equal(MergeExitKind.Conflicted, conflicted.ExitKind);
        Assert.True(conflicted.SelfCheckPassed);
        var conflict = MergeHarness.SingleConflict(conflicted, ConflictKind.FieldValue);
        Assert.Equal(fixture.TrackA, conflict.Entity);
        Assert.Equal(fixture.VolumeField, conflict.Field);

        foreach (var (optionId, expected) in new (string, double)[]
        {
            ("ours", 0.2),
            ("theirs", 0.3),
            ("base", baseVolume),
        })
        {
            var resolved = MergeHarness.Run(fixture, ours, theirs, [MergeHarness.Decide(conflict, optionId)]);
            AssertClean(resolved);
            var merged = fixture.Lift(resolved.MergedBytes);
            Assert.Equal(expected, MergeHarness.NumberField(merged, fixture.TrackA, fixture.VolumeField), 6);
        }
    }

    [Fact]
    public void AddTrackOnOneSide_ImportsDonorSubtree()
    {
        var fixture = CreateFixture();
        var ours = fixture.EditTrackName(fixture.Base, fixture.TrackC, "Keys Ours");
        var theirs = fixture.AddTrack(fixture.Base, fixture.AddedTrackToken, "Synth");

        var result = MergeHarness.Run(fixture, ours, theirs);

        AssertClean(result);
        var merged = fixture.Lift(result.MergedBytes);
        var addedId = FindTrackByName(merged, "Synth");
        Assert.NotNull(addedId);
        Assert.DoesNotContain(addedId!.Value, new[] { fixture.TrackA, fixture.TrackB, fixture.TrackC });
        Assert.Equal(4, TrackChildren(merged).Count);
        Assert.NotNull(FindTrackByName(merged, "Keys Ours"));
    }

    [Fact]
    public void AddTrackOnBothSides_IdCollisionResolvedWithBoth()
    {
        var fixture = CreateFixture();
        var ours = fixture.AddTrack(fixture.Base, fixture.AddedTrackToken, "Synth Ours");
        var theirs = fixture.AddTrack(fixture.Base, fixture.AddedTrackToken, "Synth Theirs");

        var conflicted = MergeHarness.Run(fixture, ours, theirs);
        Assert.Equal(MergeExitKind.Conflicted, conflicted.ExitKind);
        var conflict = MergeHarness.SingleConflict(conflicted, ConflictKind.AddAdd);
        Assert.Contains(conflict.Options, option => option.Id == "both");

        var resolved = MergeHarness.Run(fixture, ours, theirs, [MergeHarness.Decide(conflict, "both")]);
        AssertClean(resolved);
        var merged = fixture.Lift(resolved.MergedBytes);
        var oursId = FindTrackByName(merged, "Synth Ours");
        var theirsId = FindTrackByName(merged, "Synth Theirs");
        Assert.NotNull(oursId);
        Assert.NotNull(theirsId);
        Assert.NotEqual(oursId!.Value, theirsId!.Value);
        Assert.Equal(5, TrackChildren(merged).Count);
    }

    [Fact]
    public void AddAndModify_MergeCleanly()
    {
        var fixture = CreateFixture();
        var ours = fixture.EditTrackName(fixture.Base, fixture.TrackA, "Drums Ours");
        var theirs = fixture.AddTrack(fixture.Base, fixture.AddedTrackToken, "Synth");

        var result = MergeHarness.Run(fixture, ours, theirs);

        AssertClean(result);
        var merged = fixture.Lift(result.MergedBytes);
        Assert.Equal("Drums Ours", MergeHarness.TextField(merged, fixture.TrackA, "name"));
        Assert.NotNull(FindTrackByName(merged, "Synth"));
    }

    [Fact]
    public void DeleteUntouchedTrack_RemovesCleanly()
    {
        var fixture = CreateFixture();
        var ours = fixture.EditTrackName(fixture.Base, fixture.TrackC, "Keys Ours");
        var theirs = fixture.RemoveTrack(fixture.Base, fixture.TrackB);

        var result = MergeHarness.Run(fixture, ours, theirs);

        AssertClean(result);
        var merged = fixture.Lift(result.MergedBytes);
        Assert.False(merged.Entities.ContainsKey(fixture.TrackB));
        Assert.True(merged.Entities.ContainsKey(fixture.TrackA));
        Assert.Equal("Keys Ours", MergeHarness.TextField(merged, fixture.TrackC, "name"));
    }

    [Fact]
    public void DeleteModifiedTrack_ResolvesEveryOption()
    {
        var fixture = CreateFixture();
        var ours = fixture.EditTrackName(fixture.Base, fixture.TrackB, "Bass Modified");
        var theirs = fixture.RemoveTrack(fixture.Base, fixture.TrackB);

        var conflicted = MergeHarness.Run(fixture, ours, theirs);
        Assert.Equal(MergeExitKind.Conflicted, conflicted.ExitKind);
        var conflict = MergeHarness.SingleConflict(conflicted, ConflictKind.DeleteModify);

        var oursResolved = MergeHarness.Run(fixture, ours, theirs, [MergeHarness.Decide(conflict, "ours")]);
        AssertClean(oursResolved);
        var oursMerged = fixture.Lift(oursResolved.MergedBytes);
        Assert.Equal("Bass Modified", MergeHarness.TextField(oursMerged, fixture.TrackB, "name"));

        var theirsResolved = MergeHarness.Run(fixture, ours, theirs, [MergeHarness.Decide(conflict, "theirs")]);
        AssertClean(theirsResolved);
        var theirsMerged = fixture.Lift(theirsResolved.MergedBytes);
        Assert.False(theirsMerged.Entities.ContainsKey(fixture.TrackB));

        var baseResolved = MergeHarness.Run(fixture, ours, theirs, [MergeHarness.Decide(conflict, "base")]);
        AssertClean(baseResolved);
        var baseMerged = fixture.Lift(baseResolved.MergedBytes);
        Assert.Equal("Bass", MergeHarness.TextField(baseMerged, fixture.TrackB, "name"));
    }

    [Fact]
    public void ReorderTracks_OneSide_MergesOrder()
    {
        var fixture = CreateFixture();
        var ours = fixture.EditTrackName(fixture.Base, fixture.TrackC, "Keys Ours");
        var theirs = fixture.ReorderTracks(fixture.Base, fixture.TrackC, fixture.TrackA, fixture.TrackB);

        var result = MergeHarness.Run(fixture, ours, theirs);

        AssertClean(result);
        var merged = fixture.Lift(result.MergedBytes);
        Assert.Equal(
            [fixture.TrackC, fixture.TrackA, fixture.TrackB],
            TrackChildren(merged).ToArray());
        Assert.Equal("Keys Ours", MergeHarness.TextField(merged, fixture.TrackC, "name"));
    }

    [Fact]
    public void ReorderTracks_BothSides_ResolveEveryOption()
    {
        var fixture = CreateFixture();
        var ours = fixture.ReorderTracks(fixture.Base, fixture.TrackA, fixture.TrackC, fixture.TrackB);
        var theirs = fixture.ReorderTracks(fixture.Base, fixture.TrackB, fixture.TrackA, fixture.TrackC);

        var conflicted = MergeHarness.Run(fixture, ours, theirs);
        Assert.Equal(MergeExitKind.Conflicted, conflicted.ExitKind);
        var conflict = MergeHarness.SingleConflict(conflicted, ConflictKind.Reorder);

        var expected = new Dictionary<string, EntityId[]>
        {
            ["ours"] = [fixture.TrackA, fixture.TrackC, fixture.TrackB],
            ["theirs"] = [fixture.TrackB, fixture.TrackA, fixture.TrackC],
            ["base"] = [fixture.TrackA, fixture.TrackB, fixture.TrackC],
        };
        foreach (var pair in expected)
        {
            var resolved = MergeHarness.Run(fixture, ours, theirs, [MergeHarness.Decide(conflict, pair.Key)]);
            AssertClean(resolved);
            var merged = fixture.Lift(resolved.MergedBytes);
            Assert.Equal(pair.Value, TrackChildren(merged).ToArray());
        }
    }

    [Fact]
    public void NoteAdd_MergesCleanly()
    {
        var fixture = CreateFixture();
        var baseGraph = fixture.Lift(fixture.Base);
        var baseCount = MergeHarness.NoteIds(baseGraph, fixture.ClipA).Count;
        var theirs = fixture.AddTrailingNote(fixture.Base);
        var ours = fixture.EditTrackName(fixture.Base, fixture.TrackC, "Keys Ours");

        var result = MergeHarness.Run(fixture, ours, theirs);

        AssertClean(result);
        var merged = fixture.Lift(result.MergedBytes);
        Assert.Equal(baseCount + 1, MergeHarness.NoteIds(merged, fixture.ClipA).Count);
        Assert.Equal(1, FindNotePitch(merged, fixture, fixture.ClipA, fixture.AddedNotePitch));
    }

    [Fact]
    public void NoteVelocityChange_MergesCleanly()
    {
        var fixture = CreateFixture();
        var theirs = fixture.ChangeNoteVelocity(fixture.Base, fixture.NoteA1);
        var ours = fixture.EditTrackName(fixture.Base, fixture.TrackC, "Keys Ours");

        var result = MergeHarness.Run(fixture, ours, theirs);

        AssertClean(result);
        var merged = fixture.Lift(result.MergedBytes);
        var noteIds = MergeHarness.NoteIds(merged, fixture.ClipA);
        Assert.Contains(noteIds, noteId =>
            Math.Abs(MergeHarness.NumberField(merged, noteId, fixture.NoteVelocityField) - fixture.ChangedNoteVelocity) < 1e-6);
    }

    [Fact]
    public void NoteRemove_MergesCleanly()
    {
        var fixture = CreateFixture();
        var baseGraph = fixture.Lift(fixture.Base);
        var baseCount = MergeHarness.NoteIds(baseGraph, fixture.ClipA).Count;
        var theirs = fixture.RemoveNote(fixture.Base, fixture.NoteA1);
        var ours = fixture.EditTrackName(fixture.Base, fixture.TrackC, "Keys Ours");

        var result = MergeHarness.Run(fixture, ours, theirs);

        AssertClean(result);
        var merged = fixture.Lift(result.MergedBytes);
        Assert.Equal(baseCount - 1, MergeHarness.NoteIds(merged, fixture.ClipA).Count);
        Assert.Equal(0, FindNotePitch(merged, fixture, fixture.ClipA, 60));
    }

    [Fact]
    public void NotePitchMove_MergesCleanly()
    {
        var fixture = CreateFixture();
        var theirs = fixture.ChangeNotePitch(fixture.Base, fixture.NoteA1);
        var ours = fixture.EditTrackName(fixture.Base, fixture.TrackC, "Keys Ours");

        var result = MergeHarness.Run(fixture, ours, theirs);

        AssertClean(result);
        var merged = fixture.Lift(result.MergedBytes);
        Assert.Equal(1, FindNotePitch(merged, fixture, fixture.ClipA, fixture.MovedPitch));
        Assert.Equal(0, FindNotePitch(merged, fixture, fixture.ClipA, 60));
    }

    [Fact]
    public void PluginStateOneSided_ChangesBlobCleanly()
    {
        var fixture = CreateFixture();
        var newState = new byte[] { 0x11, 0x22, 0x33, 0x44, 0x55, 0x66 };
        var theirs = fixture.ChangePluginState(fixture.Base, fixture.PluginDevice, newState);
        var ours = fixture.EditTrackName(fixture.Base, fixture.TrackC, "Keys Ours");

        var result = MergeHarness.Run(fixture, ours, theirs);

        AssertClean(result);
        var merged = fixture.Lift(result.MergedBytes);
        Assert.Equal(ContentHash.Of(newState), MergeHarness.BlobField(merged, fixture.PluginDevice, "plugin.state").Hash);
    }

    [Fact]
    public void PluginStateTwoSided_WithMergingHook_MergesCleanly()
    {
        var fixture = CreateFixture();
        var oursState = new byte[] { 0x01, 0x02, 0x03, 0x04 };
        var theirsState = new byte[] { 0x05, 0x06, 0x07, 0x08 };
        var mergedState = new byte[] { 0x09, 0x0A, 0x0B, 0x0C, 0x0D };
        var ours = fixture.ChangePluginState(fixture.Base, fixture.PluginDevice, oursState);
        var theirs = fixture.ChangePluginState(fixture.Base, fixture.PluginDevice, theirsState);
        var hook = new FakePluginStateHook(PluginStateMergeOutcome.MergedByChunks, mergedState);

        var result = MergeHarness.Run(fixture, fixture.Base, ours, theirs, pluginHook: hook);

        AssertClean(result);
        var merged = fixture.Lift(result.MergedBytes);
        Assert.Equal(ContentHash.Of(mergedState), MergeHarness.BlobField(merged, fixture.PluginDevice, "plugin.state").Hash);
    }

    [Fact]
    public void PluginStateTwoSided_WithoutHook_ConflictsAndKeepsOurs()
    {
        var fixture = CreateFixture();
        var oursState = new byte[] { 0x01, 0x02, 0x03, 0x04 };
        var theirsState = new byte[] { 0x05, 0x06, 0x07, 0x08 };
        var ours = fixture.ChangePluginState(fixture.Base, fixture.PluginDevice, oursState);
        var theirs = fixture.ChangePluginState(fixture.Base, fixture.PluginDevice, theirsState);

        var result = MergeHarness.Run(fixture, fixture.Base, ours, theirs);

        Assert.Equal(MergeExitKind.Conflicted, result.ExitKind);
        Assert.True(result.SelfCheckPassed);
        var conflict = MergeHarness.SingleConflict(result);
        Assert.Equal(ConflictKind.PluginOpaqueState, conflict.Kind);
        var merged = fixture.Lift(result.MergedBytes);
        Assert.Equal(ContentHash.Of(oursState), MergeHarness.BlobField(merged, fixture.PluginDevice, "plugin.state").Hash);
    }

    [Fact]
    public void PluginStateTwoSided_WithHookConflict_ConflictsAndKeepsOurs()
    {
        var fixture = CreateFixture();
        var oursState = new byte[] { 0x01, 0x02, 0x03, 0x04 };
        var theirsState = new byte[] { 0x05, 0x06, 0x07, 0x08 };
        var ours = fixture.ChangePluginState(fixture.Base, fixture.PluginDevice, oursState);
        var theirs = fixture.ChangePluginState(fixture.Base, fixture.PluginDevice, theirsState);
        var hook = new FakePluginStateHook(PluginStateMergeOutcome.Conflict);

        var result = MergeHarness.Run(fixture, fixture.Base, ours, theirs, pluginHook: hook);

        Assert.Equal(MergeExitKind.Conflicted, result.ExitKind);
        Assert.True(result.SelfCheckPassed);
        Assert.Equal(ConflictKind.PluginOpaqueState, MergeHarness.SingleConflict(result).Kind);
    }

    [Fact]
    public void OpaqueOneSided_ReplacedWholesaleAndKeepsDigest()
    {
        var fixture = CreateFixture();
        var theirs = fixture.ChangeOpaque(fixture.Base, fixture.TrackA, 1);
        var ours = fixture.EditTrackName(fixture.Base, fixture.TrackC, "Keys Ours");

        var result = MergeHarness.Run(fixture, ours, theirs);

        AssertClean(result);
        var merged = fixture.Lift(result.MergedBytes);
        var theirsGraph = fixture.Lift(theirs);
        Assert.Equal(theirsGraph.Entity(fixture.TrackA).NativeDigest, merged.Entity(fixture.TrackA).NativeDigest);
    }

    [Fact]
    public void OpaqueBothSides_ConflictsAndResolvesWithTheirs()
    {
        var fixture = CreateFixture();
        var ours = fixture.ChangeOpaque(fixture.Base, fixture.TrackA, 1);
        var theirs = fixture.ChangeOpaque(fixture.Base, fixture.TrackA, 2);

        var conflicted = MergeHarness.Run(fixture, fixture.Base, ours, theirs);
        Assert.Equal(MergeExitKind.Conflicted, conflicted.ExitKind);
        Assert.True(conflicted.SelfCheckPassed);
        var conflict = MergeHarness.SingleConflict(conflicted, ConflictKind.OpaqueChange);
        var oursGraph = fixture.Lift(ours);
        var theirsGraph = fixture.Lift(theirs);
        Assert.Equal(oursGraph.Entity(fixture.TrackA).NativeDigest, fixture.Lift(conflicted.MergedBytes).Entity(fixture.TrackA).NativeDigest);

        var resolved = MergeHarness.Run(fixture, fixture.Base, ours, theirs, [MergeHarness.Decide(conflict, "theirs")]);
        AssertClean(resolved);
        Assert.Equal(
            theirsGraph.Entity(fixture.TrackA).NativeDigest,
            fixture.Lift(resolved.MergedBytes).Entity(fixture.TrackA).NativeDigest);
    }
}

/// <summary>ALS scenarios.</summary>
public sealed class AlsAllAdaptersMergeTests : AllAdaptersMergeTests
{
    protected override IMergeFixture CreateFixture() => new AlsMergeFixture();
}

/// <summary>RPP scenarios.</summary>
public sealed class RppAllAdaptersMergeTests : AllAdaptersMergeTests
{
    protected override IMergeFixture CreateFixture() => new RppMergeFixture();
}

/// <summary>DAWproject scenarios.</summary>
public sealed class DawProjectAllAdaptersMergeTests : AllAdaptersMergeTests
{
    protected override IMergeFixture CreateFixture() => new DawProjectMergeFixture();
}