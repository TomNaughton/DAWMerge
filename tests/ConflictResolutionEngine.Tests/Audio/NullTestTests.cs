using ConflictResolutionEngine.Audio.Analysis;
using ConflictResolutionEngine.Audio.Wav;
using ConflictResolutionEngine.Tests.Fixtures;

namespace ConflictResolutionEngine.Tests.Audio;

public sealed class NullTestTests
{
    [Fact]
    public void IdenticalPayloads_AreBitIdentical()
    {
        var buffer = TestSignals.WhiteNoise(-12.0, 0.25);
        var bytes = WriteWav(buffer);
        var first = WavReader.ReadAll(new MemoryStream(bytes));
        var second = WavReader.ReadAll(new MemoryStream(bytes));

        var result = NullTest.Analyze(first, second);

        Assert.True(result.IsBitIdentical);
        Assert.Equal(double.NegativeInfinity, result.ResidualRmsDbfs);
        Assert.Equal(1.0, result.Correlation);
    }

    [Fact]
    public void GainOnlyChange_IsFittedAndCancelled()
    {
        var reference = TestSignals.WhiteNoise(-12.0, 0.25);
        var candidate = TestSignals.Gain(reference, 6.0);

        var result = NullTest.Analyze(reference, candidate);

        Assert.False(result.IsBitIdentical);
        Assert.InRange(result.GainDb, -6.05, -5.99);
        Assert.True(result.ResidualRmsDbfs < -80.0, $"residual {result.ResidualRmsDbfs} dBFS");
        Assert.InRange(result.Correlation, 0.9999, 1.0);
    }

    [Fact]
    public void DelayedCopy_AlignsBeforeSubtracting()
    {
        var reference = TestSignals.WhiteNoise(-12.0, 0.25);
        var candidate = TestSignals.Delay(reference, 250);

        var result = NullTest.Analyze(reference, candidate);

        Assert.Equal(250, result.LagFrames);
        Assert.True(result.ResidualRmsDbfs < -80.0, $"residual {result.ResidualRmsDbfs} dBFS");
        Assert.Equal(reference.FrameCount - 250, result.ComparedFrames);
    }

    [Fact]
    public void InvertedCopy_IsDetectedAndClassifiedAsMajor()
    {
        var reference = TestSignals.WhiteNoise(-12.0, 0.25);
        var candidate = TestSignals.Invert(reference);

        var result = NullTest.Analyze(reference, candidate);
        var verdict = DeltaClassifier.Classify(
            new DeltaEvidence
            {
                IsBitIdentical = result.IsBitIdentical,
                IsIncomparable = result.IsIncomparable,
                PolarityInverted = result.PolarityInverted,
                ResidualRmsDbfs = result.ResidualRmsDbfs,
            },
            DeltaThresholds.Default);

        Assert.True(result.PolarityInverted);
        Assert.Equal(DeltaClassification.Major, verdict.Classification);
        Assert.Contains(verdict.Reasons, reason => reason.Code == "phase-inverted");
    }

    [Fact]
    public void ChannelMismatch_IsIncomparable()
    {
        var reference = TestSignals.WhiteNoise(-12.0, 0.25, channels: 1);
        var candidate = TestSignals.WhiteNoise(-12.0, 0.25, channels: 2);

        var result = NullTest.Analyze(reference, candidate);

        Assert.True(result.IsIncomparable);
        Assert.Equal("layout-mismatch", result.IncomparableReason);
    }

    [Fact]
    public void LengthMismatch_IsIncomparableUnlessPaddingIsAllowed()
    {
        var reference = TestSignals.WhiteNoise(-12.0, 0.25);
        var candidate = reference.Slice(0, reference.FrameCount - 100);

        var strict = NullTest.Analyze(reference, candidate);
        var padded = NullTest.Analyze(reference, candidate, new NullTestOptions { PadShorter = true });

        Assert.True(strict.IsIncomparable);
        Assert.Equal("length-mismatch", strict.IncomparableReason);
        Assert.False(padded.IsIncomparable);
        Assert.Equal(reference.FrameCount, padded.ComparedFrames);
    }

    private static byte[] WriteWav(AudioBuffer buffer)
    {
        using var stream = new MemoryStream();
        WavWriter.Write(stream, buffer, WavSampleFormat.Float32);
        return stream.ToArray();
    }
}