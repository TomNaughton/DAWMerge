using System.Numerics;
using ConflictResolutionEngine.Audio.Wav;

namespace ConflictResolutionEngine.Audio.Analysis;

/// <summary>Options for <see cref="SpectrumAnalyzer.Analyze"/>.</summary>
public sealed record SpectrumOptions
{
    /// <summary>STFT frame size; 4096 by default, reduced to the largest power of two the signals allow.</summary>
    public int FrameSize { get; init; } = 4096;
}

/// <summary>Average band energy of the reference and the candidate, and their difference.</summary>
public sealed record BandEnergy
{
    public string Name { get; init; } = string.Empty;

    public double LowHz { get; init; }

    public double HighHz { get; init; }

    /// <summary>False when the band lies above Nyquist and was not measured.</summary>
    public bool Active { get; init; }

    public double ReferenceDb { get; init; }

    public double CandidateDb { get; init; }

    /// <summary>Candidate minus reference, in dB.</summary>
    public double DeltaDb { get; init; }
}

/// <summary>Band spectra, spectral centroid and the worst per-bin difference of two signals.</summary>
public sealed record SpectrumResult
{
    public IReadOnlyList<BandEnergy> Bands { get; init; } = [];

    /// <summary>Largest per-bin power difference over the averaged spectra, in dB.</summary>
    public double MaxBinDeltaDb { get; init; }

    public double ReferenceCentroidHz { get; init; }

    public double CandidateCentroidHz { get; init; }

    public double CentroidShiftHz { get; init; }

    public int FrameSize { get; init; }

    public int FrameCount { get; init; }
}

/// <summary>
/// Short-time spectrum comparison on the mono downmix: Hann-windowed frames, hop of a quarter
/// frame, average power per band and per-frame spectral centroid. Bands above Nyquist are reported
/// as inactive instead of being guessed at.
/// </summary>
public static class SpectrumAnalyzer
{
    private const double FloorPower = 1e-20;

    private static readonly (string Name, double LowHz, double HighHz)[] BandDefinitions =
    [
        ("Sub", 20.0, 60.0),
        ("Bass", 60.0, 250.0),
        ("LowMid", 250.0, 500.0),
        ("Mid", 500.0, 2000.0),
        ("HighMid", 2000.0, 6000.0),
        ("Presence", 6000.0, 12000.0),
        ("Air", 12000.0, 20000.0),
    ];

    public static SpectrumResult Analyze(AudioBuffer reference, AudioBuffer candidate, SpectrumOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(reference);
        ArgumentNullException.ThrowIfNull(candidate);
        options ??= new SpectrumOptions();

        var referenceMono = reference.MonoDownmix();
        var candidateMono = candidate.MonoDownmix();
        var shortest = Math.Min(referenceMono.Length, candidateMono.Length);
        var frameSize = Math.Min(
            LargestPowerOfTwoAtMost(options.FrameSize),
            LargestPowerOfTwoAtMost(shortest));
        if (frameSize < 16)
        {
            return new SpectrumResult { FrameSize = 0, FrameCount = 0 };
        }

        var referenceSpectrum = AverageSpectrum(referenceMono, frameSize, reference.SampleRate);
        var candidateSpectrum = AverageSpectrum(candidateMono, frameSize, candidate.SampleRate);
        var binCount = referenceSpectrum.Power.Length;
        var binWidth = reference.SampleRate / (double)frameSize;
        var nyquist = reference.SampleRate / 2.0;

        var bands = new List<BandEnergy>(BandDefinitions.Length);
        foreach (var (name, lowHz, highHz) in BandDefinitions)
        {
            if (highHz > nyquist)
            {
                bands.Add(new BandEnergy
                {
                    Name = name,
                    LowHz = lowHz,
                    HighHz = highHz,
                    Active = false,
                    ReferenceDb = double.NaN,
                    CandidateDb = double.NaN,
                    DeltaDb = double.NaN,
                });
                continue;
            }

            var referenceEnergy = 0.0;
            var candidateEnergy = 0.0;
            for (var bin = 0; bin < binCount; bin++)
            {
                var frequency = bin * binWidth;
                if (frequency < lowHz || frequency >= highHz)
                {
                    continue;
                }

                referenceEnergy += referenceSpectrum.Power[bin];
                candidateEnergy += candidateSpectrum.Power[bin];
            }

            var referenceDb = Db.FromPower(referenceEnergy);
            var candidateDb = Db.FromPower(candidateEnergy);
            bands.Add(new BandEnergy
            {
                Name = name,
                LowHz = lowHz,
                HighHz = highHz,
                Active = true,
                ReferenceDb = referenceDb,
                CandidateDb = candidateDb,
                DeltaDb = candidateDb - referenceDb,
            });
        }

        var maxBinDelta = 0.0;
        for (var bin = 1; bin < binCount; bin++)
        {
            var referenceDb = Db.FromPower(Math.Max(referenceSpectrum.Power[bin], FloorPower));
            var candidateDb = Db.FromPower(Math.Max(candidateSpectrum.Power[bin], FloorPower));
            var delta = Math.Abs(candidateDb - referenceDb);
            if (delta > maxBinDelta)
            {
                maxBinDelta = delta;
            }
        }

        return new SpectrumResult
        {
            Bands = bands,
            MaxBinDeltaDb = maxBinDelta,
            ReferenceCentroidHz = referenceSpectrum.CentroidHz,
            CandidateCentroidHz = candidateSpectrum.CentroidHz,
            CentroidShiftHz = candidateSpectrum.CentroidHz - referenceSpectrum.CentroidHz,
            FrameSize = frameSize,
            FrameCount = referenceSpectrum.FrameCount,
        };
    }

    private static (double[] Power, double CentroidHz, int FrameCount) AverageSpectrum(float[] mono, int frameSize, int sampleRate)
    {
        var window = new double[frameSize];
        var windowEnergy = 0.0;
        for (var i = 0; i < frameSize; i++)
        {
            var value = 0.5 - (0.5 * Math.Cos(2.0 * Math.PI * i / (frameSize - 1)));
            window[i] = value;
            windowEnergy += value * value;
        }

        var bins = (frameSize / 2) + 1;
        var power = new double[bins];
        var hop = Math.Max(1, frameSize / 4);
        var real = new float[frameSize];
        var imaginary = new float[frameSize];
        var frameCount = 0;
        var centroidSum = 0.0;
        var centroidFrames = 0;
        var binWidth = sampleRate / (double)frameSize;
        var nyquistBin = frameSize / 2;

        for (var start = 0; start + frameSize <= mono.Length; start += hop)
        {
            for (var i = 0; i < frameSize; i++)
            {
                real[i] = (float)(mono[start + i] * window[i]);
                imaginary[i] = 0f;
            }

            Fft.Transform(real, imaginary);

            var frameEnergy = 0.0;
            var weighted = 0.0;
            for (var bin = 0; bin < bins; bin++)
            {
                var magnitude = ((real[bin] * (double)real[bin]) + (imaginary[bin] * (double)imaginary[bin])) / windowEnergy;
                if (bin > 0 && bin < nyquistBin)
                {
                    magnitude *= 2.0;
                }

                power[bin] += magnitude;
                frameEnergy += magnitude;
                weighted += magnitude * bin * binWidth;
            }

            if (frameEnergy > 0.0)
            {
                centroidSum += weighted / frameEnergy;
                centroidFrames++;
            }

            frameCount++;
        }

        if (frameCount > 0)
        {
            for (var bin = 0; bin < bins; bin++)
            {
                power[bin] /= frameCount;
            }
        }

        var centroid = centroidFrames > 0 ? centroidSum / centroidFrames : 0.0;
        return (power, centroid, frameCount);
    }

    private static int LargestPowerOfTwoAtMost(int value)
    {
        return value <= 1 ? 1 : 1 << (31 - BitOperations.LeadingZeroCount((uint)value));
    }
}
