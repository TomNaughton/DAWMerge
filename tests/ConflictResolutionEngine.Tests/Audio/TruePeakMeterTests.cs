using ConflictResolutionEngine.Audio.Analysis;
using ConflictResolutionEngine.Tests.Fixtures;

namespace ConflictResolutionEngine.Tests.Audio;

public sealed class TruePeakMeterTests
{
    [Fact]
    public void Measure_QuarterRateSineSampledAt45Degrees_ShowsInterSamplePeak()
    {
        // sin(pi/2 * n + 45 deg) at fs/4: every sample is +-0.7071 and the true peak is 1.0.
        var samples = new float[4800];
        for (var n = 0; n < samples.Length; n++)
        {
            samples[n] = (float)Math.Sin((Math.PI * n / 2.0) + (Math.PI / 4.0));
        }

        var result = TruePeakMeter.Measure(TestSignals.FromSamples(samples));

        Assert.InRange(result.SamplePeakDbfs, -3.05, -2.97);
        Assert.InRange(result.TruePeakDbtp, -0.3, 0.3);
        Assert.InRange(result.TruePeakDbtp - result.SamplePeakDbfs, 2.7, 3.3);
    }

    [Fact]
    public void Measure_SineHittingSamplesAtPeak_TruePeakTracksSamplePeak()
    {
        var buffer = TestSignals.Sine(6000.0, -6.0, 0.5);

        var result = TruePeakMeter.Measure(buffer);

        Assert.InRange(Math.Abs(result.TruePeakDbtp - result.SamplePeakDbfs), 0.0, 0.15);
    }

    [Fact]
    public void Measure_Silence_IsNegativeInfinity()
    {
        var result = TruePeakMeter.Measure(TestSignals.Silence(0.1));

        Assert.Equal(double.NegativeInfinity, result.SamplePeakDbfs);
        Assert.Equal(double.NegativeInfinity, result.TruePeakDbtp);
    }

    [Fact]
    public void Measure_TruePeakIsNeverBelowTheSamplePeak()
    {
        var buffer = TestSignals.WhiteNoise(-3.0, 0.25);

        var result = TruePeakMeter.Measure(buffer);

        Assert.True(
            result.TruePeakDbtp >= result.SamplePeakDbfs - 1e-6,
            $"true peak {result.TruePeakDbtp} dBTP < sample peak {result.SamplePeakDbfs} dBFS");
    }
}