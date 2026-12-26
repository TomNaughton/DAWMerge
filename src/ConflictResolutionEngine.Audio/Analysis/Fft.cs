using System.Collections.Concurrent;

namespace ConflictResolutionEngine.Audio.Analysis;

/// <summary>
/// In-place iterative radix-2 Cooley–Tukey FFT in single precision, with a twiddle table cached
/// per transform size. Only power-of-two lengths are supported; <see cref="NextPowerOfTwo"/>
/// produces one.
/// </summary>
public static class Fft
{
    private static readonly ConcurrentDictionary<int, TwiddleTable> Cache = new();

    public static int NextPowerOfTwo(int value)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value);
        if (value == 1)
        {
            return 1;
        }

        var result = 1;
        while (result < value)
        {
            result <<= 1;
        }

        return result;
    }

    public static bool IsPowerOfTwo(int value)
    {
        return value > 0 && (value & (value - 1)) == 0;
    }

    /// <summary>In-place forward transform of <paramref name="real"/> / <paramref name="imaginary"/>.</summary>
    public static void Transform(float[] real, float[] imaginary)
    {
        TransformCore(real, imaginary);
    }

    /// <summary>In-place inverse transform: conjugate, forward, conjugate, scale by 1/N.</summary>
    public static void Inverse(float[] real, float[] imaginary)
    {
        ArgumentNullException.ThrowIfNull(real);
        ArgumentNullException.ThrowIfNull(imaginary);
        for (var i = 0; i < imaginary.Length; i++)
        {
            imaginary[i] = -imaginary[i];
        }

        TransformCore(real, imaginary);
        var scale = 1f / real.Length;
        for (var i = 0; i < real.Length; i++)
        {
            real[i] *= scale;
            imaginary[i] = -imaginary[i] * scale;
        }
    }

    /// <summary>
    /// Linear cross-correlation of <paramref name="a"/> and <paramref name="b"/>:
    /// <c>result[(lag + n) % n] = Σ a[k] · b[k − lag]</c>, zero-padded to the next power of two of
    /// <c>|a| + |b|</c> (at least twice the longer signal). A positive lag means <paramref name="a"/>
    /// is late relative to <paramref name="b"/>.
    /// </summary>
    public static float[] RealCrossCorrelation(float[] a, float[] b)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);
        if (a.Length == 0 || b.Length == 0)
        {
            return [];
        }

        var size = NextPowerOfTwo(a.Length + b.Length);
        var aReal = new float[size];
        var aImag = new float[size];
        var bReal = new float[size];
        var bImag = new float[size];
        Array.Copy(a, aReal, a.Length);
        Array.Copy(b, bReal, b.Length);
        Transform(aReal, aImag);
        Transform(bReal, bImag);

        // A · conj(B), so the inverse transform yields correlation rather than convolution.
        var resultReal = new float[size];
        var resultImag = new float[size];
        for (var i = 0; i < size; i++)
        {
            resultReal[i] = (aReal[i] * bReal[i]) + (aImag[i] * bImag[i]);
            resultImag[i] = (aImag[i] * bReal[i]) - (aReal[i] * bImag[i]);
        }

        Inverse(resultReal, resultImag);
        return resultReal;
    }

    private static void TransformCore(float[] real, float[] imaginary)
    {
        ArgumentNullException.ThrowIfNull(real);
        ArgumentNullException.ThrowIfNull(imaginary);
        var n = real.Length;
        if (imaginary.Length != n)
        {
            throw new ArgumentException("Real and imaginary arrays must have the same length.", nameof(imaginary));
        }

        if (!IsPowerOfTwo(n))
        {
            throw new ArgumentException($"FFT length {n} is not a power of two.", nameof(real));
        }

        if (n == 1)
        {
            return;
        }

        BitReverse(real, imaginary);
        var table = Cache.GetOrAdd(n, static size => new TwiddleTable(size));
        for (var length = 2; length <= n; length <<= 1)
        {
            var half = length >> 1;
            var step = n / length;
            for (var start = 0; start < n; start += length)
            {
                for (var k = 0; k < half; k++)
                {
                    var twiddleIndex = k * step;
                    var wr = table.Cosine[twiddleIndex];
                    var wi = table.NegativeSine[twiddleIndex];
                    var even = start + k;
                    var odd = even + half;
                    var tr = (wr * real[odd]) - (wi * imaginary[odd]);
                    var ti = (wr * imaginary[odd]) + (wi * real[odd]);
                    real[odd] = real[even] - tr;
                    imaginary[odd] = imaginary[even] - ti;
                    real[even] += tr;
                    imaginary[even] += ti;
                }
            }
        }
    }

    private static void BitReverse(float[] real, float[] imaginary)
    {
        var n = real.Length;
        for (int i = 1, j = 0; i < n; i++)
        {
            var bit = n >> 1;
            for (; (j & bit) != 0; bit >>= 1)
            {
                j ^= bit;
            }

            j ^= bit;
            if (i < j)
            {
                (real[i], real[j]) = (real[j], real[i]);
                (imaginary[i], imaginary[j]) = (imaginary[j], imaginary[i]);
            }
        }
    }

    private sealed class TwiddleTable
    {
        public TwiddleTable(int size)
        {
            var half = size >> 1;
            Cosine = new float[half];
            NegativeSine = new float[half];
            for (var k = 0; k < half; k++)
            {
                var angle = 2.0 * Math.PI * k / size;
                Cosine[k] = (float)Math.Cos(angle);
                NegativeSine[k] = (float)-Math.Sin(angle);
            }
        }

        public float[] Cosine { get; }

        public float[] NegativeSine { get; }
    }
}
