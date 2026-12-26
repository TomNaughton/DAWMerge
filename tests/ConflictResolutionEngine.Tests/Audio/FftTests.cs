using ConflictResolutionEngine.Audio.Analysis;

namespace ConflictResolutionEngine.Tests.Audio;

public sealed class FftTests
{
    [Fact]
    public void Transform_MatchesNaiveDft()
    {
        var size = 64;
        var signal = BuildSignal(size);
        var real = (float[])signal.Clone();
        var imaginary = new float[size];

        Fft.Transform(real, imaginary);

        for (var k = 0; k < size; k++)
        {
            var (expectedReal, expectedImaginary) = NaiveBin(signal, k);
            Assert.InRange(Math.Abs(real[k] - expectedReal), 0.0, 1e-3);
            Assert.InRange(Math.Abs(imaginary[k] - expectedImaginary), 0.0, 1e-3);
        }
    }

    [Fact]
    public void Transform_ThenInverse_RoundTrips()
    {
        var size = 128;
        var signal = BuildSignal(size);
        var real = (float[])signal.Clone();
        var imaginary = new float[size];

        Fft.Transform(real, imaginary);
        Fft.Inverse(real, imaginary);

        for (var i = 0; i < size; i++)
        {
            Assert.InRange(Math.Abs(real[i] - signal[i]), 0.0, 1e-5);
            Assert.InRange(Math.Abs(imaginary[i]), 0.0, 1e-5);
        }
    }

    [Fact]
    public void Transform_SingleTone_PeaksAtItsBin()
    {
        var size = 256;
        var bin = 12;
        var real = new float[size];
        var imaginary = new float[size];
        for (var i = 0; i < size; i++)
        {
            real[i] = (float)Math.Cos(2.0 * Math.PI * bin * i / size);
        }

        Fft.Transform(real, imaginary);

        var best = 0;
        var bestMagnitude = -1.0;
        for (var k = 0; k < size / 2; k++)
        {
            var magnitude = Math.Sqrt((real[k] * (double)real[k]) + (imaginary[k] * (double)imaginary[k]));
            if (magnitude > bestMagnitude)
            {
                bestMagnitude = magnitude;
                best = k;
            }
        }

        Assert.Equal(bin, best);
        Assert.InRange(bestMagnitude, size / 2.0 - 1e-3, size / 2.0 + 1e-3);
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(2, 2)]
    [InlineData(3, 4)]
    [InlineData(1000, 1024)]
    [InlineData(1024, 1024)]
    [InlineData(1025, 2048)]
    public void NextPowerOfTwo_RoundsUp(int value, int expected)
    {
        Assert.Equal(expected, Fft.NextPowerOfTwo(value));
    }

    [Fact]
    public void Transform_RejectsNonPowerOfTwoLengths()
    {
        Assert.Throws<ArgumentException>(() => Fft.Transform(new float[12], new float[12]));
        Assert.Throws<ArgumentException>(() => Fft.Transform(new float[8], new float[16]));
    }

    [Fact]
    public void RealCrossCorrelation_FindsPositiveAndNegativeLags()
    {
        var reference = BuildSignal(256);
        var delayed = Shift(reference, 7);
        var advanced = Shift(reference, -7);

        var testLate = Fft.RealCrossCorrelation(delayed, reference);
        var testEarly = Fft.RealCrossCorrelation(advanced, reference);

        Assert.Equal(7, IndexOfPeak(testLate));
        Assert.Equal(testLate.Length - 7, IndexOfPeak(testEarly));
    }

    [Fact]
    public void RealCrossCorrelation_ZeroLagOnIdenticalSignals()
    {
        var signal = BuildSignal(128);
        var correlation = Fft.RealCrossCorrelation(signal, signal);

        Assert.Equal(0, IndexOfPeak(correlation));
    }

    private static int IndexOfPeak(float[] values)
    {
        var best = 0;
        var bestMagnitude = -1.0;
        for (var i = 0; i < values.Length; i++)
        {
            var magnitude = Math.Abs(values[i]);
            if (magnitude > bestMagnitude)
            {
                bestMagnitude = magnitude;
                best = i;
            }
        }

        return best;
    }

    private static float[] BuildSignal(int size)
    {
        var samples = new float[size];
        var state = 0x1234_5678u;
        for (var i = 0; i < size; i++)
        {
            state ^= state << 13;
            state ^= state >> 17;
            state ^= state << 5;
            samples[i] = (float)(((state >> 8) * (1.0 / 16777216.0)) - 0.5);
        }

        return samples;
    }

    private static float[] Shift(float[] source, int shift)
    {
        var result = new float[source.Length];
        for (var i = 0; i < source.Length; i++)
        {
            var target = i + shift;
            if (target >= 0 && target < source.Length)
            {
                result[target] = source[i];
            }
        }

        return result;
    }

    private static (double Real, double Imaginary) NaiveBin(float[] signal, int bin)
    {
        var real = 0.0;
        var imaginary = 0.0;
        for (var n = 0; n < signal.Length; n++)
        {
            var angle = -2.0 * Math.PI * bin * n / signal.Length;
            real += signal[n] * Math.Cos(angle);
            imaginary += signal[n] * Math.Sin(angle);
        }

        return (real, imaginary);
    }
}
