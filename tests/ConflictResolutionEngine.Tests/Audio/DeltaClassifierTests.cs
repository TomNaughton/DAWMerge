using ConflictResolutionEngine.Audio.Analysis;

namespace ConflictResolutionEngine.Tests.Audio;

public sealed class DeltaClassifierTests
{
    private static readonly DeltaThresholds Thresholds = DeltaThresholds.Default;

    [Fact]
    public void BitIdentical_WinsBeforeEveryOtherRule()
    {
        var verdict = Classify(new DeltaEvidence
        {
            IsBitIdentical = true,
            IsIncomparable = true,
            PolarityInverted = true,
            HasDropout = true,
            ClippingIntroduced = true,
            LoudnessDeltaLufs = 10.0,
        });

        Assert.Equal(DeltaClassification.BitIdentical, verdict.Classification);
        Assert.Equal("bit-identical", verdict.Reasons[0].Code);
    }

    [Fact]
    public void Incomparable_IsReportedBeforeAnyMeasurementRule()
    {
        var verdict = Classify(new DeltaEvidence { IsIncomparable = true, PolarityInverted = true, HasDropout = true });

        Assert.Equal(DeltaClassification.Incomparable, verdict.Classification);
        Assert.Equal("incomparable", verdict.Reasons[0].Code);
    }

    [Fact]
    public void PolarityInversion_IsMajor()
    {
        var verdict = Classify(Clean() with { PolarityInverted = true });

        Assert.Equal(DeltaClassification.Major, verdict.Classification);
        Assert.Contains(verdict.Reasons, reason => reason.Code == "phase-inverted");
    }

    [Fact]
    public void DropoutAndClipping_AreMajorWithOneReasonEach()
    {
        var verdict = Classify(Clean() with { HasDropout = true, ClippingIntroduced = true });

        Assert.Equal(DeltaClassification.Major, verdict.Classification);
        Assert.Contains(verdict.Reasons, reason => reason.Code == "dropout");
        Assert.Contains(verdict.Reasons, reason => reason.Code == "clipping-introduced");
    }

    [Theory]
    [InlineData(3.01, DeltaClassification.Major, "loudness-delta-major")]
    [InlineData(3.0, DeltaClassification.Audible, "loudness-delta-audible")]
    [InlineData(1.01, DeltaClassification.Audible, "loudness-delta-audible")]
    [InlineData(1.0, DeltaClassification.Subtle, "below-audible-thresholds")]
    [InlineData(0.11, DeltaClassification.Subtle, "below-audible-thresholds")]
    [InlineData(0.1, DeltaClassification.InaudiblyDifferent, "residual-below-floor")]
    public void LoudnessDelta_Boundaries(double delta, DeltaClassification expected, string code)
    {
        var verdict = Classify(Clean() with { LoudnessDeltaLufs = delta });

        Assert.Equal(expected, verdict.Classification);
        Assert.Equal(code, verdict.Reasons[0].Code);
    }

    [Theory]
    [InlineData(1.51, DeltaClassification.Audible, "band-delta-audible")]
    [InlineData(1.5, DeltaClassification.Subtle, "below-audible-thresholds")]
    [InlineData(0.11, DeltaClassification.Subtle, "below-audible-thresholds")]
    [InlineData(0.1, DeltaClassification.InaudiblyDifferent, "residual-below-floor")]
    public void BandDelta_Boundaries(double delta, DeltaClassification expected, string code)
    {
        var verdict = Classify(Clean() with { MaxActiveBandDeltaDb = delta });

        Assert.Equal(expected, verdict.Classification);
        Assert.Equal(code, verdict.Reasons[0].Code);
    }

    [Theory]
    [InlineData(-60.0, DeltaClassification.InaudiblyDifferent)]
    [InlineData(-59.9, DeltaClassification.Subtle)]
    [InlineData(double.NegativeInfinity, DeltaClassification.InaudiblyDifferent)]
    public void ResidualRms_Boundaries(double residualDbfs, DeltaClassification expected)
    {
        var verdict = Classify(Clean() with { ResidualRmsDbfs = residualDbfs });

        Assert.Equal(expected, verdict.Classification);
    }

    [Fact]
    public void Thresholds_AreTakenFromTheSuppliedSet()
    {
        var evidence = Clean() with { LoudnessDeltaLufs = 2.0 };
        var strict = Thresholds with { AudibleLoudnessDeltaLufs = 0.5 };

        Assert.Equal(DeltaClassification.Audible, Classify(evidence).Classification);
        Assert.Equal(DeltaClassification.Audible, Classify(evidence, strict).Classification);
        Assert.Equal(
            DeltaClassification.Major,
            Classify(evidence with { LoudnessDeltaLufs = 4.0 }, strict with { MajorLoudnessDeltaLufs = 3.5 }).Classification);
    }

    [Fact]
    public void Thresholds_FromAudioConfig_UsesTheNullTestFloor()
    {
        var thresholds = DeltaThresholds.FromAudioConfig(new ConflictResolutionEngine.Core.Config.AudioConfig
        {
            NullTestThresholdDb = -72.0,
        });

        Assert.Equal(-72.0, thresholds.InaudibleResidualRmsDbfs);
        Assert.Equal(Thresholds.AudibleLoudnessDeltaLufs, thresholds.AudibleLoudnessDeltaLufs);
    }

    private static DeltaEvidence Clean()
    {
        return new DeltaEvidence
        {
            ResidualRmsDbfs = double.NegativeInfinity,
            LoudnessDeltaLufs = 0.0,
            MaxActiveBandDeltaDb = 0.0,
        };
    }

    private static DeltaVerdict Classify(DeltaEvidence evidence, DeltaThresholds? thresholds = null)
    {
        return DeltaClassifier.Classify(evidence, thresholds ?? Thresholds);
    }
}