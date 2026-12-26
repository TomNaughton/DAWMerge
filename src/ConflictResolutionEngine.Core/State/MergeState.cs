using System.Text.Json.Serialization;
using ConflictResolutionEngine.Core.Conflicts;
using ConflictResolutionEngine.Core.Model;

namespace ConflictResolutionEngine.Core.State;

public static class VcsKinds
{
    public const string None = "none";
    public const string Git = "git";
    public const string Perforce = "p4";
}

[JsonConverter(typeof(JsonStringEnumConverter<MergeStateStatus>))]
public enum MergeStateStatus
{
    Clean,
    AutoResolved,
    Conflicted,
    Failed,
}

[JsonConverter(typeof(JsonStringEnumConverter<VerificationVerdict>))]
public enum VerificationVerdict
{
    Verified,
    VerifiedWithWarnings,
    Failed,
    PendingNoAudio,
}

public sealed record SideFingerprints(ContentHash Base, ContentHash Ours, ContentHash Theirs);

public sealed record ConflictStateRecord(
    string Id,
    string Kind,
    EntityId Entity,
    string? Field = null,
    string? ResolutionOptionId = null,
    string? ResolutionAction = null);

public sealed record AutoResolutionRecord(
    string RuleId,
    EntityId Entity,
    string? Field,
    string ChosenSource,
    string? Detail = null)
{
    /// <summary>Which pillar produced the auto-resolution (merge engine or acoustic evidence).</summary>
    public AutoResolutionOrigin Origin { get; init; } = AutoResolutionOrigin.Merge;

    /// <summary>Acoustic scope ids that back an acoustic-equivalence auto-resolution.</summary>
    public IReadOnlyList<string> EvidenceRefs { get; init; } = [];
}

public sealed record MergeStateStats(
    int AddedEntities = 0,
    int RemovedEntities = 0,
    int ModifiedEntities = 0,
    int MovedEntities = 0,
    int FieldsMerged = 0,
    int ConflictCount = 0,
    int AutoResolutionCount = 0);

public sealed record VerificationSummary(
    VerificationVerdict Verdict,
    double? MaxDifferenceDb = null,
    string? Notes = null);

/// <summary>
/// Persistent merge state stored under <c>&lt;stateDir&gt;/&lt;id&gt;/state.json</c>. Timestamps live only
/// here and in reports, never in project output bytes.
/// </summary>
public sealed record MergeState
{
    public int SchemaVersion { get; init; } = 1;

    public StateId Id { get; init; }

    public string ProjectPath { get; init; } = string.Empty;

    public string FormatId { get; init; } = string.Empty;

    public string ToolVersion { get; init; } = string.Empty;

    public DateTimeOffset CreatedAtUtc { get; init; }

    public SideFingerprints? Sides { get; init; }

    public MergeStateStatus Status { get; init; } = MergeStateStatus.Clean;

    public IReadOnlyList<ConflictStateRecord> Conflicts { get; init; } = [];

    public IReadOnlyList<AutoResolutionRecord> AutoResolutions { get; init; } = [];

    public IReadOnlyList<DecisionRecord> Decisions { get; init; } = [];

    public MergeStateStats? Stats { get; init; }

    public VerificationSummary? Verification { get; init; }

    public ContentHash? PartialMergedHash { get; init; }

    public ContentHash? FinalMergedHash { get; init; }

    public bool Applied { get; init; }

    public string Vcs { get; init; } = VcsKinds.None;

    public string? VcsFile { get; init; }

    public string? ErrorCode { get; init; }

    public string? ErrorMessage { get; init; }

    public IReadOnlyList<string> Warnings { get; init; } = [];
}
