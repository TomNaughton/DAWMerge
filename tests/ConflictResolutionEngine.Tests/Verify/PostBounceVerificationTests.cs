using ConflictResolutionEngine.Audio.Analysis;
using ConflictResolutionEngine.Audio.Wav;
using ConflictResolutionEngine.Core.Conflicts;
using ConflictResolutionEngine.Core.Merge;
using ConflictResolutionEngine.Core.State;
using ConflictResolutionEngine.Engine;

namespace ConflictResolutionEngine.Tests.Verify;

public sealed class PostBounceVerificationTests
{
    private const int FrameRate = 48000;

    [Fact]
    public void MergedStemMatchingTheChosenSide_Verifies()
    {
        using var fixture = new VerificationFixture();
        var baseAudio = VerifyTestSupport.Signal(-14.0, 2.0);
        var oursAudio = VerifyTestSupport.Signal(-6.0, 2.0);
        fixture.Stem(fixture.BaseHash, baseAudio);
        fixture.Stem(fixture.OursHash, oursAudio);
        fixture.Stem(fixture.TheirsHash, baseAudio);
        fixture.MergedStem(oursAudio);

        var summary = fixture.Verify(fixture.Request());

        Assert.True(
            summary.Verdict == VerificationVerdict.Verified,
            "Findings: " + string.Join(" | ", summary.Findings.Select(finding => finding.Code + ": " + finding.Message)));
        var scope = Assert.Single(summary.Scopes);
        Assert.Equal("ours", scope.ExpectedSource);
        Assert.NotNull(scope.MergedVsExpected);
        Assert.True(AudioEquivalencePolicy.IsInaudible(scope.MergedVsExpected!.Classification), $"expected an inaudible match but got {scope.MergedVsExpected.Classification}");
        Assert.True(scope.Trusted);
        Assert.Equal("stem:bounce", scope.Side(AudioSide.Ours)!.Source);
        Assert.Equal("stem:merged-bounce", scope.Side(AudioSide.Merged)!.Source);
    }

    [Fact]
    public void MergedStemOfTheWrongChosenSide_Fails()
    {
        using var fixture = new VerificationFixture();
        var baseAudio = VerifyTestSupport.Signal(-14.0, 2.0);
        var oursAudio = VerifyTestSupport.Signal(-6.0, 2.0);
        var theirsAudio = VerifyTestSupport.Signal(-10.0, 2.0);
        var conflict = fixture.Conflict.Resolve(
            new ConflictResolution(MergeConflictFactory.OptionOurs, ResolutionAction.TakeOurs, "tester", VerifyTestSupport.RenderedAt));
        var result = VerifyTestSupport.Result(fixture.Graph, [conflict]);
        fixture.Stem(fixture.BaseHash, baseAudio);
        fixture.Stem(fixture.OursHash, oursAudio);
        fixture.Stem(fixture.TheirsHash, theirsAudio);
        fixture.MergedStem(theirsAudio);

        var summary = fixture.Verify(fixture.Request(result: result, state: fixture.State(conflict)));

        Assert.Equal(VerificationVerdict.Failed, summary.Verdict);
        var failure = Assert.Single(
            summary.Findings,
            finding => finding.Code == VerificationFindingCodes.MergedDiffersFromChosenSide);
        Assert.Equal(VerificationSeverity.Failure, failure.Severity);
        var scope = Assert.Single(summary.Scopes);
        Assert.Equal("ours", scope.ExpectedSource);
        Assert.Contains(scope.Findings, code => code == VerificationFindingCodes.MergedDiffersFromChosenSide);
    }

    [Fact]
    public void CollateralChangeOutsideEveryScopeWindow_Fails()
    {
        using var fixture = new VerificationFixture();
        var oursFull = VerifyTestSupport.Signal(-14.0, 4.0);
        var loudTail = VerifyTestSupport.Signal(-6.0, 2.0);
        var mergedSamples = new float[4 * FrameRate];
        Array.Copy(oursFull.Interleaved, 0, mergedSamples, 0, 2 * FrameRate);
        Array.Copy(loudTail.Interleaved, 0, mergedSamples, 2 * FrameRate, 2 * FrameRate);
        var mergedFull = new AudioBuffer(FrameRate, 1, mergedSamples, 4 * FrameRate);
        fixture.Stem(fixture.BaseHash, oursFull);
        fixture.Stem(fixture.OursHash, oursFull);
        fixture.Stem(fixture.TheirsHash, oursFull);
        fixture.MergedStem(mergedFull);

        var summary = fixture.Verify(fixture.Request());

        Assert.Equal(VerificationVerdict.Failed, summary.Verdict);
        Assert.Contains(
            summary.Findings,
            finding => finding.Code == VerificationFindingCodes.CollateralChange
                && finding.Severity == VerificationSeverity.Failure);
        var scope = Assert.Single(summary.Scopes);
        Assert.True(AudioEquivalencePolicy.IsInaudible(scope.MergedVsExpected!.Classification), $"expected an inaudible match but got {scope.MergedVsExpected.Classification}");
    }

    [Fact]
    public void ConflictResolvedToTheirs_ComparesTheMergedStemAgainstTheirs()
    {
        using var fixture = new VerificationFixture();
        var baseAudio = VerifyTestSupport.Signal(-14.0, 2.0);
        var loudAudio = VerifyTestSupport.Signal(-6.0, 2.0);
        var conflict = fixture.Conflict.Resolve(
            new ConflictResolution("theirs", ResolutionAction.TakeTheirs, "tester", VerifyTestSupport.RenderedAt));
        var result = VerifyTestSupport.Result(fixture.Graph, [conflict]);
        fixture.Stem(fixture.BaseHash, baseAudio);
        fixture.Stem(fixture.OursHash, baseAudio);
        fixture.Stem(fixture.TheirsHash, loudAudio);
        fixture.MergedStem(loudAudio);

        var summary = fixture.Verify(fixture.Request(result: result, state: fixture.State(conflict)));

        Assert.True(summary.Verdict == VerificationVerdict.Verified, "Findings: " + string.Join(" | ", summary.Findings.Select(finding => finding.Code + ": " + finding.Message)));
        var scope = Assert.Single(summary.Scopes);
        Assert.Equal("theirs", scope.ExpectedSource);
        Assert.True(AudioEquivalencePolicy.IsInaudible(scope.MergedVsExpected!.Classification), $"expected an inaudible match but got {scope.MergedVsExpected.Classification}");
    }

    [Fact]
    public void MissingMergedStem_IsAWarningNotAFailure()
    {
        using var fixture = new VerificationFixture();
        var baseAudio = VerifyTestSupport.Signal(-14.0, 2.0);
        var oursAudio = VerifyTestSupport.Signal(-6.0, 2.0);
        fixture.Stem(fixture.BaseHash, baseAudio);
        fixture.Stem(fixture.OursHash, oursAudio);
        fixture.Stem(fixture.TheirsHash, baseAudio);

        var summary = fixture.Verify(fixture.Request());

        Assert.Equal(VerificationVerdict.VerifiedWithWarnings, summary.Verdict);
        Assert.Contains(
            summary.Findings,
            finding => finding.Code == VerificationFindingCodes.MergedStemMissing
                && finding.Severity == VerificationSeverity.Warning);
        var scope = Assert.Single(summary.Scopes);
        Assert.False(scope.Side(AudioSide.Merged)!.Available);
    }
}