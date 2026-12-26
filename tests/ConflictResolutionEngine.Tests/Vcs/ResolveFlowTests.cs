using ConflictResolutionEngine.Core.Model;
using ConflictResolutionEngine.Core.State;
using ConflictResolutionEngine.Engine;
using ConflictResolutionEngine.Tests.Core;
using ConflictResolutionEngine.Tests.Fixtures;
using ConflictResolutionEngine.Tests.Merge;
using ConflictResolutionEngine.Vcs.Git;

namespace ConflictResolutionEngine.Tests.Vcs;

public sealed class ResolveFlowTests
{
    private const string AlsPath = "project.als";

    [Fact]
    public void Choose_ValidatesOptions_IsIdempotent_AndLatestDecisionWins()
    {
        var fixture = new AlsMergeFixture();
        using var repo = new TempGitRepo();
        var (stateId, conflictId) = CreateConflictState(repo, fixture);
        var service = new ResolverService(repo.Root, repo.StateDirectory);

        var initial = service.List(stateId);
        var conflict = Assert.Single(initial.Conflicts);
        Assert.Equal(conflictId, conflict.Id);
        Assert.False(conflict.IsResolved);
        Assert.Contains(conflict.Options, static option => option.Id == "theirs");
        Assert.Contains(conflictId, initial.UndecidedConflictIds);

        var first = service.Choose(stateId, conflictId, "theirs", "alice");
        Assert.Equal("theirs", Assert.Single(first.Conflicts).ResolvedOptionId);
        Assert.Empty(first.UndecidedConflictIds);
        var decision = Assert.Single(service.Store.Load(stateId).Decisions);
        Assert.Equal("alice", decision.Actor);
        Assert.Equal(DecisionSource.User, decision.Source);

        var second = service.Choose(stateId, conflictId, "theirs", "alice");
        Assert.Single(service.Store.Load(stateId).Decisions);
        Assert.Equal("theirs", Assert.Single(second.Conflicts).ResolvedOptionId);

        var third = service.Choose(stateId, conflictId, "ours", "bob");
        Assert.Equal(2, service.Store.Load(stateId).Decisions.Count);
        Assert.Equal("ours", Assert.Single(third.Conflicts).ResolvedOptionId);

        var error = Assert.Throws<InvalidOperationException>(
            () => service.Choose(stateId, conflictId, "both", "alice"));
        Assert.Contains("Options: ours, theirs, base", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ApplyWithoutDecisions_ReturnsUndecidedAndLeavesPartialFileUntouched()
    {
        var fixture = new AlsMergeFixture();
        using var repo = new TempGitRepo();
        var (stateId, conflictId) = CreateConflictState(repo, fixture);
        var service = new ResolverService(repo.Root, repo.StateDirectory);
        var before = File.ReadAllBytes(repo.PathOf(AlsPath));

        var apply = service.Apply(stateId, "tester");

        Assert.False(apply.Applied);
        Assert.Equal([conflictId], apply.UndecidedConflictIds);
        Assert.Equal(before, File.ReadAllBytes(repo.PathOf(AlsPath)));
        Assert.False(service.Store.Load(stateId).Applied);
    }

    [Fact]
    public void ChooseAllTheirs_ThenApply_WritesFinalFileAndMarksStateApplied()
    {
        var fixture = new AlsMergeFixture();
        using var repo = new TempGitRepo();
        var (stateId, _) = CreateConflictState(repo, fixture);
        var service = new ResolverService(repo.Root, repo.StateDirectory);

        var chosen = service.ChooseAll(stateId, "theirs", "alice");
        Assert.Empty(chosen.UndecidedConflictIds);
        Assert.Equal("theirs", Assert.Single(chosen.Conflicts).ResolvedOptionId);

        var apply = service.Apply(stateId, "alice");

        Assert.True(apply.Applied);
        Assert.Equal("git add " + AlsPath, apply.NextCommand);
        var finalPath = repo.PathOf(AlsPath);
        Assert.Equal(Path.GetFullPath(finalPath), apply.TargetPath);
        var finalBytes = File.ReadAllBytes(finalPath);
        Assert.Equal(ContentHash.Of(finalBytes), apply.FinalMergedHash);
        var graph = fixture.Lift(finalBytes);
        Assert.Equal(0.3, MergeHarness.NumberField(graph, fixture.TrackA, fixture.VolumeField), 9);

        var stored = service.Store.Load(stateId);
        Assert.True(stored.Applied);
        Assert.Equal(MergeStateStatus.AutoResolved, stored.Status);
        Assert.Equal(ContentHash.Of(finalBytes), stored.FinalMergedHash);
        Assert.Equal("theirs", Assert.Single(stored.Conflicts).ResolutionOptionId);
    }

    [Fact]
    public void MissingStoredInputs_FailWithClearErrorNamingStateId()
    {
        var fixture = new AlsMergeFixture();
        using var repo = new TempGitRepo();
        var (stateId, _) = CreateConflictState(repo, fixture);
        var service = new ResolverService(repo.Root, repo.StateDirectory);
        var inputsDirectory = Path.Combine(service.StateDirectory, stateId.Value, "inputs");
        Directory.Delete(inputsDirectory, recursive: true);

        var applyError = Assert.Throws<FileNotFoundException>(() => service.Apply(stateId, "tester"));
        Assert.Contains(stateId.Value, applyError.Message, StringComparison.Ordinal);

        var listError = Assert.Throws<FileNotFoundException>(() => service.List(stateId));
        Assert.Contains(stateId.Value, listError.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AcceptAuto_RecordsAuditDecisionsOncePerAutoResolution()
    {
        var fixture = new AlsMergeFixture();
        using var repo = new TempGitRepo();
        var service = new ResolverService(repo.Root, repo.StateDirectory);
        var stateId = new StateId("s-auto-audit-1");
        var baseHash = ContentHash.Of(fixture.Base);
        var state = new MergeState
        {
            Id = stateId,
            ProjectPath = AlsPath,
            FormatId = "ableton.als",
            ToolVersion = "0.1.0",
            CreatedAtUtc = new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero),
            Sides = new SideFingerprints(baseHash, baseHash, baseHash),
            Status = MergeStateStatus.Clean,
            AutoResolutions =
            [
                new AutoResolutionRecord("policy.ignore", fixture.TrackA, "color", "ours"),
                new AutoResolutionRecord("policy.ignore", fixture.TrackA, "name", "ours"),
            ],
            Vcs = VcsKinds.Git,
            VcsFile = AlsPath,
        };
        service.Store.Save(state);
        service.Store.SaveInputs(stateId, fixture.Base, fixture.Base, fixture.Base);

        service.AcceptAuto(stateId, "alice");

        var stored = service.Store.Load(stateId);
        Assert.Equal(2, stored.Decisions.Count);
        Assert.All(stored.Decisions, static decision => Assert.Equal("auto", decision.OptionId));
        Assert.All(stored.Decisions, static decision => Assert.Equal(DecisionSource.Auto, decision.Source));

        var second = service.AcceptAuto(stateId, "alice");
        Assert.Equal(2, service.Store.Load(stateId).Decisions.Count);
        Assert.Empty(second.Conflicts);
    }

    private static (StateId StateId, string ConflictId) CreateConflictState(TempGitRepo repo, AlsMergeFixture fixture)
    {
        using var inputs = new TestDirectory();
        var ours = fixture.EditTrackVolume(fixture.Base, fixture.TrackA, 0.2);
        var theirs = fixture.EditTrackVolume(fixture.Base, fixture.TrackA, 0.3);
        var basePath = inputs.PathOf("base.bin");
        File.WriteAllBytes(basePath, fixture.Base);
        var theirsPath = inputs.PathOf("theirs.bin");
        File.WriteAllBytes(theirsPath, theirs);
        var oursPath = repo.Write(AlsPath, ours);
        var writer = new StringWriter();
        var exit = new GitDriverCommand().Run(
            repo.Root,
            new GitDriverArgs(basePath, oursPath, theirsPath, 7, AlsPath),
            writer,
            CancellationToken.None);
        Assert.Equal(1, exit);
        var store = new MergeStateStore(repo.StateDirectory);
        var state = Assert.Single(store.List());
        var conflict = Assert.Single(state.Conflicts);
        return (state.Id, conflict.Id);
    }
}