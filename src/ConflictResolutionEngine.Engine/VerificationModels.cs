using ConflictResolutionEngine.Audio.Analysis;
using ConflictResolutionEngine.Audio.Wav;
using ConflictResolutionEngine.Core.Merge;
using ConflictResolutionEngine.Core.Model;
using ConflictResolutionEngine.Core.State;

namespace ConflictResolutionEngine.Engine;

/// <summary>How a verification finding weighs on the verdict.</summary>
public enum VerificationSeverity
{
    /// <summary>Recorded evidence only; never changes the verdict.</summary>
    Info,

    /// <summary>Audio is present but incomplete or approximate (<c>VerifiedWithWarnings</c>).</summary>
    Warning,

    /// <summary>The merge contradicts its own evidence (<c>Failed</c>).</summary>
    Failure,
}

/// <summary>The machine-readable verification finding codes.</summary>
public static class VerificationFindingCodes
{
    public const string ConflictInaudible = "conflict-inaudible";
    public const string ConflictAudible = "conflict-audible";
    public const string OneSidedAudible = "one-sided-audible";
    public const string PhaseInversion = "phase-inversion";
    public const string DropoutDetected = "dropout-detected";
    public const string ClippingIntroduced = "clipping-introduced";
    public const string MergedStemMissing = "merged-stem-missing";
    public const string MergedDiffersFromChosenSide = "merged-differs-from-chosen-side";
    public const string CollateralChange = "collateral-change";
    public const string PreviewUnsupported = "preview-unsupported";
    public const string StemsMissing = "stems-missing";
    public const string StemsStale = "stems-stale";
    public const string ScopeUnresolved = "ScopeUnresolved";
    public const string ScopeLimit = "ScopeLimit";
}

/// <summary>One verification finding: a machine-readable code, the sentence and its weight.</summary>
public sealed record VerificationFinding(
    string Code,
    string Message,
    VerificationSeverity Severity = VerificationSeverity.Warning,
    string? ScopeId = null,
    string? Side = null);

/// <summary>Which merge outcome a verification scope checks.</summary>
public enum VerificationScopeKind
{
    /// <summary>One conflict that needs a decision.</summary>
    Conflict,

    /// <summary>One auto-resolution that already chose a side.</summary>
    AutoResolved,

    /// <summary>A session-wide scope covering every timeline track.</summary>
    Session,
}

/// <summary>
/// One acoustic verification scope: the tracks and time window the audio evidence is read from.
/// <see cref="StartSeconds"/> and <see cref="EndSeconds"/> already include the configured padding.
/// </summary>
public sealed record VerificationScope(
    string ScopeId,
    string? ConflictId,
    VerificationScopeKind Kind,
    IReadOnlyList<EntityId> TrackIds,
    string TrackLabel,
    double StartSeconds,
    double EndSeconds,
    bool RequiresAudibleCheck = true);

/// <summary>The scopes built for one merge plus the findings scope building produced.</summary>
public sealed record ScopeBuildResult(
    IReadOnlyList<VerificationScope> Scopes,
    IReadOnlyList<VerificationFinding> Findings);

/// <summary>
/// Timeline projections of the four sides. When omitted the verification service derives them
/// from the side bytes with the format adapter; callers that already lifted the sides may pass
/// them in directly.
/// </summary>
public sealed record VerificationTimelines(
    TimelineProjection? Base = null,
    TimelineProjection? Ours = null,
    TimelineProjection? Theirs = null,
    TimelineProjection? Merged = null);

/// <summary>The four audio sides a verification compares.</summary>
public enum AudioSide
{
    Base,
    Ours,
    Theirs,
    Merged,
}

/// <summary>Tokens and the fixed order of <see cref="AudioSide"/>.</summary>
public static class AudioSides
{
    /// <summary>Base, ours, theirs, merged — the order sides are resolved in.</summary>
    public static IReadOnlyList<AudioSide> Ordered { get; } =
        [AudioSide.Base, AudioSide.Ours, AudioSide.Theirs, AudioSide.Merged];

    public static string ToToken(this AudioSide side)
    {
        return side switch
        {
            AudioSide.Base => "base",
            AudioSide.Ours => "ours",
            AudioSide.Theirs => "theirs",
            AudioSide.Merged => "merged",
            _ => throw new ArgumentOutOfRangeException(nameof(side), side, "Unknown audio side."),
        };
    }

    public static bool TryParse(string? text, out AudioSide side)
    {
        side = AudioSide.Base;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        foreach (var candidate in Ordered)
        {
            if (string.Equals(candidate.ToToken(), text.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                side = candidate;
                return true;
            }
        }

        return false;
    }
}

/// <summary>
/// The audio resolved for one side of one scope. <see cref="Trusted"/> is true only for stem and
/// plugin-render sources; preview renders are approximate and never count as trusted evidence.
/// </summary>
public sealed record SideAudio(
    AudioSide Side,
    AudioBuffer? Buffer,
    bool Trusted,
    string? Source,
    string? Reason = null)
{
    public bool Available => Buffer is not null;

    public static SideAudio Missing(AudioSide side, string? reason = null)
    {
        return new SideAudio(side, null, Trusted: false, Source: null, reason);
    }
}

/// <summary>Everything verification established for one scope.</summary>
public sealed record ScopeVerificationResult
{
    public required VerificationScope Scope { get; init; }

    public IReadOnlyList<SideAudio> Sides { get; init; } = [];

    public DeltaAnalysis? OursVsBase { get; init; }

    public DeltaAnalysis? TheirsVsBase { get; init; }

    public DeltaAnalysis? OursVsTheirs { get; init; }

    /// <summary>Merged stem (post-bounce) against the side the merge chose for this scope.</summary>
    public DeltaAnalysis? MergedVsExpected { get; init; }

    /// <summary>Side the merged render is expected to match: <c>base</c>, <c>ours</c> or <c>theirs</c>.</summary>
    public string? ExpectedSource { get; init; }

    /// <summary>Where the primary audio for this scope came from (<c>stem:renderer</c>, <c>preview</c>, <c>plugin-render</c>).</summary>
    public string? Source { get; init; }

    public bool Trusted { get; init; }

    public DeltaClassification Classification { get; init; } = DeltaClassification.Incomparable;

    public IReadOnlyList<string> Findings { get; init; } = [];

    public IReadOnlyList<string> Reasons { get; init; } = [];

    public SideAudio? Side(AudioSide side)
    {
        foreach (var sideAudio in Sides)
        {
            if (sideAudio.Side == side)
            {
                return sideAudio;
            }
        }

        return null;
    }
}

/// <summary>The complete outcome of one verification run, including evidence and the report path.</summary>
public sealed record AcousticVerificationSummary
{
    public VerificationVerdict Verdict { get; init; } = VerificationVerdict.PendingNoAudio;

    public IReadOnlyList<ScopeVerificationResult> Scopes { get; init; } = [];

    public IReadOnlyList<VerificationFinding> Findings { get; init; } = [];

    /// <summary>Largest null-test residual RMS (dBFS) observed between ours and theirs across scopes.</summary>
    public double? MaxDifferenceDb { get; init; }

    public string? ReportPath { get; init; }

    public IReadOnlyList<string> Notes { get; init; } = [];

    /// <summary>The compact summary persisted on <see cref="MergeState.Verification"/>.</summary>
    public VerificationSummary ToSummary()
    {
        var notes = Notes.Count > 0
            ? string.Join(" ", Notes)
            : Findings.Count > 0
                ? string.Join("; ", Findings.Select(static finding => finding.Code).Distinct(StringComparer.Ordinal))
                : null;
        return new VerificationSummary(Verdict, MaxDifferenceDb, string.IsNullOrEmpty(notes) ? null : notes);
    }
}

/// <summary>
/// One acoustic pre-decision: a conflict resolved from trusted audio evidence before the merge
/// result is emitted. <see cref="OptionId"/> is the resolution option (<c>ours</c> or
/// <c>theirs</c>) and <see cref="EvidenceRefs"/> the acoustic scopes that back it.
/// </summary>
public sealed record AcousticAutoResolution(
    string ConflictId,
    string OptionId,
    string RuleId,
    string ChosenSource,
    string Detail,
    IReadOnlyList<string> EvidenceRefs,
    EntityId Entity,
    string? Field);