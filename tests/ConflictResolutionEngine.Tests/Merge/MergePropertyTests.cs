using ConflictResolutionEngine.Core.Model;

namespace ConflictResolutionEngine.Tests.Merge;

/// <summary>
/// Seeded property tests: for random disjoint field edits on both sides the merge stays clean,
/// self-check passes and the lifted result reflects every applied edit.
/// </summary>
public sealed class MergePropertyTests
{
    private sealed record EditSpec(string Label, Func<byte[], byte[]> Apply, Action<ProjectGraph> Verify);

    [Fact]
    public void RandomDisjointFieldEdits_AlwaysMergeCleanAndReflectEveryEdit()
    {
        var fixture = new AlsMergeFixture();
        var pool = BuildPool(fixture);
        var baseGraph = fixture.Lift(fixture.Base);

        for (var seed = 0; seed < 12; seed++)
        {
            var random = new Random(seed);
            var shuffled = pool.OrderBy(_ => random.Next()).ToList();
            var split = random.Next(1, pool.Count);
            var oursEdits = shuffled.Take(split).ToList();
            var theirsEdits = shuffled.Skip(split).ToList();
            var ours = ApplyAll(fixture.Base, oursEdits);
            var theirs = ApplyAll(fixture.Base, theirsEdits);

            var result = MergeHarness.Run(fixture, fixture.Base, ours, theirs);

            Assert.True(result.IsClean, $"seed {seed}: {result.ErrorMessage}");
            Assert.True(result.SelfCheckPassed, $"seed {seed}: self-check failed");
            var merged = fixture.Lift(result.MergedBytes);
            Assert.All(baseGraph.Entities.Keys, id => Assert.True(merged.Entities.ContainsKey(id), $"base entity {id} lost"));
            Assert.Equal(baseGraph.Entities.Count, merged.Entities.Count);
            foreach (var edit in oursEdits.Concat(theirsEdits))
            {
                edit.Verify(merged);
            }

            var repeated = MergeHarness.Run(fixture, fixture.Base, ours, theirs);
            Assert.Equal(result.MergedBytes, repeated.MergedBytes);
        }
    }

    [Fact]
    public void RandomDisjointFieldEdits_WithOnlyOneSideEdited_ShortCircuitToThatSide()
    {
        var fixture = new AlsMergeFixture();
        var pool = BuildPool(fixture);
        var random = new Random(42);
        var theirsEdits = pool.OrderBy(_ => random.Next()).Take(5).ToList();
        var theirs = ApplyAll(fixture.Base, theirsEdits);

        var result = MergeHarness.Run(fixture, fixture.Base, fixture.Base, theirs);

        Assert.True(result.IsClean, result.ErrorMessage);
        Assert.Equal(theirs, result.MergedBytes);
        Assert.Null(result.Result);
    }

    private static byte[] ApplyAll(byte[] start, IEnumerable<EditSpec> edits)
    {
        var bytes = start;
        foreach (var edit in edits)
        {
            bytes = edit.Apply(bytes);
        }

        return bytes;
    }

    private static List<EditSpec> BuildPool(AlsMergeFixture fixture)
    {
        return
        [
            new EditSpec(
                "name A",
                bytes => fixture.EditTrackName(bytes, fixture.TrackA, "Drums Property"),
                graph => Assert.Equal("Drums Property", MergeHarness.TextField(graph, fixture.TrackA, "name"))),
            new EditSpec(
                "name B",
                bytes => fixture.EditTrackName(bytes, fixture.TrackB, "Bass Property"),
                graph => Assert.Equal("Bass Property", MergeHarness.TextField(graph, fixture.TrackB, "name"))),
            new EditSpec(
                "name C",
                bytes => fixture.EditTrackName(bytes, fixture.TrackC, "Keys Property"),
                graph => Assert.Equal("Keys Property", MergeHarness.TextField(graph, fixture.TrackC, "name"))),
            new EditSpec(
                "volume A",
                bytes => fixture.EditTrackVolume(bytes, fixture.TrackA, 0.25),
                graph => Assert.Equal(0.25, MergeHarness.NumberField(graph, fixture.TrackA, fixture.VolumeField), 9)),
            new EditSpec(
                "volume B",
                bytes => fixture.EditTrackVolume(bytes, fixture.TrackB, 0.35),
                graph => Assert.Equal(0.35, MergeHarness.NumberField(graph, fixture.TrackB, fixture.VolumeField), 9)),
            new EditSpec(
                "volume C",
                bytes => fixture.EditTrackVolume(bytes, fixture.TrackC, 0.45),
                graph => Assert.Equal(0.45, MergeHarness.NumberField(graph, fixture.TrackC, fixture.VolumeField), 9)),
            new EditSpec(
                "pan A",
                bytes => fixture.EditTrackPan(bytes, fixture.TrackA, -0.25),
                graph => Assert.Equal(-0.25, MergeHarness.NumberField(graph, fixture.TrackA, fixture.PanField), 9)),
            new EditSpec(
                "pan B",
                bytes => fixture.EditTrackPan(bytes, fixture.TrackB, 0.15),
                graph => Assert.Equal(0.15, MergeHarness.NumberField(graph, fixture.TrackB, fixture.PanField), 9)),
            new EditSpec(
                "pan C",
                bytes => fixture.EditTrackPan(bytes, fixture.TrackC, -0.35),
                graph => Assert.Equal(-0.35, MergeHarness.NumberField(graph, fixture.TrackC, fixture.PanField), 9)),
            new EditSpec(
                "note velocity",
                bytes => fixture.ChangeNoteVelocity(bytes, fixture.NoteA1),
                graph =>
                {
                    var notes = MergeHarness.NoteIds(graph, fixture.ClipA);
                    Assert.Contains(notes, id => MergeHarness.NumberField(graph, id, fixture.NoteVelocityField) == fixture.ChangedNoteVelocity);
                }),
        ];
    }
}