using ConflictResolutionEngine.Audio.Analysis;
using ConflictResolutionEngine.Core.State;

namespace ConflictResolutionEngine.Audio.Report;

/// <summary>One conflict row of the report model: identity, kind, path, options and resolution.</summary>
public sealed record AcousticConflictEntry(
    string Id,
    string Kind,
    string Path,
    string? Field,
    IReadOnlyList<string> Options,
    string? Resolution,
    string? Explanation = null);

/// <summary>The time window an acoustic scope covers, in seconds.</summary>
public sealed record AcousticWindow(double StartSeconds, double EndSeconds)
{
    public double DurationSeconds => EndSeconds - StartSeconds;
}

/// <summary>Per-side evidence for one scope: classification plus the headline measurements.</summary>
public sealed record AcousticSideMetrics
{
    public string Side { get; init; } = string.Empty;

    /// <summary>Where the audio came from: <c>stem:&lt;renderer&gt;</c>, <c>preview</c> or <c>plugin-render</c>.</summary>
    public string? Source { get; init; }

    public bool Available { get; init; }

    /// <summary>Null-test residual RMS against the reference side, in dBFS.</summary>
    public double? ResidualRmsDbfs { get; init; }

    /// <summary>Integrated loudness, in LUFS.</summary>
    public double? LoudnessLufs { get; init; }

    /// <summary>True peak, in dBTP.</summary>
    public double? TruePeakDbtp { get; init; }

    public DeltaClassification? Classification { get; init; }
}

/// <summary>
/// One acoustic verification scope as it appears in the report: window, track, per-side metrics,
/// classification, reasons and findings. Produced by the verification pillar and rendered here.
/// </summary>
public sealed record AcousticScopeResult
{
    public string ScopeId { get; init; } = string.Empty;

    public string? ConflictId { get; init; }

    public string Track { get; init; } = string.Empty;

    public AcousticWindow Window { get; init; } = new(0.0, 0.0);

    public IReadOnlyList<AcousticSideMetrics> Sides { get; init; } = [];

    public DeltaClassification Classification { get; init; } = DeltaClassification.Incomparable;

    public IReadOnlyList<string> Reasons { get; init; } = [];

    public IReadOnlyList<string> Findings { get; init; } = [];

    /// <summary>Band-energy comparison of the two primary sides, when a spectrum was computed.</summary>
    public SpectrumResult? Spectrum { get; init; }
}

/// <summary>One snippet entry: which scope and side it plays, its file name and optional data URI.</summary>
public sealed record AcousticSnippetEntry(string ScopeId, string Side, string File, string? DataUri = null);

/// <summary>
/// Everything the offline HTML report renders and embeds as JSON: identity, verdict, conflicts,
/// acoustic scopes, snippets and free-form notes. JSON-serialisable with the camelCase context.
/// </summary>
public sealed record AcousticReportModel
{
    public const int CurrentSchemaVersion = 1;

    public int SchemaVersion { get; init; } = CurrentSchemaVersion;

    public string StateId { get; init; } = string.Empty;

    public string ProjectPath { get; init; } = string.Empty;

    public DateTimeOffset GeneratedAtUtc { get; init; }

    public string ToolVersion { get; init; } = string.Empty;

    public VerificationVerdict? Verdict { get; init; }

    public IReadOnlyList<AcousticConflictEntry> Conflicts { get; init; } = [];

    public IReadOnlyList<AcousticScopeResult> Scopes { get; init; } = [];

    public IReadOnlyList<AcousticSnippetEntry> Snippets { get; init; } = [];

    public IReadOnlyList<string> Notes { get; init; } = [];
}
