using ConflictResolutionEngine.Core.State;
using ConflictResolutionEngine.Engine;
using ConflictResolutionEngine.Tests.Core;

namespace ConflictResolutionEngine.Tests.Merge;

/// <summary>Determinism guarantees for every adapter: repeated runs produce identical bytes.</summary>
public abstract class MergeDeterminismTests
{
    protected abstract IMergeFixture CreateFixture();

    [Fact]
    public void SameInputs_ProduceByteIdenticalOutputAndConflictIds()
    {
        var fixture = CreateFixture();
        var ours = fixture.EditTrackVolume(fixture.Base, fixture.TrackA, 0.2);
        var theirs = fixture.EditTrackVolume(fixture.Base, fixture.TrackA, 0.3);

        var first = MergeHarness.Run(fixture, fixture.Base, ours, theirs);
        var second = MergeHarness.Run(fixture, fixture.Base, ours, theirs);

        Assert.Equal(MergeExitKind.Conflicted, first.ExitKind);
        Assert.Equal(second.ExitKind, first.ExitKind);
        Assert.Equal(first.MergedBytes, second.MergedBytes);
        Assert.Equal(
            first.Result!.Conflicts.Select(static conflict => conflict.Id),
            second.Result!.Conflicts.Select(static conflict => conflict.Id));
        Assert.True(first.SelfCheckPassed);
    }

    [Fact]
    public void EveryOptionChoice_IsSelfCheckCleanAndByteIdenticalAcrossRuns()
    {
        var fixture = CreateFixture();
        var ours = fixture.EditTrackVolume(fixture.Base, fixture.TrackA, 0.2);
        var theirs = fixture.EditTrackVolume(fixture.Base, fixture.TrackA, 0.3);
        var conflicted = MergeHarness.Run(fixture, fixture.Base, ours, theirs);
        var conflict = MergeHarness.SingleConflict(conflicted);
        var options = conflict.Options.Select(static option => option.Id).ToList();
        Assert.Contains("ours", options);
        Assert.Contains("theirs", options);

        foreach (var option in options)
        {
            var decision = MergeHarness.Decide(conflict, option);
            var first = MergeHarness.Run(fixture, fixture.Base, ours, theirs, [decision]);
            var second = MergeHarness.Run(fixture, fixture.Base, ours, theirs, [decision]);

            Assert.True(first.IsClean, $"option {option}: {first.ErrorMessage}");
            Assert.True(first.SelfCheckPassed, $"option {option}: self-check failed");
            Assert.Equal(first.MergedBytes, second.MergedBytes);
        }
    }

    [Fact]
    public void WithState_PersistsStateAndMatchesStatelessMergedBytes()
    {
        var fixture = CreateFixture();
        var ours = fixture.EditTrackVolume(fixture.Base, fixture.TrackA, 0.2);
        var theirs = fixture.EditTrackName(fixture.Base, fixture.TrackA, "Drums Theirs");
        using var directory = new TestDirectory();

        var stateless = MergeHarness.Run(fixture, fixture.Base, ours, theirs);
        var first = MergeHarness.Run(fixture, fixture.Base, ours, theirs, stateDirectory: directory.Root);
        var second = MergeHarness.Run(fixture, fixture.Base, ours, theirs, stateDirectory: directory.Root);

        Assert.True(first.IsClean, first.ErrorMessage);
        Assert.Equal(stateless.MergedBytes, first.MergedBytes);
        Assert.Equal(first.MergedBytes, second.MergedBytes);
        Assert.NotNull(first.State);
        Assert.Equal(first.State!.Id, second.State!.Id);
        Assert.Equal(MergeStateStatus.Clean, first.State.Status);
        Assert.NotEmpty(Directory.GetFiles(directory.Root, "*", SearchOption.AllDirectories));
    }
}

/// <summary>ALS determinism.</summary>
public sealed class AlsMergeDeterminismTests : MergeDeterminismTests
{
    protected override IMergeFixture CreateFixture() => new AlsMergeFixture();
}

/// <summary>RPP determinism.</summary>
public sealed class RppMergeDeterminismTests : MergeDeterminismTests
{
    protected override IMergeFixture CreateFixture() => new RppMergeFixture();
}

/// <summary>DAWproject determinism.</summary>
public sealed class DawProjectMergeDeterminismTests : MergeDeterminismTests
{
    protected override IMergeFixture CreateFixture() => new DawProjectMergeFixture();
}