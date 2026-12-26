using ConflictResolutionEngine.Audio.Analysis;
using ConflictResolutionEngine.Tests.Fixtures;

namespace ConflictResolutionEngine.Tests.Audio;

public sealed class SpectrumAnalyzerTests
{
    [Fact]
    public void Analyze_LowPassedCandidate_DropsHighBandsAndKeepsMid()
    {
        var reference = TestSignals.WhiteNoise(-14.0, 1.0);
        var candidate = TestSignals.LowPass(reference, cutoffHz: 2200.0, taps: 513);

        var result = SpectrumAnalyzer.Analyze(reference, candidate);

        var mid = Band(result, "Mid");
        var highMid = Band(result, "HighMid");
        var presence = Band(result, "Presence");
        var air = Band(result, "Air");

        Assert.InRange(Math.Abs(mid.DeltaDb), 0.0, 0.5);
        Assert.True(highMid.DeltaDb < -10.0, $"HighMid {highMid.DeltaDb}");
        Assert.True(presence.DeltaDb < -10.0, $"Presence {presence.DeltaDb}");
        Assert.True(air.DeltaDb < -10.0, $"Air {air.DeltaDb}");
        Assert.True(result.MaxBinDeltaDb > 1.5);
    }

    [Fact]
    public void Analyze_HigherTone_MovesTheCentroidUp()
    {
        var reference = TestSignals.Sine(500.0, -20.0, 0.5);
        var candidate = TestSignals.Sine(4000.0, -20.0, 0.5);

        var result = SpectrumAnalyzer.Analyze(reference, candidate);

        Assert.InRange(result.ReferenceCentroidHz, 450.0, 550.0);
        Assert.InRange(result.CandidateCentroidHz, 3600.0, 4400.0);
        Assert.InRange(result.CentroidShiftHz, 3000.0, 4000.0);
    }

    [Fact]
    public void Analyze_IdenticalBuffers_ShowNoDelta()
    {
        var signal = TestSignals.Chirp(200.0, 4000.0, -18.0, 0.5);

        var result = SpectrumAnalyzer.Analyze(signal, signal);

        Assert.Equal(4096, result.FrameSize);
        Assert.True(result.FrameCount > 0);
        Assert.InRange(result.MaxBinDeltaDb, 0.0, 1e-6);
        Assert.InRange(Math.Abs(result.CentroidShiftHz), 0.0, 1e-6);
        foreach (var band in result.Bands)
        {
            if (!band.Active)
            {
                continue;
            }

            var delta = double.IsNaN(band.DeltaDb) ? 0.0 : Math.Abs(band.DeltaDb);
            Assert.InRange(delta, 0.0, 1e-6);
        }
    }

    [Fact]
    public void Analyze_LowSampleRate_LeavesHighBandsInactive()
    {
        var signal = TestSignals.WhiteNoise(-14.0, 0.5, sampleRate: 22050);

        var result = SpectrumAnalyzer.Analyze(signal, signal);

        Assert.True(Band(result, "Sub").Active);
        Assert.True(Band(result, "Mid").Active);
        Assert.False(Band(result, "Presence").Active);
        Assert.False(Band(result, "Air").Active);
    }

    [Fact]
    public void Analyze_ShortBuffers_UseTheLargestPowerOfTwoTheyAllow()
    {
        var shortSignal = TestSignals.Sine(1000.0, -20.0, 0.03);
        var candidate = TestSignals.Sine(1000.0, -20.0, 0.03);

        var result = SpectrumAnalyzer.Analyze(shortSignal, candidate);

        Assert.Equal(1024, result.FrameSize);
    }

    private static BandEnergy Band(SpectrumResult result, string name)
    {
        return result.Bands.Single(band => band.Name == name);
    }
}