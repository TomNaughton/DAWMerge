using System.Globalization;
using ConflictResolutionEngine.Audio.Wav;

namespace ConflictResolutionEngine.Audio.Analysis;

/// <summary>Inputs for <see cref="AcousticDeltaAnalyzer.Analyze"/>.</summary>
public sealed record AcousticDeltaOptions
{
    public DeltaThresholds Thresholds { get; init; } = DeltaThresholds.Default;

    public double MaxLagSeconds { get; init; } = 1.0;

    public bool GainMatch { get; init; } = true;

    public bool PolarityMatch { get; init; } = true;

    /// <summary>Zero-pad a shorter side instead of declaring the pair incomparable.</summary>
    public bool PadShorter { get; init; }

    public SpectrumOptions Spectrum { get; init; } = new();

    public DropoutOptions Dropout { get; init; } = new();
}

/// <summary>The full evidence set behind one classification.</summary>
public sealed record DeltaAnalysis
{
    public DeltaClassification Classification { get; init; }

    public IReadOnlyList<DeltaReason> Reasons { get; init; } = [];

    public NullTestResult NullTest { get; init; } = new();

    public LoudnessResult ReferenceLoudness { get; init; } = new();

    public LoudnessResult CandidateLoudness { get; init; } = new();

    /// <summary>Candidate minus reference integrated loudness in LUFS (0 when both sides are silent).</summary>
    public double LoudnessDeltaLufs { get; init; }

    public SpectrumResult? Spectrum { get; init; }

    public IReadOnlyList<DropoutWindow> Dropouts { get; init; } = [];

    public ClippingComparison? Clipping { get; init; }

    public DeltaEvidence Evidence { get; init; } = new();
}

/// <summary>
/// Runs the whole measurement chain for one pair of renders — null test, loudness of both sides,
/// band spectra, dropouts, clipping — and hands the result to <see cref="DeltaClassifier"/>.
/// Mismatched layouts or lengths are reported as <see cref="DeltaClassification.Incomparable"/>
/// rather than thrown; zero-padding a shorter side is opt-in through
/// <see cref="AcousticDeltaOptions.PadShorter"/>.
/// </summary>
public static class AcousticDeltaAnalyzer
{
    public static DeltaAnalysis Analyze(AudioBuffer reference, AudioBuffer candidate, AcousticDeltaOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(reference);
        ArgumentNullException.ThrowIfNull(candidate);
        options ??= new AcousticDeltaOptions();

        var nullTest = NullTest.Analyze(
            reference,
            candidate,
            new NullTestOptions
            {
                MaxLagSeconds = options.MaxLagSeconds,
                GainMatch = options.GainMatch,
                PolarityMatch = options.PolarityMatch,
                PadShorter = options.PadShorter,
            });

        var referenceLoudness = LoudnessMeter.Measure(reference);
        var candidateLoudness = LoudnessMeter.Measure(candidate);
        var loudnessDelta = LoudnessDelta(referenceLoudness, candidateLoudness);

        var layoutMatches = reference.SampleRate == candidate.SampleRate && reference.Channels == candidate.Channels;
        var spectrum = layoutMatches ? SpectrumAnalyzer.Analyze(reference, candidate, options.Spectrum) : null;
        var dropouts = layoutMatches ? DropoutDetector.Find(reference, candidate, options.Dropout) : [];
        var clipping = layoutMatches ? ClippingDetector.Compare(reference, candidate) : null;

        var maxBandDelta = 0.0;
        if (spectrum is not null)
        {
            foreach (var band in spectrum.Bands)
            {
                if (!band.Active || double.IsNaN(band.DeltaDb))
                {
                    continue;
                }

                maxBandDelta = Math.Max(maxBandDelta, Math.Abs(band.DeltaDb));
            }
        }

        var evidence = new DeltaEvidence
        {
            IsBitIdentical = nullTest.IsBitIdentical,
            IsIncomparable = nullTest.IsIncomparable,
            PolarityInverted = nullTest.PolarityInverted,
            HasDropout = dropouts.Count > 0,
            ClippingIntroduced = clipping is not null && clipping.Introduced > 0,
            LoudnessDeltaLufs = loudnessDelta,
            MaxActiveBandDeltaDb = maxBandDelta,
            ResidualRmsDbfs = nullTest.ResidualRmsDbfs,
        };

        var verdict = DeltaClassifier.Classify(evidence, options.Thresholds);
        var reasons = new List<DeltaReason>(verdict.Reasons);
        AppendMeasurementReasons(reasons, nullTest, loudnessDelta, spectrum, maxBandDelta, dropouts, clipping);

        return new DeltaAnalysis
        {
            Classification = verdict.Classification,
            Reasons = reasons,
            NullTest = nullTest,
            ReferenceLoudness = referenceLoudness,
            CandidateLoudness = candidateLoudness,
            LoudnessDeltaLufs = loudnessDelta,
            Spectrum = spectrum,
            Dropouts = dropouts,
            Clipping = clipping,
            Evidence = evidence,
        };
    }

    private static void AppendMeasurementReasons(
        List<DeltaReason> reasons,
        NullTestResult nullTest,
        double loudnessDelta,
        SpectrumResult? spectrum,
        double maxBandDelta,
        IReadOnlyList<DropoutWindow> dropouts,
        ClippingComparison? clipping)
    {
        if (nullTest.IsIncomparable)
        {
            reasons.Add(new DeltaReason(
                "measurement-skipped",
                $"Layout or length mismatch ({nullTest.IncomparableReason}); level, spectrum and dropout measurements were skipped."));
            return;
        }

        if (nullTest.IsBitIdentical)
        {
            return;
        }

        reasons.Add(new DeltaReason(
            "residual",
            Format(
                CultureInfo.InvariantCulture,
                $"Residual {nullTest.ResidualRmsDbfs:0.0} dBFS RMS at lag {nullTest.LagFrames} frames (correlation {nullTest.Correlation:0.000}, gain {nullTest.GainDb:0.00} dB).")));
        reasons.Add(new DeltaReason(
            "loudness",
            Format(
                CultureInfo.InvariantCulture,
                $"Integrated loudness delta {loudnessDelta:0.00} LUFS.")));

        if (spectrum is not null)
        {
            reasons.Add(new DeltaReason(
                "band-delta",
                Format(
                    CultureInfo.InvariantCulture,
                    $"Largest active band delta {maxBandDelta:0.00} dB (max bin delta {spectrum.MaxBinDeltaDb:0.00} dB, centroid shift {spectrum.CentroidShiftHz:0.0} Hz).")));
        }

        if (dropouts.Count > 0)
        {
            reasons.Add(new DeltaReason(
                "dropouts",
                Format(
                    CultureInfo.InvariantCulture,
                    $"{dropouts.Count} dropout window(s) detected.")));
        }

        if (clipping is not null)
        {
            reasons.Add(new DeltaReason(
                "clipping",
                Format(
                    CultureInfo.InvariantCulture,
                    $"{clipping.Introduced} clipping run(s) introduced, {clipping.Removed} removed.")));
        }
    }

    private static double LoudnessDelta(LoudnessResult reference, LoudnessResult candidate)
    {
        var referenceLufs = reference.IntegratedLufs;
        var candidateLufs = candidate.IntegratedLufs;
        var referenceSilent = double.IsNegativeInfinity(referenceLufs);
        var candidateSilent = double.IsNegativeInfinity(candidateLufs);
        if (referenceSilent && candidateSilent)
        {
            return 0.0;
        }

        if (referenceSilent)
        {
            return double.PositiveInfinity;
        }

        if (candidateSilent)
        {
            return double.NegativeInfinity;
        }

        return candidateLufs - referenceLufs;
    }

    private static string Format(IFormatProvider provider, FormattableString message)
    {
        return message.ToString(provider);
    }
}
