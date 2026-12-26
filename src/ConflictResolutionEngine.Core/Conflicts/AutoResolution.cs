using System.Text.Json.Serialization;
using ConflictResolutionEngine.Core.Model;

namespace ConflictResolutionEngine.Core.Conflicts;

/// <summary>Which step produced an auto-resolution: the merge engine itself or acoustic evidence.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<AutoResolutionOrigin>))]
public enum AutoResolutionOrigin
{
    /// <summary>Rules applied inside the three-way merge engine (coverage, policy, cosmetic).</summary>
    Merge,

    /// <summary>Trusted audio-equivalence evidence from the verification pillar.</summary>
    AcousticEquivalence,
}

/// <summary>
/// One automatic resolution rule that fired during merge, recorded for audit and reporting.
/// <see cref="Origin"/> names the pillar that produced it and <see cref="EvidenceRefs"/> the
/// acoustic verification scopes that back the decision.
/// </summary>
public sealed record AutoResolution(
    string RuleId,
    EntityId Entity,
    string? Field,
    string ChosenSource,
    string? Detail = null)
{
    public AutoResolutionOrigin Origin { get; init; } = AutoResolutionOrigin.Merge;

    /// <summary>Acoustic scope ids that back an <see cref="AutoResolutionOrigin.AcousticEquivalence"/> decision.</summary>
    public IReadOnlyList<string> EvidenceRefs { get; init; } = [];
}
