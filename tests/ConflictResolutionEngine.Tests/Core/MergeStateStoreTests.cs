using ConflictResolutionEngine.Core.Model;
using ConflictResolutionEngine.Core.State;

namespace ConflictResolutionEngine.Tests.Core;

public sealed class MergeStateStoreTests
{
    private static MergeState CreateState(
        StateId id,
        string projectPath,
        DateTimeOffset created,
        MergeStateStatus status = MergeStateStatus.Conflicted)
    {
        var baseHash = ContentHash.OfString("base-" + id.Value);
        var oursHash = ContentHash.OfString("ours-" + id.Value);
        var theirsHash = ContentHash.OfString("theirs-" + id.Value);
        var trackId = new EntityId(EntityKind.Track, "als:5");
        return new MergeState
        {
            Id = id,
            ProjectPath = projectPath,
            FormatId = "ableton.als",
            ToolVersion = "0.1.0",
            CreatedAtUtc = created,
            Sides = new SideFingerprints(baseHash, oursHash, theirsHash),
            Status = status,
            Conflicts = [new ConflictStateRecord("C-1", "FieldValue", trackId, "volume")],
            AutoResolutions = [new AutoResolutionRecord("policy.cosmetic", trackId, "color", "ours")],
            Decisions = [new DecisionRecord("C-1", "theirs", "alice", created.AddSeconds(1))],
            Stats = new MergeStateStats(1, 0, 2, 1, 3, 1, 1),
            Verification = new VerificationSummary(VerificationVerdict.PendingNoAudio, Notes: "no audio"),
            PartialMergedHash = ContentHash.OfString("partial-" + id.Value),
            Applied = false,
            Vcs = VcsKinds.Git,
            VcsFile = projectPath,
            Warnings = ["w1", "w2"],
        };
    }

    [Fact]
    public void SaveLoad_RoundTrip_AndDeterministicSerialization()
    {
        using var directory = new TestDirectory();
        var store = new MergeStateStore(Path.Combine(directory.Root, "state"));
        var id = new StateId("s-abc123def456");
        var state = CreateState(id, "projects/song.als", new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero));

        store.Save(state);

        Assert.True(File.Exists(store.StatePath(id)));
        Assert.Equal(Path.Combine(store.StateDirectory, id.Value, "state.json"), store.StatePath(id));

        var firstBytes = File.ReadAllBytes(store.StatePath(id));
        store.Save(state);
        var secondBytes = File.ReadAllBytes(store.StatePath(id));
        Assert.Equal(firstBytes, secondBytes);

        var loaded = store.Load(id);
        Assert.Equal(id, loaded.Id);
        Assert.Equal(state.ProjectPath, loaded.ProjectPath);
        Assert.Equal(state.FormatId, loaded.FormatId);
        Assert.Equal(state.ToolVersion, loaded.ToolVersion);
        Assert.Equal(state.CreatedAtUtc, loaded.CreatedAtUtc);
        Assert.NotNull(loaded.Sides);
        Assert.Equal(state.Sides!.Base, loaded.Sides!.Base);
        Assert.Equal(state.Sides.Ours, loaded.Sides.Ours);
        Assert.Equal(state.Sides.Theirs, loaded.Sides.Theirs);
        Assert.Equal(MergeStateStatus.Conflicted, loaded.Status);

        var conflict = Assert.Single(loaded.Conflicts);
        Assert.Equal("C-1", conflict.Id);
        Assert.Equal("FieldValue", conflict.Kind);
        Assert.Equal(new EntityId(EntityKind.Track, "als:5"), conflict.Entity);
        Assert.Equal("volume", conflict.Field);

        var auto = Assert.Single(loaded.AutoResolutions);
        Assert.Equal("policy.cosmetic", auto.RuleId);
        Assert.Equal("ours", auto.ChosenSource);

        var decision = Assert.Single(loaded.Decisions);
        Assert.Equal("theirs", decision.OptionId);
        Assert.Equal("alice", decision.Actor);
        Assert.Equal(DecisionSource.User, decision.Source);

        Assert.NotNull(loaded.Stats);
        Assert.Equal(3, loaded.Stats!.FieldsMerged);
        Assert.Equal(1, loaded.Stats.ConflictCount);

        Assert.NotNull(loaded.Verification);
        Assert.Equal(VerificationVerdict.PendingNoAudio, loaded.Verification!.Verdict);
        Assert.Equal("no audio", loaded.Verification.Notes);

        Assert.Equal<ContentHash?>(state.PartialMergedHash, loaded.PartialMergedHash);
        Assert.Null(loaded.FinalMergedHash);
        Assert.False(loaded.Applied);
        Assert.Equal(VcsKinds.Git, loaded.Vcs);
        Assert.Equal("projects/song.als", loaded.VcsFile);
        Assert.Null(loaded.ErrorCode);
        Assert.Null(loaded.ErrorMessage);
        string[] expectedWarnings = ["w1", "w2"];
        Assert.Equal(expectedWarnings, loaded.Warnings);
    }

    [Fact]
    public void TryLoadAndLoad_MissingState()
    {
        using var directory = new TestDirectory();
        var store = new MergeStateStore(Path.Combine(directory.Root, "state"));
        var missing = new StateId("s-missing");

        Assert.False(store.TryLoad(missing, out var state));
        Assert.Null(state);

        var exception = Assert.Throws<FileNotFoundException>(() => store.Load(missing));
        Assert.Contains("s-missing", exception.Message);
    }
    [Fact]
    public void List_And_FindLatest_OrderByCreatedAt()
    {
        using var directory = new TestDirectory();
        var store = new MergeStateStore(Path.Combine(directory.Root, "state"));
        var olderId = StateId.Compute("projects/song.als", ContentHash.OfString("a1"), ContentHash.OfString("a2"), ContentHash.OfString("a3"));
        var newerId = StateId.Compute("projects/song.als", ContentHash.OfString("b1"), ContentHash.OfString("b2"), ContentHash.OfString("b3"));
        var otherId = StateId.Compute("projects/other.rpp", ContentHash.OfString("c1"), ContentHash.OfString("c2"), ContentHash.OfString("c3"));

        store.Save(CreateState(olderId, "projects/song.als", new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero)));
        store.Save(CreateState(newerId, "projects/song.als", new DateTimeOffset(2026, 1, 2, 0, 0, 0, TimeSpan.Zero)));
        store.Save(CreateState(otherId, "projects/other.rpp", new DateTimeOffset(2026, 1, 3, 0, 0, 0, TimeSpan.Zero)));

        var states = store.List();
        Assert.Equal(3, states.Count);
        Assert.Equal(otherId, states[0].Id);
        Assert.Equal(newerId, states[1].Id);
        Assert.Equal(olderId, states[2].Id);

        var latest = store.FindLatest("projects\\song.als");
        Assert.NotNull(latest);
        Assert.Equal(newerId, latest!.Id);

        Assert.Null(store.FindLatest("projects/unknown.als"));
    }

    [Fact]
    public void Delete_RemovesStateDirectory()
    {
        using var directory = new TestDirectory();
        var store = new MergeStateStore(Path.Combine(directory.Root, "state"));
        var id = new StateId("s-delete-me");
        store.Save(CreateState(id, "projects/song.als", DateTimeOffset.UtcNow));

        store.Delete(id);

        Assert.False(store.TryLoad(id, out _));
        Assert.False(Directory.Exists(store.StateDirectoryFor(id)));
    }

    [Fact]
    public void SaveInputs_And_ReadInputs_RoundTrip()
    {
        using var directory = new TestDirectory();
        var store = new MergeStateStore(Path.Combine(directory.Root, "state"));
        var id = new StateId("s-inputs");
        byte[] baseBytes = [1, 2, 3];
        byte[] oursBytes = [4, 5, 6, 7];
        byte[] theirsBytes = [];

        store.SaveInputs(id, baseBytes, oursBytes, theirsBytes);

        var inputsDirectory = Path.Combine(store.StateDirectoryFor(id), "inputs");
        Assert.True(File.Exists(Path.Combine(inputsDirectory, "base.bin")));
        Assert.True(File.Exists(Path.Combine(inputsDirectory, "ours.bin")));
        Assert.True(File.Exists(Path.Combine(inputsDirectory, "theirs.bin")));

        var inputs = store.ReadInputs(id);
        Assert.Equal(baseBytes, inputs.Base);
        Assert.Equal(oursBytes, inputs.Ours);
        Assert.Equal(theirsBytes, inputs.Theirs);

        var missingId = new StateId("s-no-inputs");
        var exception = Assert.Throws<FileNotFoundException>(() => store.ReadInputs(missingId));
        Assert.Contains("s-no-inputs", exception.Message);
    }

    [Fact]
    public void StateId_IsStableAndSensitiveToEachSideHash()
    {
        var baseHash = ContentHash.OfString("base");
        var oursHash = ContentHash.OfString("ours");
        var theirsHash = ContentHash.OfString("theirs");

        var id = StateId.Compute("projects/song.als", baseHash, oursHash, theirsHash);
        var same = StateId.Compute("projects/song.als", baseHash, oursHash, theirsHash);
        var windowsSeparators = StateId.Compute("projects\\song.als", baseHash, oursHash, theirsHash);

        Assert.Equal(id, same);
        Assert.Equal(id, windowsSeparators);
        Assert.StartsWith("s-", id.Value);
        Assert.Equal(14, id.Value.Length);
        Assert.Equal(id.Value, id.ToString());

        Assert.NotEqual(id, StateId.Compute("projects/song.als", ContentHash.OfString("base2"), oursHash, theirsHash));
        Assert.NotEqual(id, StateId.Compute("projects/song.als", baseHash, ContentHash.OfString("ours2"), theirsHash));
        Assert.NotEqual(id, StateId.Compute("projects/song.als", baseHash, oursHash, ContentHash.OfString("theirs2")));
        Assert.NotEqual(id, StateId.Compute("projects/other.als", baseHash, oursHash, theirsHash));

        Assert.True(StateId.TryParse(id.Value, out var parsed));
        Assert.Equal(id, parsed);
        Assert.False(StateId.TryParse("", out _));
        Assert.False(StateId.TryParse(null, out _));
    }

    [Fact]
    public void StateLocationResolver_ResolvesExplicitOrRepoRelativeDirectory()
    {
        using var directory = new TestDirectory();

        var defaultDirectory = StateLocationResolver.Resolve(directory.Root);
        Assert.Equal(
            Path.GetFullPath(Path.Combine(directory.Root, ".dawmerge", "state")),
            defaultDirectory);

        var explicitDirectory = Path.Combine(directory.Root, "custom-state");
        Assert.Equal(
            Path.GetFullPath(explicitDirectory),
            StateLocationResolver.Resolve(directory.Root, explicitDirectory));
    }

    [Fact]
    public void DecisionLog_AppendAndLatestFor()
    {
        var timestamp = new DateTimeOffset(2026, 2, 3, 4, 5, 6, TimeSpan.Zero);
        var log = DecisionLog.Empty
            .Append(new DecisionRecord("c1", "ours", "alice", timestamp))
            .Append(new DecisionRecord("c2", "theirs", "bob", timestamp))
            .Append(new DecisionRecord("c1", "theirs", "carol", timestamp.AddMinutes(1)));

        Assert.Equal(3, log.Entries.Count);
        Assert.Equal("theirs", log.LatestFor("c1")!.OptionId);
        Assert.Equal("carol", log.LatestFor("c1")!.Actor);
        Assert.Equal("bob", log.LatestFor("c2")!.Actor);
        Assert.Null(log.LatestFor("unknown"));
    }
}
