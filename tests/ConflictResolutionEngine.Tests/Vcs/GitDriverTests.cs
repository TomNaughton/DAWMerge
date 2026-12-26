using System.Text;
using ConflictResolutionEngine.Core.Abstractions;
using ConflictResolutionEngine.Core.Model;
using ConflictResolutionEngine.Core.State;
using ConflictResolutionEngine.Engine;
using ConflictResolutionEngine.Formats;
using ConflictResolutionEngine.Tests.Core;
using ConflictResolutionEngine.Tests.Fixtures;
using ConflictResolutionEngine.Tests.Merge;
using ConflictResolutionEngine.Vcs.Git;

namespace ConflictResolutionEngine.Tests.Vcs;

public sealed class GitDriverTests
{
    private const string AlsPath = "projects/project.als";

    [Fact]
    public void FastPath_IdenticalAndTakeOurs_LeaveOursUntouched()
    {
        var fixture = new AlsMergeFixture();
        using var repo = new TempGitRepo();
        using var inputs = new TestDirectory();
        var edited = fixture.EditTrackVolume(fixture.Base, fixture.TrackA, 0.25);

        var takeOursExit = RunDriver(
            repo,
            inputs,
            AlsPath,
            fixture.Base,
            edited,
            fixture.Base,
            out var takeOursError);

        Assert.Equal(0, takeOursExit);
        Assert.Equal(string.Empty, takeOursError);
        Assert.Equal(edited, File.ReadAllBytes(repo.PathOf(AlsPath)));
        Assert.False(Directory.Exists(repo.StateDirectory));

        var identicalExit = RunDriver(repo, inputs, AlsPath, fixture.Base, edited, edited, out _);

        Assert.Equal(0, identicalExit);
        Assert.Equal(edited, File.ReadAllBytes(repo.PathOf(AlsPath)));
        Assert.False(Directory.Exists(repo.StateDirectory));
    }

    [Fact]
    public void FastPath_TakeTheirs_WritesTheirsAtomically()
    {
        var fixture = new AlsMergeFixture();
        using var repo = new TempGitRepo();
        using var inputs = new TestDirectory();
        var theirs = fixture.EditTrackName(fixture.Base, fixture.TrackA, "Their Track");

        var exit = RunDriver(repo, inputs, AlsPath, fixture.Base, fixture.Base, theirs, out var stderr);

        Assert.Equal(0, exit);
        Assert.Equal(string.Empty, stderr);
        Assert.Equal(theirs, File.ReadAllBytes(repo.PathOf(AlsPath)));
        Assert.False(Directory.Exists(repo.StateDirectory));
    }

    [Fact]
    public void CleanMerge_WritesMergedBytesAndAppliedStateUnderGitDirectory()
    {
        var fixture = new AlsMergeFixture();
        using var repo = new TempGitRepo();
        using var inputs = new TestDirectory();
        var ours = fixture.EditTrackVolume(fixture.Base, fixture.TrackA, 0.25);
        var theirs = fixture.EditTrackName(fixture.Base, fixture.TrackA, "Drums Theirs");

        var exit = RunDriver(repo, inputs, AlsPath, fixture.Base, ours, theirs, out var stderr);

        Assert.Equal(0, exit);
        Assert.Contains("merged", stderr, StringComparison.Ordinal);
        var mergedBytes = File.ReadAllBytes(repo.PathOf(AlsPath));
        var graph = fixture.Lift(mergedBytes);
        Assert.Equal(0.25, MergeHarness.NumberField(graph, fixture.TrackA, fixture.VolumeField), 9);
        Assert.Equal("Drums Theirs", MergeHarness.TextField(graph, fixture.TrackA, "name"));

        var store = new MergeStateStore(repo.StateDirectory);
        var state = Assert.Single(store.List());
        Assert.Equal(AlsPath, state.ProjectPath);
        Assert.Equal(VcsKinds.Git, state.Vcs);
        Assert.Equal(AlsPath, state.VcsFile);
        Assert.Equal(MergeStateStatus.Clean, state.Status);
        Assert.True(state.Applied);
        Assert.Equal(ContentHash.Of(mergedBytes), state.FinalMergedHash);
        var storedInputs = store.ReadInputs(state.Id);
        Assert.Equal(fixture.Base, storedInputs.Base);
        Assert.Equal(ours, storedInputs.Ours);
        Assert.Equal(theirs, storedInputs.Theirs);
    }

    [Fact]
    public void Conflict_WritesPartialOursWithTheirNonConflictingEdits_AndSavesState()
    {
        var fixture = new AlsMergeFixture();
        using var repo = new TempGitRepo();
        using var inputs = new TestDirectory();
        var ours = fixture.EditTrackVolume(fixture.Base, fixture.TrackA, 0.2);
        var theirs = fixture.EditTrackName(
            fixture.EditTrackVolume(fixture.Base, fixture.TrackA, 0.3),
            fixture.TrackA,
            "Their Track");

        var exit = RunDriver(repo, inputs, AlsPath, fixture.Base, ours, theirs, out var stderr);

        Assert.Equal(1, exit);
        Assert.Contains("1 conflict(s)", stderr, StringComparison.Ordinal);
        Assert.Contains("dawmerge resolve --state s-", stderr, StringComparison.Ordinal);
        var partial = File.ReadAllBytes(repo.PathOf(AlsPath));
        var graph = fixture.Lift(partial);
        Assert.Equal(0.2, MergeHarness.NumberField(graph, fixture.TrackA, fixture.VolumeField), 9);
        Assert.Equal("Their Track", MergeHarness.TextField(graph, fixture.TrackA, "name"));

        var store = new MergeStateStore(repo.StateDirectory);
        var state = Assert.Single(store.List());
        Assert.Equal(MergeStateStatus.Conflicted, state.Status);
        Assert.Equal(AlsPath, state.VcsFile);
        Assert.Equal(VcsKinds.Git, state.Vcs);
        Assert.False(state.Applied);
        Assert.Single(state.Conflicts);
        Assert.Contains("State " + state.Id.Value, stderr, StringComparison.Ordinal);
    }

    [Fact]
    public void UnsupportedTwoSidedChange_KeepsOursAndSavesUnsupportedFormatErrorState()
    {
        using var repo = new TempGitRepo();
        using var inputs = new TestDirectory();
        var baseBytes = Encoding.UTF8.GetBytes("base");
        var oursBytes = Encoding.UTF8.GetBytes("ours");
        var theirsBytes = Encoding.UTF8.GetBytes("theirs");

        var exit = RunDriver(repo, inputs, "notes.xyz", baseBytes, oursBytes, theirsBytes, out var stderr);

        Assert.Equal(1, exit);
        Assert.Contains("binary format not supported", stderr, StringComparison.Ordinal);
        Assert.Contains("git checkout --ours|--theirs -- notes.xyz", stderr, StringComparison.Ordinal);
        Assert.Equal(oursBytes, File.ReadAllBytes(repo.PathOf("notes.xyz")));

        var store = new MergeStateStore(repo.StateDirectory);
        var state = Assert.Single(store.List());
        Assert.Equal("unsupported-format", state.ErrorCode);
        Assert.Equal(MergeStateStatus.Failed, state.Status);
        Assert.Equal(VcsKinds.Git, state.Vcs);
        Assert.Equal("notes.xyz", state.VcsFile);
        Assert.False(state.Applied);
    }

    [Fact]
    public void CorruptInput_KeepsOursAndSavesCorruptErrorState()
    {
        var fixture = new RppMergeFixture();
        using var repo = new TempGitRepo();
        using var inputs = new TestDirectory();
        var corrupt = Encoding.UTF8.GetBytes("<REAPER_PROJECT 0.1 \"7.0\" 1\n  <TRACK\n");
        var theirs = fixture.EditTrackName(fixture.Base, fixture.TrackC, "Keys Theirs");

        var exit = RunDriver(repo, inputs, "project.rpp", fixture.Base, corrupt, theirs, out var stderr);

        Assert.Equal(1, exit);
        Assert.Contains("corrupt-ours", stderr, StringComparison.Ordinal);
        Assert.Equal(corrupt, File.ReadAllBytes(repo.PathOf("project.rpp")));

        var store = new MergeStateStore(repo.StateDirectory);
        var state = Assert.Single(store.List());
        Assert.Equal("corrupt-ours", state.ErrorCode);
        Assert.Equal(MergeStateStatus.Failed, state.Status);
        Assert.False(state.Applied);
    }

    [Fact]
    public void SelfCheckFailure_KeepsOursUntouchedAndSavesErrorState()
    {
        var fixture = new AlsMergeFixture();
        using var repo = new TempGitRepo();
        using var inputs = new TestDirectory();
        var ours = fixture.EditTrackVolume(fixture.Base, fixture.TrackA, 0.25);
        var theirs = fixture.EditTrackName(fixture.Base, fixture.TrackA, "Drums Theirs");
        var orchestrator = new MergeOrchestrator(new AdapterRegistry([new FaultyApplyAdapter(fixture.Adapter)]));

        var exit = RunDriver(
            repo,
            inputs,
            AlsPath,
            fixture.Base,
            ours,
            theirs,
            out var stderr,
            orchestrator);

        Assert.Equal(1, exit);
        Assert.Contains("self-check-failed", stderr, StringComparison.Ordinal);
        Assert.Equal(ours, File.ReadAllBytes(repo.PathOf(AlsPath)));

        var store = new MergeStateStore(repo.StateDirectory);
        var state = Assert.Single(store.List());
        Assert.Equal("self-check-failed", state.ErrorCode);
        Assert.Equal(MergeStateStatus.Failed, state.Status);
        Assert.False(state.Applied);
    }

    private static int RunDriver(
        TempGitRepo repo,
        TestDirectory inputs,
        string relativePath,
        byte[] baseBytes,
        byte[] oursBytes,
        byte[] theirsBytes,
        out string stderr,
        MergeOrchestrator? orchestrator = null)
    {
        var basePath = inputs.PathOf("base.bin");
        File.WriteAllBytes(basePath, baseBytes);
        var theirsPath = inputs.PathOf("theirs.bin");
        File.WriteAllBytes(theirsPath, theirsBytes);
        var oursPath = repo.Write(relativePath, oursBytes);
        var writer = new StringWriter();
        var command = new GitDriverCommand(orchestrator);
        var exit = command.Run(
            repo.Root,
            new GitDriverArgs(basePath, oursPath, theirsPath, 7, relativePath),
            writer,
            CancellationToken.None);
        stderr = writer.ToString();
        return exit;
    }

    private sealed class FaultyApplyAdapter : IProjectAdapter
    {
        private readonly IProjectAdapter _inner;

        public FaultyApplyAdapter(IProjectAdapter inner)
        {
            _inner = inner;
        }

        public string FormatId => _inner.FormatId;

        public string DisplayName => _inner.DisplayName;

        public IFormatCodec Codec => _inner.Codec;

        public ProjectGraph Lift(NativeDocument document, LiftOptions options, CancellationToken cancellationToken)
        {
            return _inner.Lift(document, options, cancellationToken);
        }

        public NativePatchResult Apply(NativeDocument ours, NativePatchContext context, CancellationToken cancellationToken)
        {
            _ = context;
            cancellationToken.ThrowIfCancellationRequested();
            return new NativePatchResult(ours, []);
        }

        public TimelineProjection? ProjectTimeline(ProjectGraph graph, CancellationToken cancellationToken)
        {
            return _inner.ProjectTimeline(graph, cancellationToken);
        }

        public IEntityIdAllocator CreateIdAllocator(ProjectGraph targetGraph)
        {
            return _inner.CreateIdAllocator(targetGraph);
        }
    }
}