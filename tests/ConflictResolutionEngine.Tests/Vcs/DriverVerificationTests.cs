using ConflictResolutionEngine.Audio.Stems;
using ConflictResolutionEngine.Core.Config;
using ConflictResolutionEngine.Core.Conflicts;
using ConflictResolutionEngine.Core.Merge;
using ConflictResolutionEngine.Core.Model;
using ConflictResolutionEngine.Core.State;
using ConflictResolutionEngine.Engine;
using ConflictResolutionEngine.Tests.Cli;
using ConflictResolutionEngine.Tests.Core;
using ConflictResolutionEngine.Tests.Fixtures;
using ConflictResolutionEngine.Tests.Merge;
using ConflictResolutionEngine.Tests.Verify;
using ConflictResolutionEngine.Vcs.Git;

namespace ConflictResolutionEngine.Tests.Vcs;

/// <summary>
/// End-to-end verification inside the Git driver: one volume conflict whose sides render the same
/// stem (audibly equivalent) is auto-resolved when the policy flag is on, never when it is off, and
/// a bounced merged stem that contradicts the chosen side turns the driver exit into 1 with a
/// resolvable <c>AcousticVerification</c> conflict.
/// </summary>
public sealed class DriverVerificationTests
{
    private const string AlsPath = "projects/project.als";
    private const double QuietDbfs = -14.0;
    private const double LoudDbfs = -6.0;

    [Fact]
    public void EquivalentSides_AutoResolveWithThePolicyFlagOn()
    {
        var fixture = new AlsMergeFixture();
        using var repo = new TempGitRepo();
        using var inputs = new TestDirectory();
        var ours = fixture.EditTrackVolume(fixture.Base, fixture.TrackA, 0.2);
        var theirs = fixture.EditTrackVolume(
            fixture.EditTrackName(fixture.Base, fixture.TrackA, "Their Track"),
            fixture.TrackA,
            0.3);
        WriteConfig(repo, autoResolve: true);
        repo.Write(AlsPath, ours);
        AddDrumsStem(repo, inputs, fixture, fixture.Base, "base", QuietDbfs);
        AddDrumsStem(repo, inputs, fixture, ours, "ours", QuietDbfs);
        AddDrumsStem(repo, inputs, fixture, theirs, "theirs", QuietDbfs);

        var exit = RunDriver(repo, inputs, fixture.Base, ours, theirs, out var stderr);

        Assert.Equal(0, exit);
        Assert.Contains("AutoResolved", stderr, StringComparison.Ordinal);
        var store = new MergeStateStore(repo.StateDirectory);
        var state = Assert.Single(store.List());
        Assert.Empty(state.Conflicts);
        Assert.Equal(MergeStateStatus.AutoResolved, state.Status);
        var auto = Assert.Single(state.AutoResolutions, entry => entry.RuleId == AudioEquivalenceRules.Equivalent);
        Assert.Equal(AutoResolutionOrigin.AcousticEquivalence, auto.Origin);
        Assert.NotEmpty(auto.EvidenceRefs);
        Assert.Equal(MergeConflictFactory.OptionOurs, auto.ChosenSource);
        Assert.Equal(VerificationVerdict.VerifiedWithWarnings, state.Verification!.Verdict);
        var graph = fixture.Lift(File.ReadAllBytes(repo.PathOf(AlsPath)));
        Assert.Equal(0.2, MergeHarness.NumberField(graph, fixture.TrackA, fixture.VolumeField), 9);
        Assert.Equal("Their Track", MergeHarness.TextField(graph, fixture.TrackA, "name"));
    }

    [Fact]
    public void WithoutThePolicyFlag_EquivalentSidesNeverAutoResolve()
    {
        var fixture = new AlsMergeFixture();
        using var repo = new TempGitRepo();
        using var inputs = new TestDirectory();
        var ours = fixture.EditTrackVolume(fixture.Base, fixture.TrackA, 0.2);
        var theirs = fixture.EditTrackVolume(fixture.Base, fixture.TrackA, 0.3);
        WriteConfig(repo, autoResolve: false);
        repo.Write(AlsPath, ours);
        AddDrumsStem(repo, inputs, fixture, fixture.Base, "base", QuietDbfs);
        AddDrumsStem(repo, inputs, fixture, ours, "ours", QuietDbfs);
        AddDrumsStem(repo, inputs, fixture, theirs, "theirs", QuietDbfs);

        var exit = RunDriver(repo, inputs, fixture.Base, ours, theirs, out _);

        Assert.Equal(1, exit);
        var store = new MergeStateStore(repo.StateDirectory);
        var state = Assert.Single(store.List());
        var conflict = Assert.Single(state.Conflicts);
        Assert.Equal(nameof(ConflictKind.FieldValue), conflict.Kind);
        Assert.Empty(state.AutoResolutions);
        Assert.Equal(VerificationVerdict.VerifiedWithWarnings, state.Verification!.Verdict);
        Assert.Contains(VerificationFindingCodes.ConflictInaudible, state.Verification.Notes, StringComparison.Ordinal);
    }

    [Fact]
    public void FailingVerification_AddsAnAcousticConflict_ThatAcceptMergedResolves()
    {
        var fixture = new AlsMergeFixture();
        using var repo = new TempGitRepo();
        using var inputs = new TestDirectory();
        var ours = fixture.EditTrackVolume(fixture.Base, fixture.TrackA, 0.2);
        var theirs = fixture.EditTrackVolume(
            fixture.EditTrackName(fixture.Base, fixture.TrackA, "Their Track"),
            fixture.TrackA,
            0.3);
        WriteConfig(repo, autoResolve: true);
        repo.Write(AlsPath, ours);
        AddDrumsStem(repo, inputs, fixture, fixture.Base, "base", QuietDbfs);
        AddDrumsStem(repo, inputs, fixture, ours, "ours", QuietDbfs);
        AddDrumsStem(repo, inputs, fixture, theirs, "theirs", QuietDbfs);

        // The driver emits the same bytes as this run, so the bounce can be stored for that revision.
        var config = ConfigLoader.Load(repo.Root, [], ConfigLoader.ProcessEnvironment()).Config;
        var probe = CreateOrchestrator(repo, config).Run(
            new MergeRunRequest(
                AlsPath,
                fixture.Base,
                ours,
                theirs,
                config,
                Decisions: null,
                Mode: MergeRunMode.Driver,
                StateDirectory: null,
                Vcs: VcsKinds.Git,
                VcsFile: AlsPath,
                AllowPluginProbe: false,
                RunVerification: true,
                Actor: "driver-verification-test"),
            CancellationToken.None);
        Assert.Equal(MergeExitKind.Clean, probe.ExitKind);
        AddDrumsStem(repo, inputs, fixture, probe.MergedBytes, "merged", LoudDbfs);

        var exit = RunDriver(repo, inputs, fixture.Base, ours, theirs, out _);

        Assert.Equal(1, exit);
        var store = new MergeStateStore(repo.StateDirectory);
        var state = Assert.Single(store.List());
        var conflict = Assert.Single(state.Conflicts);
        Assert.Equal(nameof(ConflictKind.AcousticVerification), conflict.Kind);
        Assert.Null(conflict.ResolutionOptionId);
        Assert.Equal(VerificationVerdict.Failed, state.Verification!.Verdict);
        var report = Path.Combine(repo.StateDirectory, state.Id.Value, "report.html");
        Assert.True(File.Exists(report));
        Assert.Contains("Acoustic scopes", File.ReadAllText(report), StringComparison.Ordinal);
        var strict = CliHarness.Run(["verify", "--repo", repo.Root, "--state", state.Id.Value, "--strict", "--json"]);
        Assert.Equal(1, strict.ExitCode);
        using (var document = CliHarness.ParseJsonObject(strict))
        {
            Assert.Equal("Failed", document.RootElement.GetProperty("verdict").GetString());
        }

        var resolver = new ResolverService(repo.Root, repo.StateDirectory, CreateOrchestrator(repo, config));
        resolver.Choose(state.Id, conflict.Id, MergeConflictFactory.OptionAcceptMerged, "tester");
        var apply = resolver.Apply(state.Id, "tester");

        Assert.True(apply.Applied, apply.ErrorMessage ?? apply.ExitKind?.ToString());
        Assert.Empty(apply.UndecidedConflictIds);
        Assert.Equal(VerificationVerdict.VerifiedWithWarnings, apply.Verdict);
        Assert.Equal(ContentHash.Of(probe.MergedBytes), apply.FinalMergedHash);
        Assert.Equal(probe.MergedBytes, File.ReadAllBytes(repo.PathOf(AlsPath)));
        var saved = store.Load(state.Id);
        Assert.True(saved.Applied);
        Assert.Equal(VerificationVerdict.VerifiedWithWarnings, saved.Verification!.Verdict);
        Assert.Contains(MergeConflictFactory.OptionAcceptMerged, saved.Verification.Notes, StringComparison.Ordinal);
    }

    private static MergeOrchestrator CreateOrchestrator(TempGitRepo repo, DawmergeConfig config)
    {
        return MergeOrchestrator.CreateDefault(
            PluginStateMergeService.CreateWithProbe(config.PluginProbe),
            new VerificationService(repo.Root, repo.StateDirectory));
    }

    [Fact]
    public void VerifyCommand_VerifiesAStateProducedByTheGitDriver_AndRegeneratesTheReport()
    {
        var fixture = new AlsMergeFixture();
        using var repo = new TempGitRepo();
        using var inputs = new TestDirectory();
        var ours = fixture.EditTrackVolume(fixture.Base, fixture.TrackA, 0.2);
        var theirs = fixture.EditTrackVolume(
            fixture.EditTrackName(fixture.Base, fixture.TrackA, "Their Track"),
            fixture.TrackA,
            0.3);
        WriteConfig(repo, autoResolve: false);
        repo.Write(AlsPath, ours);
        AddDrumsStem(repo, inputs, fixture, fixture.Base, "base", QuietDbfs);
        AddDrumsStem(repo, inputs, fixture, ours, "ours", LoudDbfs);
        AddDrumsStem(repo, inputs, fixture, theirs, "theirs", LoudDbfs);
        Assert.Equal(1, RunDriver(repo, inputs, fixture.Base, ours, theirs, out _));
        var store = new MergeStateStore(repo.StateDirectory);
        var state = Assert.Single(store.List());

        var result = CliHarness.Run(["verify", "--repo", repo.Root, "--state", state.Id.Value, "--json"]);

        Assert.Equal(0, result.ExitCode);
        using var document = CliHarness.ParseJsonObject(result);
        var data = document.RootElement;
        Assert.Equal("VerifiedWithWarnings", data.GetProperty("verdict").GetString());
        var scope = Assert.Single(data.GetProperty("scopes").EnumerateArray().ToArray());
        Assert.Equal(state.Conflicts[0].Id, scope.GetProperty("scopeId").GetString());
        Assert.Equal("stem:bounce", scope.GetProperty("source").GetString());
        Assert.True(scope.GetProperty("trusted").GetBoolean());
        var codes = scope.GetProperty("findings").EnumerateArray().Select(element => element.GetString()).ToArray();
        Assert.Contains(VerificationFindingCodes.ConflictAudible, codes);
        var reportPath = data.GetProperty("reportPath").GetString();
        Assert.NotNull(reportPath);
        Assert.True(File.Exists(reportPath));
        Assert.Contains("Acoustic scopes", File.ReadAllText(reportPath!), StringComparison.Ordinal);
        var reloaded = store.Load(state.Id);
        Assert.Equal(VerificationVerdict.VerifiedWithWarnings, reloaded.Verification!.Verdict);
    }

    private static void WriteConfig(TempGitRepo repo, bool autoResolve)
    {
        var json = "{\"driver\":{\"runVerification\":true},\"audio\":{\"autoResolveAudioEquivalent\":"
            + (autoResolve ? "true" : "false")
            + "}}";
        repo.WriteText(".dawmerge/config.json", json);
    }

    private static void AddDrumsStem(
        TempGitRepo repo,
        TestDirectory inputs,
        AlsMergeFixture fixture,
        byte[] revisionBytes,
        string name,
        double rmsDbfs)
    {
        _ = fixture;
        var wavPath = inputs.PathOf($"drums-{name}.wav");
        File.WriteAllBytes(wavPath, VerifyTestSupport.Wav(VerifyTestSupport.Signal(rmsDbfs, 2.0)));
        var stems = new StemsService(repo.Root, repo.StateDirectory);
        stems.AddStem(new AddStemRequest(
            AlsPath,
            wavPath,
            StemScope.Track,
            "Drums",
            Revision: ContentHash.Of(revisionBytes).ToString(),
            Renderer: "bounce"));
    }

    private static int RunDriver(
        TempGitRepo repo,
        TestDirectory inputs,
        byte[] baseBytes,
        byte[] oursBytes,
        byte[] theirsBytes,
        out string stderr)
    {
        var basePath = inputs.PathOf("base.bin");
        File.WriteAllBytes(basePath, baseBytes);
        var theirsPath = inputs.PathOf("theirs.bin");
        File.WriteAllBytes(theirsPath, theirsBytes);
        var oursPath = repo.Write(AlsPath, oursBytes);
        var writer = new StringWriter();
        var command = new GitDriverCommand();
        var exit = command.Run(
            repo.Root,
            new GitDriverArgs(basePath, oursPath, theirsPath, 7, AlsPath),
            writer,
            CancellationToken.None);
        stderr = writer.ToString();
        return exit;
    }
}