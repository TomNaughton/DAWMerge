using System.Globalization;
using System.Text.Json.Serialization;

namespace ConflictResolutionEngine.Audio.Analysis;

/// <summary>How different two renders are, from "same bytes" to "major change".</summary>
[JsonConverter(typeof(JsonStringEnumConverter<DeltaClassification>))]
public enum DeltaClassification
{
    BitIdentical,
    InaudiblyDifferent,
    Subtle,
    Audible,
    Major,
    Incomparable,
}

/// <summary>A machine-readable decision code plus the human sentence that explains it.</summary>
public sealed record DeltaReason(string Code, string Text);

/// <summary>The measurements a classification is derived from.</summary>
public sealed record DeltaEvidence
{
    public bool IsBitIdentical { get; init; }

    public bool IsIncomparable { get; init; }

    public bool PolarityInverted { get; init; }

    public bool HasDropout { get; init; }

    public bool ClippingIntroduced { get; init; }

    /// <summary>Candidate minus reference integrated loudness, in LUFS.</summary>
    public double LoudnessDeltaLufs { get; init; }

    /// <summary>Largest absolute difference over the active spectrum bands, in dB.</summary>
    public double MaxActiveBandDeltaDb { get; init; }

    /// <summary>Null-test residual RMS over the aligned overlap, in dBFS.</summary>
    public double ResidualRmsDbfs { get; init; }
}

/// <summary>A classification with the reasons that produced it.</summary>
public sealed record DeltaVerdict(DeltaClassification Classification, IReadOnlyList<DeltaReason> Reasons);

/// <summary>
/// Turns measurements into an evidence-backed classification. The rules are ordered and the first
/// match wins: bit identity, incomparability, polarity inversion, dropout or clipping, loudness and
/// band thresholds, full cancellation, and finally the "subtle" fallback.
/// </summary>
public static class DeltaClassifier
{
    public static DeltaVerdict Classify(DeltaEvidence evidence, DeltaThresholds thresholds)
    {
        ArgumentNullException.ThrowIfNull(evidence);
        ArgumentNullException.ThrowIfNull(thresholds);

        if (evidence.IsBitIdentical)
        {
            return Verdict(DeltaClassification.BitIdentical, "bit-identical", "Signals are bit identical.");
        }

        if (evidence.IsIncomparable)
        {
            return Verdict(DeltaClassification.Incomparable, "incomparable", "Signals cannot be compared.");
        }

        if (evidence.PolarityInverted)
        {
            return Verdict(
                DeltaClassification.Major,
                "phase-inverted",
                "Candidate is polarity inverted relative to the reference.");
        }

        var majorReasons = new List<DeltaReason>();
        if (evidence.HasDropout)
        {
            majorReasons.Add(new DeltaReason("dropout", "Dropout detected: the candidate loses signal the reference has."));
        }

        if (evidence.ClippingIntroduced)
        {
            majorReasons.Add(new DeltaReason("clipping-introduced", "New clipping runs appear in the candidate."));
        }

        if (majorReasons.Count > 0)
        {
            return new DeltaVerdict(DeltaClassification.Major, majorReasons);
        }

        var loudnessDelta = Math.Abs(evidence.LoudnessDeltaLufs);
        var bandDelta = Math.Abs(evidence.MaxActiveBandDeltaDb);

        if (loudnessDelta > thresholds.MajorLoudnessDeltaLufs)
        {
            return Verdict(
                DeltaClassification.Major,
                "loudness-delta-major",
                Format(
                    CultureInfo.InvariantCulture,
                    $"Loudness delta {loudnessDelta:0.00} LUFS exceeds the {thresholds.MajorLoudnessDeltaLufs:0.0} LUFS major threshold."));
        }

        if (loudnessDelta > thresholds.AudibleLoudnessDeltaLufs)
        {
            return Verdict(
                DeltaClassification.Audible,
                "loudness-delta-audible",
                Format(
                    CultureInfo.InvariantCulture,
                    $"Loudness delta {loudnessDelta:0.00} LUFS exceeds the {thresholds.AudibleLoudnessDeltaLufs:0.0} LUFS audible threshold."));
        }

        if (bandDelta > thresholds.AudibleBandDeltaDb)
        {
            return Verdict(
                DeltaClassification.Audible,
                "band-delta-audible",
                Format(
                    CultureInfo.InvariantCulture,
                    $"Band energy delta {bandDelta:0.00} dB exceeds the {thresholds.AudibleBandDeltaDb:0.0} dB audible threshold."));
        }

        if (evidence.ResidualRmsDbfs <= thresholds.InaudibleResidualRmsDbfs
            && loudnessDelta <= thresholds.InaudibleLoudnessDeltaLufs
            && bandDelta <= thresholds.InaudibleBandDeltaDb)
        {
            return Verdict(
                DeltaClassification.InaudiblyDifferent,
                "residual-below-floor",
                Format(
                    CultureInfo.InvariantCulture,
                    $"Residual {evidence.ResidualRmsDbfs:0.0} dBFS is at or below the {thresholds.InaudibleResidualRmsDbfs:0.0} dBFS floor with no loudness or band change."));
        }

        return Verdict(
            DeltaClassification.Subtle,
            "below-audible-thresholds",
            "Differences stay inside the audible thresholds but the residual did not fully cancel.");
    }

    private static DeltaVerdict Verdict(DeltaClassification classification, string code, string text)
    {
        return new DeltaVerdict(classification, [new DeltaReason(code, text)]);
    }

    private static string Format(IFormatProvider provider, FormattableString message)
    {
        return message.ToString(provider);
    }
}
