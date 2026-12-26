using ConflictResolutionEngine.Audio.Analysis;
using ConflictResolutionEngine.Audio.Wav;
using ConflictResolutionEngine.Tests.Fixtures;

namespace ConflictResolutionEngine.Tests.Audio;

public sealed class AcousticDeltaAnalyzerTests
{
    [Fact]
    public void Analyze_BitIdenticalPayloads_ShortCircuitsToBitIdentical()
    {
        var bytes = WriteWav(TestSignals.WhiteNoise(-14.0, 0.5));
        var reference = WavReader.ReadAll(new MemoryStream(bytes));
        var candidate = WavReader.ReadAll(new MemoryStream(bytes));

        var analysis = AcousticDeltaAnalyzer.Analyze(reference, candidate);

        Assert.Equal(DeltaClassification.BitIdentical, analysis.Classification);
        Assert.Equal(["bit-identical"], analysis.Reasons.Select(static reason => reason.Code));
        Assert.True(analysis.NullTest.IsBitIdentical);
    }

    [Fact]
    public void Analyze_IdenticalSamples_CancelToInaudible()
    {
        var reference = TestSignals.Sine(997.0, -20.0, 1.0);
        var candidate = TestSignals.Sine(997.0, -20.0, 1.0);

        var analysis = AcousticDeltaAnalyzer.Analyze(reference, candidate);

        Assert.Equal(DeltaClassification.InaudiblyDifferent, analysis.Classification);
        Assert.Contains(analysis.Reasons, reason => reason.Code == "residual-below-floor");
        Assert.Contains(analysis.Reasons, reason => reason.Code == "residual");
        Assert.Contains(analysis.Reasons, reason => reason.Code == "loudness");
        Assert.Equal(double.NegativeInfinity, analysis.NullTest.ResidualRmsDbfs);
    }

    [Theory]
    [InlineData(2.0, DeltaClassification.Audible, "loudness-delta-audible")]
    [InlineData(4.0, DeltaClassification.Major, "loudness-delta-major")]
    public void Analyze_GainedSine_ReportsLoudnessClassification(double gainDb, DeltaClassification expected, string code)
    {
        var reference = TestSignals.Sine(997.0, -20.0, 1.0);
        var candidate = TestSignals.Gain(reference, gainDb);

        var analysis = AcousticDeltaAnalyzer.Analyze(reference, candidate);

        Assert.Equal(expected, analysis.Classification);
        Assert.Contains(analysis.Reasons, reason => reason.Code == code);
        Assert.InRange(analysis.LoudnessDeltaLufs, gainDb - 0.2, gainDb + 0.2);
        Assert.True(analysis.NullTest.ResidualRmsDbfs < -80.0);
    }

    [Fact]
    public void Analyze_DelayedNoiseCopy_IsInaudiblyDifferent()
    {
        var reference = TestSignals.WhiteNoise(-14.0, 0.5);
        var candidate = TestSignals.Delay(reference, 128);

        var analysis = AcousticDeltaAnalyzer.Analyze(reference, candidate);

        Assert.Equal(128, analysis.NullTest.LagFrames);
        Assert.Equal(DeltaClassification.InaudiblyDifferent, analysis.Classification);
    }

    [Fact]
    public void Analyze_InvertedNoiseCopy_IsMajorPhaseInverted()
    {
        var reference = TestSignals.WhiteNoise(-14.0, 0.5);
        var candidate = TestSignals.Invert(reference);

        var analysis = AcousticDeltaAnalyzer.Analyze(reference, candidate);

        Assert.Equal(DeltaClassification.Major, analysis.Classification);
        Assert.Contains(analysis.Reasons, reason => reason.Code == "phase-inverted");
    }

    [Fact]
    public void Analyze_LowPassedNoise_ShowsBandDropsAndIsAudible()
    {
        var reference = TestSignals.WhiteNoise(-14.0, 0.5);
        var candidate = TestSignals.LowPass(reference, cutoffHz: 2200.0, taps: 513);

        var analysis = AcousticDeltaAnalyzer.Analyze(reference, candidate);

        Assert.True(analysis.Classification is DeltaClassification.Audible or DeltaClassification.Major);
        Assert.NotNull(analysis.Spectrum);
        var air = analysis.Spectrum!.Bands.Single(band => band.Name == "Air");
        Assert.True(air.DeltaDb < -10.0, $"Air {air.DeltaDb}");
        Assert.Contains(analysis.Reasons, reason => reason.Code == "band-delta");
    }

    [Fact]
    public void Analyze_DropoutInNoise_IsMajorDropout()
    {
        var reference = TestSignals.WhiteNoise(-14.0, 1.0);
        var samples = (float[])reference.Interleaved.Clone();
        Array.Clear(samples, 14400, 4800);
        var candidate = TestSignals.FromSamples(samples);

        var analysis = AcousticDeltaAnalyzer.Analyze(reference, candidate);

        Assert.Equal(DeltaClassification.Major, analysis.Classification);
        Assert.Contains(analysis.Reasons, reason => reason.Code == "dropout");
        Assert.Single(analysis.Dropouts);
    }

    [Fact]
    public void Analyze_ChirpWithDifferentEndFrequency_IsAudibleOrMajor()
    {
        var reference = TestSignals.Chirp(200.0, 2000.0, -18.0, 0.5);
        var candidate = TestSignals.Chirp(200.0, 8000.0, -18.0, 0.5);

        var analysis = AcousticDeltaAnalyzer.Analyze(reference, candidate);

        Assert.True(analysis.Classification is DeltaClassification.Audible or DeltaClassification.Major);
        Assert.True(analysis.Spectrum!.CentroidShiftHz > 1000.0);
    }

    [Fact]
    public void Analyze_MismatchedLayouts_AreIncomparableAndNeverThrow()
    {
        var reference = TestSignals.WhiteNoise(-14.0, 0.5, channels: 1);
        var candidate = TestSignals.WhiteNoise(-14.0, 0.5, channels: 2);

        var analysis = AcousticDeltaAnalyzer.Analyze(reference, candidate);

        Assert.Equal(DeltaClassification.Incomparable, analysis.Classification);
        Assert.True(analysis.NullTest.IsIncomparable);
        Assert.Null(analysis.Spectrum);
        Assert.Null(analysis.Clipping);
        Assert.Contains(analysis.Reasons, reason => reason.Code == "measurement-skipped");
    }

    [Fact]
    public void Analyze_MismatchedLengths_AreIncomparableUnlessPaddingIsRequested()
    {
        var reference = TestSignals.WhiteNoise(-14.0, 0.5);
        var candidate = reference.Slice(0, reference.FrameCount - 4800);

        var strict = AcousticDeltaAnalyzer.Analyze(reference, candidate);
        var padded = AcousticDeltaAnalyzer.Analyze(reference, candidate, new AcousticDeltaOptions { PadShorter = true });

        Assert.Equal(DeltaClassification.Incomparable, strict.Classification);
        Assert.NotEqual(DeltaClassification.Incomparable, padded.Classification);
    }

    [Fact]
    public void Analyze_ThresholdsComeFromTheOptions()
    {
        var reference = TestSignals.Sine(997.0, -20.0, 1.0);
        var candidate = TestSignals.Gain(reference, 0.5);

        var lenient = AcousticDeltaAnalyzer.Analyze(
            reference,
            candidate,
            new AcousticDeltaOptions
            {
                Thresholds = DeltaThresholds.Default with { AudibleLoudnessDeltaLufs = 0.25, MajorLoudnessDeltaLufs = 5.0 },
            });

        Assert.Equal(DeltaClassification.Audible, lenient.Classification);
        Assert.Contains(lenient.Reasons, reason => reason.Code == "loudness-delta-audible");
    }

    private static byte[] WriteWav(AudioBuffer buffer)
    {
        using var stream = new MemoryStream();
        WavWriter.Write(stream, buffer, WavSampleFormat.Float32);
        return stream.ToArray();
    }
}
