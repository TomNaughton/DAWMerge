using ConflictResolutionEngine.Audio.Analysis;
using ConflictResolutionEngine.Tests.Fixtures;

namespace ConflictResolutionEngine.Tests.Audio;

public sealed class LoudnessMeterTests
{
    [Fact]
    public void Measure_Mono997HzSineAtMinus20Dbfs_ReadsMinus20Lufs()
    {
        // BS.1770-4: the −0.691 offset cancels the +0.691 dB K-weighting gain at 997 Hz, so a mono
        // 997 Hz sine at −20 dBFS RMS reads −20.0 LUFS. (The plan text quotes −20.7 LUFS, which
        // would only be reached with an unweighted meter; the standard's own anchor is −20.0.)
        var buffer = TestSignals.Sine(997.0, -20.0, 2.0);

        var result = LoudnessMeter.Measure(buffer);

        Assert.InRange(result.IntegratedLufs, -20.2, -19.8);
        Assert.False(result.GatedToSilence);
        Assert.InRange(result.MomentaryMaxLufs, -20.2, -19.8);
    }

    [Fact]
    public void Measure_StereoAtEqualPerChannelRms_IsThreeLuLouder()
    {
        var mono = LoudnessMeter.Measure(TestSignals.Sine(997.0, -20.0, 2.0, channels: 1));
        var stereo = LoudnessMeter.Measure(TestSignals.Sine(997.0, -20.0, 2.0, channels: 2));

        Assert.InRange(stereo.IntegratedLufs - mono.IntegratedLufs, 2.9, 3.1);
    }

    [Fact]
    public void Measure_44100And48000AgreeWithinOneTenthOfALu()
    {
        var at48 = LoudnessMeter.Measure(TestSignals.Sine(997.0, -20.0, 2.0, sampleRate: 48000));
        var at441 = LoudnessMeter.Measure(TestSignals.Sine(997.0, -20.0, 2.0, sampleRate: 44100));

        Assert.InRange(Math.Abs(at48.IntegratedLufs - at441.IntegratedLufs), 0.0, 0.1);
        Assert.Empty(at441.Warnings);
    }

    [Fact]
    public void Measure_LowFrequencySine_ReadsLowerThanOneKilohertz()
    {
        var low = LoudnessMeter.Measure(TestSignals.Sine(100.0, -20.0, 2.0));
        var reference = LoudnessMeter.Measure(TestSignals.Sine(1000.0, -20.0, 2.0));

        Assert.True(low.IntegratedLufs < reference.IntegratedLufs - 0.5, $"{low.IntegratedLufs} vs {reference.IntegratedLufs}");
    }

    [Fact]
    public void Measure_QuietIntro_IsExcludedByTheRelativeGate()
    {
        var intro = TestSignals.Sine(997.0, -60.0, 1.0);
        var body = TestSignals.Sine(997.0, -20.0, 2.0);
        var samples = new float[intro.FrameCount + body.FrameCount];
        Array.Copy(intro.Interleaved, samples, intro.Interleaved.Length);
        Array.Copy(body.Interleaved, 0, samples, intro.Interleaved.Length, body.Interleaved.Length);
        var buffer = TestSignals.FromSamples(samples);

        var result = LoudnessMeter.Measure(buffer);

        // The quiet blocks themselves are gated out; the 400 ms blocks that straddle the boundary
        // still include a slice of silence, so the result sits a little below −20 LUFS while the
        // ungated average (−21.3 LUFS) is clearly lower.
        Assert.InRange(result.IntegratedLufs, -20.6, -19.9);
        Assert.True(result.MomentaryMaxLufs > -20.2);
    }

    [Fact]
    public void Measure_Silence_IsGatedToSilence()
    {
        var result = LoudnessMeter.Measure(TestSignals.Silence(2.0));

        Assert.True(result.GatedToSilence);
        Assert.Equal(double.NegativeInfinity, result.IntegratedLufs);
        Assert.Equal(double.NegativeInfinity, result.MomentaryMaxLufs);
    }

    [Fact]
    public void Measure_UnknownChannelLayout_WarnsAndUsesUnitWeights()
    {
        var result = LoudnessMeter.Measure(TestSignals.Sine(997.0, -20.0, 2.0, channels: 3));

        Assert.Contains("unknown-channel-layout", result.Warnings);
        Assert.False(result.GatedToSilence);
    }

    [Fact]
    public void Measure_TooShort_IsGatedToSilenceWithWarning()
    {
        var result = LoudnessMeter.Measure(TestSignals.Sine(997.0, -20.0, 0.2));

        Assert.True(result.GatedToSilence);
        Assert.Contains("too-short-for-400ms-blocks", result.Warnings);
    }
}