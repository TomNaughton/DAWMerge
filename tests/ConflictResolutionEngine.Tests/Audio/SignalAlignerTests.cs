using ConflictResolutionEngine.Audio.Analysis;
using ConflictResolutionEngine.Audio.Wav;
using ConflictResolutionEngine.Tests.Fixtures;

namespace ConflictResolutionEngine.Tests.Audio;

public sealed class SignalAlignerTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(-1)]
    [InlineData(137)]
    [InlineData(-137)]
    public void FindLag_RecoversKnownSmallLags(int lag)
    {
        var reference = TestSignals.WhiteNoise(-12.0, 0.5);
        var candidate = TestSignals.Delay(reference, lag);

        var estimate = SignalAligner.FindLag(reference, candidate, 1000);

        Assert.Equal(lag, estimate.LagFrames);
        Assert.False(estimate.PolarityInverted);
        Assert.InRange(estimate.Correlation, 0.95, 1.0);
    }

    [Fact]
    public void FindLag_RecoversOneSecondLag()
    {
        var reference = TestSignals.WhiteNoise(-12.0, 2.0);
        var candidate = TestSignals.Delay(reference, 48000);

        var estimate = SignalAligner.FindLag(reference, candidate, 48000);

        Assert.Equal(48000, estimate.LagFrames);
        Assert.InRange(estimate.Correlation, 0.9, 1.0);
    }

    [Fact]
    public void FindLag_DetectsInvertedPolarity()
    {
        var reference = TestSignals.WhiteNoise(-12.0, 0.5);
        var candidate = TestSignals.Invert(TestSignals.Delay(reference, 25));

        var estimate = SignalAligner.FindLag(reference, candidate, 500);

        Assert.Equal(25, estimate.LagFrames);
        Assert.True(estimate.PolarityInverted);
        Assert.InRange(estimate.Correlation, 0.95, 1.0);
    }

    [Fact]
    public void FindLag_IdenticalBuffers_AreZeroLagAndFullyCorrelated()
    {
        var reference = TestSignals.WhiteNoise(-12.0, 0.25);

        var estimate = SignalAligner.FindLag(reference, reference, 100);

        Assert.Equal(0, estimate.LagFrames);
        Assert.InRange(estimate.Correlation, 0.999, 1.0);
        Assert.False(estimate.PolarityInverted);
    }

    [Fact]
    public void FindLag_ShortBuffers_MatchBruteForce()
    {
        var reference = TestSignals.WhiteNoise(-12.0, 0.01);
        var candidate = TestSignals.Delay(reference, 3);
        const int maxLag = 12;

        var estimate = SignalAligner.FindLag(reference, candidate, maxLag);
        var bruteForceLag = BruteForceLag(reference, candidate, maxLag);

        Assert.Equal(bruteForceLag, estimate.LagFrames);
        Assert.Equal(3, estimate.LagFrames);
    }

    [Fact]
    public void FindLag_EmptyBuffers_ReturnZeroEstimate()
    {
        var empty = TestSignals.Silence(0.0);

        var estimate = SignalAligner.FindLag(empty, empty, 100);

        Assert.Equal(0, estimate.LagFrames);
        Assert.Equal(0.0, estimate.Correlation);
        Assert.False(estimate.PolarityInverted);
    }

    private static int BruteForceLag(AudioBuffer reference, AudioBuffer candidate, int maxLag)
    {
        var referenceMono = reference.MonoDownmix();
        var candidateMono = candidate.MonoDownmix();
        var best = 0;
        var bestMagnitude = -1.0;
        for (var lag = -maxLag; lag <= maxLag; lag++)
        {
            var start = Math.Max(0, -lag);
            var end = Math.Min(referenceMono.Length, candidateMono.Length - lag);
            if (end <= start)
            {
                continue;
            }

            var sum = 0.0;
            var referenceEnergy = 0.0;
            var candidateEnergy = 0.0;
            for (var n = start; n < end; n++)
            {
                sum += referenceMono[n] * candidateMono[n + lag];
                referenceEnergy += referenceMono[n] * referenceMono[n];
                candidateEnergy += candidateMono[n + lag] * candidateMono[n + lag];
            }

            var denominator = Math.Sqrt(referenceEnergy * candidateEnergy);
            var magnitude = denominator <= 0.0 ? 0.0 : Math.Abs(sum / denominator);
            if (magnitude > bestMagnitude)
            {
                bestMagnitude = magnitude;
                best = lag;
            }
        }

        return best;
    }
}