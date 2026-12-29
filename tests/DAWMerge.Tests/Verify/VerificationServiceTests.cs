using DAWMerge.Audio.Analysis;
using DAWMerge.Audio.Stems;
using DAWMerge.Core.Config;
using DAWMerge.Core.Conflicts;
using DAWMerge.Core.Merge;
using DAWMerge.Core.Model;
using DAWMerge.Core.State;
using DAWMerge.Engine;
using DAWMerge.Tests.Core;
using DAWMerge.Tests.PluginState;

namespace DAWMerge.Tests.Verify;

public sealed class VerificationServiceTests
{
    [Fact]
    public void LateScope_ExportsFromTheAlreadySlicedAudio()
    {
        using var fixture = new VerificationFixture();
        var conflict = fixture.Conflict with { AcousticScope = new AcousticScope([VerifyTestSupport.TrackA], 2.5, 3.5, true) };
        fixture.Stem(fixture.OursHash, VerifyTestSupport.Signal(-6, 4));
        var result = fixture.Verify(fixture.Request(result: VerifyTestSupport.Result(fixture.Graph, [conflict])));
        var scope = Assert.Single(result.Scopes);
        Assert.Equal(2.5, scope.Scope.StartSeconds);
        Assert.True(File.Exists(Path.Combine(fixture.StateDirectory, fixture.StateId.Value, "snippets", scope.Scope.ScopeId + "-ours.wav")));
    }

    [Fact]
    public void MissingSecondTrack_DoesNotYieldTrustedAudio()
    {
        using var fixture = new VerificationFixture();
        var conflict = fixture.Conflict with
        {
            AcousticScope = new AcousticScope([VerifyTestSupport.TrackA, VerifyTestSupport.TrackB], 0, 2, true),
        };
        fixture.Stem(fixture.OursHash, VerifyTestSupport.Signal(-6, 2));
        var result = fixture.Verify(fixture.Request(result: VerifyTestSupport.Result(fixture.Graph, [conflict])));
        Assert.False(Assert.Single(result.Scopes).Side(AudioSide.Ours)!.Trusted);
        Assert.Equal(VerificationVerdict.PendingNoAudio, result.Verdict);
    }

    [Fact]
    public void NoAudioAtAll_YieldsPendingNoAudio()
    {
        using var fixture = new VerificationFixture();

        var summary = fixture.Verify(fixture.Request(includeStems: false));

        Assert.Equal(VerificationVerdict.PendingNoAudio, summary.Verdict);
        var scope = Assert.Single(summary.Scopes);
        Assert.All(scope.Sides, side => Assert.False(side.Available));
        Assert.Null(scope.Source);
        Assert.Contains(summary.Findings, finding => finding.Code == VerificationFindingCodes.StemsMissing);
        Assert.Contains(summary.Findings, finding => finding.Code == VerificationFindingCodes.MergedStemMissing);
    }

    [Fact]
    public void PreviewFallback_IsNeverTrusted()
    {
        using var fixture = new VerificationFixture();
        File.WriteAllBytes(
            Path.Combine(fixture.RepoRoot, "kick.wav"),
            VerifyTestSupport.Wav(VerifyTestSupport.Signal(-14.0, 2.0)));
        var clip = new TimelineClip(
            VerifyTestSupport.ClipA,
            "Kick",
            TimelineContentKind.Audio,
            0.0,
            2.0,
            IsPreviewSupported: true,
            TrackId: VerifyTestSupport.TrackA,
            SourceFile: "kick.wav");
        var timeline = VerifyTestSupport.Timeline(
            4.0,
            VerifyTestSupport.TimelineTrack(VerifyTestSupport.TrackA, "Drums", clip),
            VerifyTestSupport.TimelineTrack(VerifyTestSupport.TrackB, "Bass"));
        fixture.Stem(fixture.BaseHash, VerifyTestSupport.Signal(-14.0, 2.0));
        fixture.Stem(fixture.OursHash, VerifyTestSupport.Signal(-6.0, 2.0));

        var summary = fixture.Verify(fixture.Request(
            config: VerificationFixture.Config(VerificationFixture.PreviewConfig()),
            timelines: new VerificationTimelines(timeline, timeline, timeline, timeline)));

        var scope = Assert.Single(summary.Scopes);
        var theirs = scope.Side(AudioSide.Theirs)!;
        Assert.True(theirs.Available);
        Assert.False(theirs.Trusted);
        Assert.Equal(VerificationService.SourcePreview, theirs.Source);
        Assert.True(scope.Side(AudioSide.Base)!.Trusted);
        Assert.Equal("stem:bounce", scope.Side(AudioSide.Base)!.Source);
        Assert.False(scope.Trusted);
        Assert.Equal(VerificationVerdict.VerifiedWithWarnings, summary.Verdict);
        Assert.Contains(
            summary.Findings,
            finding => finding.Code == VerificationFindingCodes.StemsStale
                && string.Equals(finding.Side, "theirs", StringComparison.Ordinal));
    }

    [Fact]
    public void AggregateVerdict_CoversEveryVerdictPath()
    {
        var trustedScope = Scope(trusted: true);
        var untrustedScope = Scope(trusted: false);
        var noAudioScope = Scope(trusted: false, available: false);

        Assert.Equal(
            VerificationVerdict.Failed,
            VerificationService.AggregateVerdict(
                [trustedScope],
                [new VerificationFinding(VerificationFindingCodes.CollateralChange, "bad", VerificationSeverity.Failure)]));
        Assert.Equal(
            VerificationVerdict.PendingNoAudio,
            VerificationService.AggregateVerdict([noAudioScope], [Warning()]));
        Assert.Equal(
            VerificationVerdict.VerifiedWithWarnings,
            VerificationService.AggregateVerdict([trustedScope], [Warning()]));
        Assert.Equal(
            VerificationVerdict.VerifiedWithWarnings,
            VerificationService.AggregateVerdict([untrustedScope], []));
        Assert.Equal(
            VerificationVerdict.Verified,
            VerificationService.AggregateVerdict([trustedScope], [Info()]));
    }

    [Fact]
    public void Verify_WritesTheReportWithTheAcousticSection_AndStoresTheVerdictOnTheState()
    {
        using var fixture = new VerificationFixture();
        var baseAudio = VerifyTestSupport.Signal(-14.0, 2.0);
        var oursAudio = VerifyTestSupport.Signal(-6.0, 2.0);
        fixture.Stem(fixture.BaseHash, baseAudio);
        fixture.Stem(fixture.OursHash, oursAudio);
        fixture.Stem(fixture.TheirsHash, baseAudio);
        fixture.MergedStem(oursAudio);

        var summary = fixture.Verify(fixture.Request());

        Assert.Equal(VerificationVerdict.Verified, summary.Verdict);
        Assert.NotNull(summary.ReportPath);
        Assert.True(File.Exists(summary.ReportPath));
        var html = File.ReadAllText(summary.ReportPath!);
        Assert.Contains("<h2>Acoustic scopes</h2>", html, StringComparison.Ordinal);
        Assert.Contains($"<h3>Scope {fixture.Conflict.Id}</h3>", html, StringComparison.Ordinal);
        Assert.Contains("Verdict: <strong>Verified</strong>", html, StringComparison.Ordinal);
        Assert.Contains("data:audio/wav;base64,", html, StringComparison.Ordinal);
        Assert.Contains("Content-Security-Policy", html, StringComparison.Ordinal);
        Assert.DoesNotContain("http://", html, StringComparison.Ordinal);
        Assert.DoesNotContain("https://", html, StringComparison.Ordinal);

        var stored = new MergeStateStore(fixture.StateDirectory).Load(fixture.StateId);
        Assert.NotNull(stored.Verification);
        Assert.Equal(VerificationVerdict.Verified, stored.Verification!.Verdict);
        Assert.NotNull(stored.Verification.MaxDifferenceDb);
        var snippets = Directory.GetFiles(Path.Combine(fixture.StateDirectory, fixture.StateId.Value, "snippets"), "*.wav");
        Assert.Contains(snippets, file => file.EndsWith(fixture.Conflict.Id + "-ours.wav", StringComparison.Ordinal));
    }

    [Fact]
    public void PluginRender_IsATrustedDeviceScopedSource_WhenOptedIn()
    {
        using var environment = new ClapProbeTestEnvironment();
        using var directory = new TestDirectory();
        var deviceId = new EntityId(EntityKind.Device, "device:1");
        var stateBytes = ClapTestPluginState.Create(gain: 0.5);
        var blob = new BlobFieldValue(
            ContentHash.Of(stateBytes),
            stateBytes.LongLength,
            "base64",
            "plugin-state",
            Convert.ToBase64String(stateBytes),
            stateBytes);
        var graph = new ProjectGraphBuilder("test.format", "1", 1)
            .AddEntity(
                VerifyTestSupport.SessionId,
                EntityKind.Session,
                name: "Session",
                nativeDigest: ContentHash.OfString("session"))
            .AddEntity(
                VerifyTestSupport.TrackA,
                EntityKind.Track,
                VerifyTestSupport.SessionId,
                "Drums",
                nativeDigest: ContentHash.OfString("t1"))
            .AddChild(VerifyTestSupport.SessionId, VerifyTestSupport.TrackA)
            .AddEntity(deviceId, EntityKind.Device, VerifyTestSupport.TrackA, "Test Plugin", nativeDigest: ContentHash.OfString("device"))
            .AddChild(VerifyTestSupport.TrackA, deviceId)
            .SetField(deviceId, "plugin.format", new TextFieldValue("clap"))
            .SetField(deviceId, "plugin.id", new TextFieldValue("CLAP: Clap Test Plugin|" + environment.PluginPath))
            .SetField(deviceId, "state", blob)
            .Build();
        var conflict = MergeConflictFactory.CreateFieldConflict(
            deviceId,
            "Session:s/Track:t1/Device:device:1",
            "state",
            blob,
            blob,
            blob,
            ConflictKind.PluginOpaqueState,
            new AcousticScope([VerifyTestSupport.TrackA], 0.0, 2.0, RequiresAudibleCheck: true));
        var timeline = VerifyTestSupport.Timeline(4.0);
        var config = DawmergeConfig.Default with
        {
            Audio = new AudioConfig
            {
                Mode = AudioModes.Stems,
                ScopePaddingSeconds = 0.0,
                GenerateSnippets = false,
                PluginRender = true,
                PluginRenderSeconds = 0.5,
            },
            PluginProbe = environment.Config,
        };
        var baseBytes = "base"u8.ToArray();
        var oursBytes = "ours"u8.ToArray();
        var theirsBytes = "theirs"u8.ToArray();
        var request = new VerifyRequest(
            StateId.Compute(VerifyTestSupport.ProjectPath, ContentHash.Of(baseBytes), ContentHash.Of(oursBytes), ContentHash.Of(theirsBytes)),
            State: null,
            VerifyTestSupport.Result(graph, [conflict]),
            baseBytes,
            oursBytes,
            theirsBytes,
            "merged"u8.ToArray(),
            VerifyTestSupport.ProjectPath,
            config,
            Stems: StemManifest.Empty,
            Timelines: new VerificationTimelines(timeline, timeline, timeline, timeline),
            SaveState: false,
            WriteReport: false);
        var service = new VerificationService(
            directory.Root,
            Path.Combine(directory.Root, ".dawmerge", "state"),
            probeClient: environment.Client,
            pluginCatalog: environment.Catalog);

        var summary = service.Verify(request, CancellationToken.None);

        var scope = Assert.Single(summary.Scopes);
        foreach (var side in new[] { AudioSide.Base, AudioSide.Ours, AudioSide.Theirs })
        {
            var audio = scope.Side(side)!;
            Assert.True(audio.Available, $"{side} should render through the plugin.");
            Assert.True(audio.Trusted);
            Assert.Equal(VerificationService.SourcePluginRender, audio.Source);
            Assert.Equal(24000, audio.Buffer!.FrameCount);
        }

        Assert.Equal(3, environment.Client.Invocations);
        Assert.Contains(summary.Findings, finding => finding.Code == VerificationFindingCodes.ConflictInaudible);
        Assert.Equal(VerificationVerdict.VerifiedWithWarnings, summary.Verdict);
    }

    private static VerificationFinding Warning()
    {
        return new VerificationFinding(VerificationFindingCodes.MergedStemMissing, "missing", VerificationSeverity.Warning);
    }

    private static VerificationFinding Info()
    {
        return new VerificationFinding(VerificationFindingCodes.OneSidedAudible, "audible", VerificationSeverity.Info);
    }

    private static ScopeVerificationResult Scope(bool trusted, bool available = true)
    {
        var scope = new VerificationScope(
            "C-test",
            "C-test",
            VerificationScopeKind.Conflict,
            [VerifyTestSupport.TrackA],
            "Drums",
            0.0,
            2.0);
        var sides = new List<SideAudio>();
        foreach (var side in new[] { AudioSide.Base, AudioSide.Ours, AudioSide.Theirs })
        {
            sides.Add(available
                ? new SideAudio(side, VerifyTestSupport.Signal(-14.0, 0.1), trusted, trusted ? "stem:bounce" : VerificationService.SourcePreview)
                : SideAudio.Missing(side));
        }

        return new ScopeVerificationResult
        {
            Scope = scope,
            Sides = sides,
            Trusted = trusted && available,
            Classification = DeltaClassification.InaudiblyDifferent,
        };
    }
}
