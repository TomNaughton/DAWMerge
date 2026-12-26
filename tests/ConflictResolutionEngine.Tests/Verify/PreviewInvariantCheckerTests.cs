using ConflictResolutionEngine.Audio.Render;
using ConflictResolutionEngine.Core.Abstractions;
using ConflictResolutionEngine.Core.Config;
using ConflictResolutionEngine.Core.Merge;
using ConflictResolutionEngine.Core.Model;
using ConflictResolutionEngine.Engine;
using ConflictResolutionEngine.Tests.Core;

namespace ConflictResolutionEngine.Tests.Verify;

public sealed class PreviewInvariantCheckerTests
{
    [Fact]
    public void CleanMerge_PassesWithoutFindings()
    {
        using var fixture = new PreviewFixture();

        var findings = PreviewInvariantChecker.Check(fixture.Request());

        Assert.Empty(findings);
    }

    [Fact]
    public void DuplicatedClipInTheMergedPlan_YieldsCollateralChange()
    {
        using var fixture = new PreviewFixture();
        var merged = PreviewFixture.MergedWith(duplicateAddedClip: true);

        var findings = PreviewInvariantChecker.Check(fixture.Request(merged: merged));

        Assert.Contains(findings, finding => finding.Code == VerificationFindingCodes.CollateralChange);
        Assert.Contains(findings, finding => finding.Message.Contains("duplicate", StringComparison.Ordinal));
        Assert.All(findings, finding => Assert.Equal(VerificationSeverity.Warning, finding.Severity));
    }

    [Fact]
    public void WrongGainOnTheAddedDonorClip_YieldsCollateralChange()
    {
        using var fixture = new PreviewFixture();

        var findings = PreviewInvariantChecker.Check(fixture.Request(addedGain: 0.25));

        Assert.Contains(findings, finding => finding.Code == VerificationFindingCodes.CollateralChange);
        Assert.Contains(findings, finding => finding.Message.Contains("donor preview", StringComparison.Ordinal));
    }

    [Fact]
    public void UntouchedTrackRenderingDifferently_YieldsCollateralChange()
    {
        using var fixture = new PreviewFixture();

        var findings = PreviewInvariantChecker.Check(fixture.Request(untouchedGain: 0.5));

        Assert.Contains(findings, finding => finding.Code == VerificationFindingCodes.CollateralChange);
        Assert.Contains(findings, finding => finding.Message.Contains("Untouched track", StringComparison.Ordinal));
    }

    [Fact]
    public void PreviewDisabled_ReturnsNoFindings()
    {
        using var fixture = new PreviewFixture();

        var findings = PreviewInvariantChecker.Check(fixture.Request(config: AudioConfig.Default));

        Assert.Empty(findings);
    }

    [Fact]
    public void UnsupportedTimeline_YieldsPreviewUnsupportedWarning()
    {
        using var fixture = new PreviewFixture();
        var unsupported = PreviewFixture.MergedProjection with { PreviewUnsupportedReason = "format has no timeline" };

        var findings = PreviewInvariantChecker.Check(fixture.Request(merged: unsupported));

        var finding = Assert.Single(findings);
        Assert.Equal(VerificationFindingCodes.PreviewUnsupported, finding.Code);
    }

    /// <summary>
    /// Two-track fixture: track A carries an existing clip plus a clip added from theirs at 2 s;
    /// track B is untouched. Every clip plays the same 1 s 1 kHz sine WAV.
    /// </summary>
    private sealed class PreviewFixture : IDisposable
    {
        private static readonly EntityId ClipOurs = new(EntityKind.Clip, "clip:ours");
        private static readonly EntityId ClipUntouched = new(EntityKind.Clip, "clip:untouched");
        private static readonly EntityId ClipAdded = new(EntityKind.Clip, "clip:added");

        private static readonly AudioConfig PreviewConfig = new()
        {
            Mode = AudioModes.StemsAndPreview,
            EnablePreviewInvariants = true,
        };

        private readonly TestDirectory _directory = new();
        private readonly IMediaResolver _media;

        public PreviewFixture()
        {
            var wav = VerifyTestSupport.Wav(VerifyTestSupport.Sine(-12.0, 1.0));
            File.WriteAllBytes(_directory.PathOf("kick.wav"), wav);
            _media = new FileMediaResolver(_directory.Root, _directory.Root);
            Theirs = VerifyTestSupport.Timeline(
                3.0,
                VerifyTestSupport.TimelineTrack(VerifyTestSupport.TrackA, "Drums", Clip(ClipAdded, 0.0, 1.0, 1.0)));
            Ours = VerifyTestSupport.Timeline(
                3.0,
                VerifyTestSupport.TimelineTrack(VerifyTestSupport.TrackA, "Drums", Clip(ClipOurs, 0.0, 1.0, 1.0)),
                VerifyTestSupport.TimelineTrack(VerifyTestSupport.TrackB, "Bass", Clip(ClipUntouched, 0.0, 1.0, 1.0)));
            Graph = BuildGraph();
        }

        public TimelineProjection Ours { get; }

        public TimelineProjection Theirs { get; }

        public static TimelineProjection MergedProjection => VerifyTestSupport.Timeline(
            3.0,
            VerifyTestSupport.TimelineTrack(
                VerifyTestSupport.TrackA,
                "Drums",
                Clip(ClipOurs, 0.0, 1.0, 1.0),
                Clip(ClipAdded, 2.0, 1.0, 1.0)),
            VerifyTestSupport.TimelineTrack(VerifyTestSupport.TrackB, "Bass", Clip(ClipUntouched, 0.0, 1.0, 1.0)));

        public ProjectGraph Graph { get; }

        public static TimelineProjection MergedWith(bool duplicateAddedClip)
        {
            TimelineClip[] clips = duplicateAddedClip
                ?
                [
                    Clip(ClipOurs, 0.0, 1.0, 1.0),
                    Clip(ClipAdded, 2.0, 1.0, 1.0),
                    Clip(ClipAdded, 2.0, 1.0, 1.0),
                ]
                : [Clip(ClipOurs, 0.0, 1.0, 1.0), Clip(ClipAdded, 2.0, 1.0, 1.0)];
            return VerifyTestSupport.Timeline(
                3.0,
                VerifyTestSupport.TimelineTrack(VerifyTestSupport.TrackA, "Drums", clips),
                VerifyTestSupport.TimelineTrack(VerifyTestSupport.TrackB, "Bass", Clip(ClipUntouched, 0.0, 1.0, 1.0)));
        }

        public PreviewInvariantRequest Request(
            TimelineProjection? merged = null,
            double addedGain = 1.0,
            double untouchedGain = 1.0,
            AudioConfig? config = null)
        {
            var mergedProjection = merged ?? VerifyTestSupport.Timeline(
                3.0,
                VerifyTestSupport.TimelineTrack(
                    VerifyTestSupport.TrackA,
                    "Drums",
                    Clip(ClipOurs, 0.0, 1.0, 1.0),
                    Clip(ClipAdded, 2.0, 1.0, addedGain)),
                VerifyTestSupport.TimelineTrack(
                    VerifyTestSupport.TrackB,
                    "Bass",
                    Clip(ClipUntouched, 0.0, 1.0, untouchedGain)));
            var snapshot = EntitySnapshot.Capture(Graph, ClipAdded);
            MergeOperation[] operations =
            [
                new AddEntityOperation(ClipAdded, VerifyTestSupport.TrackA, 1, snapshot, DonorSide.Theirs),
            ];
            var result = VerifyTestSupport.Result(Graph, operations: operations);
            return new PreviewInvariantRequest(
                result,
                Ours,
                mergedProjection,
                Theirs,
                _media,
                _media,
                config ?? PreviewConfig);
        }

        public void Dispose()
        {
            _directory.Dispose();
        }

        private static TimelineClip Clip(EntityId id, double start, double length, double gain)
        {
            return new TimelineClip(
                id,
                id.ToString(),
                TimelineContentKind.Audio,
                start,
                length,
                IsPreviewSupported: true,
                TrackId: null,
                SourceFile: "kick.wav",
                Gain: gain);
        }

        private static ProjectGraph BuildGraph()
        {
            return new ProjectGraphBuilder("test.format", "1", 1)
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
                .AddEntity(
                    VerifyTestSupport.TrackB,
                    EntityKind.Track,
                    VerifyTestSupport.SessionId,
                    "Bass",
                    nativeDigest: ContentHash.OfString("t2"))
                .AddChild(VerifyTestSupport.SessionId, VerifyTestSupport.TrackB)
                .AddEntity(
                    ClipAdded,
                    EntityKind.Clip,
                    VerifyTestSupport.TrackA,
                    "Added",
                    nativeDigest: ContentHash.OfString("added"))
                .AddChild(VerifyTestSupport.TrackA, ClipAdded)
                .Build();
        }
    }
}