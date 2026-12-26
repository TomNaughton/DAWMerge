using System.Text.Json;
using ConflictResolutionEngine.Core.Model;
using ConflictResolutionEngine.Core.State;
using ConflictResolutionEngine.Tests.Cli;
using ConflictResolutionEngine.Tests.Core;
using ConflictResolutionEngine.Tests.Fixtures;
using ConflictResolutionEngine.Tests.Merge;
using ConflictResolutionEngine.Vcs.Perforce;

namespace ConflictResolutionEngine.Tests.Vcs;

public sealed class P4ResolveTests
{
    private const string DepotPath = P4TestSupport.DepotPath;

    [Fact]
    public async Task CleanMerge_WritesMergedWorkspace_AcceptsWithAy_AndExitsZero()
    {
        var fixture = new AlsMergeFixture();
        var ours = fixture.EditTrackVolume(fixture.Base, fixture.TrackA, 0.25);
        var theirs = fixture.EditTrackName(fixture.Base, fixture.TrackA, "Drums Theirs");
        using var work = new TestDirectory();
        var clientFile = work.PathOf("project.als");
        File.WriteAllBytes(clientFile, ours);
        using var shim = new FakeP4Shim();
        P4TestSupport.AddPreview(shim, clientFile, DepotPath, "2");
        P4TestSupport.AddTheirs(shim, DepotPath, "2", theirs);
        P4TestSupport.AddBaseResolve(shim, clientFile, "10");
        P4TestSupport.AddFiles(shim, DepotPath, "10", "1");
        P4TestSupport.AddPrint(shim, DepotPath + "#1", fixture.Base);
        P4TestSupport.AddAccept(shim, clientFile);

        var config = P4TestSupport.ConfigFor(shim);
        var service = new P4ResolveService(new PerforceClient(config.Perforce));
        var report = await service.ResolveAsync(new P4ResolveRequest([clientFile], config), CancellationToken.None);

        Assert.Equal(0, report.ExitCode);
        var entry = Assert.Single(report.Files);
        Assert.Equal(P4ResolveOutcome.Merged, entry.Outcome);
        Assert.Equal(DepotPath, entry.DepotPath);
        Assert.NotNull(entry.StateId);
        Assert.Equal(1, shim.CountInvocations("resolve", "-ay", clientFile));

        var merged = File.ReadAllBytes(clientFile);
        Assert.Equal(ContentHash.Of(merged), entry.MergedHash);
        var graph = fixture.Lift(merged);
        Assert.Equal(0.25, MergeHarness.NumberField(graph, fixture.TrackA, fixture.VolumeField), 9);
        Assert.Equal("Drums Theirs", MergeHarness.TextField(graph, fixture.TrackA, "name"));

        var stateDirectory = work.PathOf(".dawmerge/state");
        var state = Assert.Single(new MergeStateStore(stateDirectory).List());
        Assert.Equal(VcsKinds.Perforce, state.Vcs);
        Assert.Equal(DepotPath, state.VcsFile);
        Assert.True(state.Applied);
    }

    [Fact]
    public async Task Conflict_WritesPartialWithoutAy_KeepsStateAndExitsOne()
    {
        var fixture = new AlsMergeFixture();
        var ours = fixture.EditTrackVolume(fixture.Base, fixture.TrackA, 0.2);
        var theirs = fixture.EditTrackVolume(fixture.Base, fixture.TrackA, 0.3);
        using var work = new TestDirectory();
        var clientFile = work.PathOf("project.als");
        File.WriteAllBytes(clientFile, ours);
        using var shim = new FakeP4Shim();
        P4TestSupport.AddPreview(shim, clientFile, DepotPath, "2");
        P4TestSupport.AddTheirs(shim, DepotPath, "2", theirs);
        P4TestSupport.AddBaseResolve(shim, clientFile, "10");
        P4TestSupport.AddFiles(shim, DepotPath, "10", "1");
        P4TestSupport.AddPrint(shim, DepotPath + "#1", fixture.Base);

        var config = P4TestSupport.ConfigFor(shim);
        var service = new P4ResolveService(new PerforceClient(config.Perforce));
        var report = await service.ResolveAsync(new P4ResolveRequest([clientFile], config), CancellationToken.None);

        Assert.Equal(1, report.ExitCode);
        var entry = Assert.Single(report.Files);
        Assert.Equal(P4ResolveOutcome.Conflicted, entry.Outcome);
        Assert.Equal(1, entry.ConflictCount);
        Assert.Contains("dawmerge resolve --state", entry.Next, StringComparison.Ordinal);
        Assert.False(shim.WasInvoked("resolve", "-ay"));

        var partial = File.ReadAllBytes(clientFile);
        Assert.Equal(ours, partial);
        Assert.NotNull(fixture.Lift(partial));
        var stateDirectory = work.PathOf(".dawmerge/state");
        var state = Assert.Single(new MergeStateStore(stateDirectory).List());
        Assert.Equal(MergeStateStatus.Conflicted, state.Status);
        Assert.Equal(VcsKinds.Perforce, state.Vcs);
    }

    [Fact]
    public async Task DryRun_MergesInMemoryWithoutWritingFilesStateOrAy()
    {
        var fixture = new AlsMergeFixture();
        var ours = fixture.EditTrackVolume(fixture.Base, fixture.TrackA, 0.25);
        var theirs = fixture.EditTrackName(fixture.Base, fixture.TrackA, "Drums Theirs");
        using var work = new TestDirectory();
        var clientFile = work.PathOf("project.als");
        File.WriteAllBytes(clientFile, ours);
        using var shim = new FakeP4Shim();
        P4TestSupport.AddPreview(shim, clientFile, DepotPath, "2");
        P4TestSupport.AddTheirs(shim, DepotPath, "2", theirs);
        P4TestSupport.AddBaseResolve(shim, clientFile, "10");
        P4TestSupport.AddFiles(shim, DepotPath, "10", "1");
        P4TestSupport.AddPrint(shim, DepotPath + "#1", fixture.Base);

        var config = P4TestSupport.ConfigFor(shim);
        var service = new P4ResolveService(new PerforceClient(config.Perforce));
        var report = await service.ResolveAsync(
            new P4ResolveRequest([clientFile], config, DryRun: true),
            CancellationToken.None);

        Assert.True(report.DryRun);
        Assert.Equal(0, report.ExitCode);
        var entry = Assert.Single(report.Files);
        Assert.Equal(P4ResolveOutcome.Merged, entry.Outcome);
        Assert.Null(entry.StateId);
        Assert.Equal(ours, File.ReadAllBytes(clientFile));
        Assert.False(Directory.Exists(work.PathOf(".dawmerge")));
        Assert.False(shim.WasInvoked("resolve", "-ay"));
    }

    [Fact]
    public async Task UnsupportedFile_IsReportedAndLeftUntouched()
    {
        using var work = new TestDirectory();
        var clientFile = work.PathOf("notes.txt");
        var original = System.Text.Encoding.UTF8.GetBytes("not a project");
        File.WriteAllBytes(clientFile, original);
        using var shim = new FakeP4Shim();
        P4TestSupport.AddPreview(shim, clientFile, "//depot/projects/notes.txt", "2");

        var config = P4TestSupport.ConfigFor(shim);
        var service = new P4ResolveService(new PerforceClient(config.Perforce));
        var report = await service.ResolveAsync(new P4ResolveRequest([clientFile], config), CancellationToken.None);

        Assert.Equal(1, report.ExitCode);
        var entry = Assert.Single(report.Files);
        Assert.Equal(P4ResolveOutcome.Unsupported, entry.Outcome);
        Assert.Equal(original, File.ReadAllBytes(clientFile));
        Assert.False(shim.WasInvoked("resolve", "-ay"));
    }

    [Fact]
    public async Task BaseResolution_FallsBackToHaveWhenResolveOutputHasNoChange()
    {
        var fixture = new AlsMergeFixture();
        var ours = fixture.EditTrackVolume(fixture.Base, fixture.TrackA, 0.25);
        var theirs = fixture.EditTrackName(fixture.Base, fixture.TrackA, "Drums Theirs");
        using var work = new TestDirectory();
        var clientFile = work.PathOf("project.als");
        File.WriteAllBytes(clientFile, ours);
        using var shim = new FakeP4Shim();
        P4TestSupport.AddPreview(shim, clientFile, DepotPath, "2");
        P4TestSupport.AddTheirs(shim, DepotPath, "2", theirs);
        P4TestSupport.AddHave(shim, clientFile, "1");
        P4TestSupport.AddPrint(shim, DepotPath + "#1", fixture.Base);
        P4TestSupport.AddAccept(shim, clientFile);

        var config = P4TestSupport.ConfigFor(shim);
        var service = new P4ResolveService(new PerforceClient(config.Perforce));
        var report = await service.ResolveAsync(new P4ResolveRequest([clientFile], config), CancellationToken.None);

        Assert.Equal(0, report.ExitCode);
        Assert.Equal(P4ResolveOutcome.Merged, Assert.Single(report.Files).Outcome);
        Assert.True(shim.WasInvoked("have", clientFile));
        var graph = fixture.Lift(File.ReadAllBytes(clientFile));
        Assert.Equal("Drums Theirs", MergeHarness.TextField(graph, fixture.TrackA, "name"));
    }

    [Fact]
    public async Task TheirsResolution_FallsBackToHeadWhenPreviewLacksRevision()
    {
        var fixture = new AlsMergeFixture();
        var ours = fixture.EditTrackVolume(fixture.Base, fixture.TrackA, 0.25);
        var theirs = fixture.EditTrackName(fixture.Base, fixture.TrackA, "Drums Theirs");
        using var work = new TestDirectory();
        var clientFile = work.PathOf("project.als");
        File.WriteAllBytes(clientFile, ours);
        using var shim = new FakeP4Shim();
        P4TestSupport.AddPreview(shim, clientFile, DepotPath, theirsRevision: null);
        P4TestSupport.AddPrint(shim, DepotPath + "#head", theirs);
        P4TestSupport.AddBaseResolve(shim, clientFile, "10");
        P4TestSupport.AddFiles(shim, DepotPath, "10", "1");
        P4TestSupport.AddPrint(shim, DepotPath + "#1", fixture.Base);
        P4TestSupport.AddAccept(shim, clientFile);

        var config = P4TestSupport.ConfigFor(shim);
        var service = new P4ResolveService(new PerforceClient(config.Perforce));
        var report = await service.ResolveAsync(new P4ResolveRequest([clientFile], config), CancellationToken.None);

        Assert.Equal(0, report.ExitCode);
        Assert.True(shim.WasInvoked("print", "-q", DepotPath + "#head"));
        var graph = fixture.Lift(File.ReadAllBytes(clientFile));
        Assert.Equal("Drums Theirs", MergeHarness.TextField(graph, fixture.TrackA, "name"));
    }

    [Fact]
    public async Task ResolveApplyWithP4Accept_WritesFinalFileAndAcceptsWithAy()
    {
        var fixture = new AlsMergeFixture();
        var ours = fixture.EditTrackVolume(fixture.Base, fixture.TrackA, 0.2);
        var theirs = fixture.EditTrackVolume(fixture.Base, fixture.TrackA, 0.3);
        using var work = new TestDirectory();
        var clientFile = work.PathOf("project.als");
        File.WriteAllBytes(clientFile, ours);
        using var shim = new FakeP4Shim();
        P4TestSupport.AddPreview(shim, clientFile, DepotPath, "2");
        P4TestSupport.AddTheirs(shim, DepotPath, "2", theirs);
        P4TestSupport.AddBaseResolve(shim, clientFile, "10");
        P4TestSupport.AddFiles(shim, DepotPath, "10", "1");
        P4TestSupport.AddPrint(shim, DepotPath + "#1", fixture.Base);
        P4TestSupport.AddAccept(shim, clientFile);
        WriteConfig(work, shim.Executable);

        var resolve = CliHarness.Run(["p4", "resolve", "--repo", work.Root, clientFile]);
        Assert.Equal(1, resolve.ExitCode);
        var stateDirectory = work.PathOf(".dawmerge/state");
        var state = Assert.Single(new MergeStateStore(stateDirectory).List());
        Assert.Equal(VcsKinds.Perforce, state.Vcs);

        var apply = CliHarness.Run(
        [
            "resolve",
            "--repo",
            work.Root,
            "--state",
            state.Id.Value,
            "--choose-all",
            "theirs",
            "--apply",
            "--p4-accept",
        ]);

        Assert.Equal(0, apply.ExitCode);
        Assert.Contains("p4 submit", apply.Stdout, StringComparison.Ordinal);
        Assert.Equal(1, shim.CountInvocations("resolve", "-ay", clientFile));
        var graph = fixture.Lift(File.ReadAllBytes(clientFile));
        Assert.Equal(0.3, MergeHarness.NumberField(graph, fixture.TrackA, fixture.VolumeField), 9);
        Assert.True(new MergeStateStore(stateDirectory).Load(state.Id).Applied);
    }

    [Fact]
    public void MissingP4Executable_ExitsWithUsageError()
    {
        using var work = new TestDirectory();
        WriteConfig(work, work.PathOf("does-not-exist-p4"));

        var result = CliHarness.Run(["p4", "resolve", "--repo", work.Root]);

        Assert.Equal(2, result.ExitCode);
        Assert.Contains("was not found", result.Stderr, StringComparison.Ordinal);
    }

    private static void WriteConfig(TestDirectory work, string executable)
    {
        var directory = work.PathOf(".dawmerge");
        Directory.CreateDirectory(directory);
        var json = "{\n  \"perforce\": { \"p4Executable\": " + JsonSerializer.Serialize(executable) + " }\n}\n";
        File.WriteAllText(Path.Combine(directory, "config.json"), json);
    }
}
