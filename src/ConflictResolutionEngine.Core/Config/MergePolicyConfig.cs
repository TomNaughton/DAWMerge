using ConflictResolutionEngine.Core.Model;

namespace ConflictResolutionEngine.Core.Config;

/// <summary>
/// A merge policy rule. <see cref="Match"/> uses the policy glob syntax: <c>/</c> separates segments,
/// <c>**</c> matches zero or more segments, <c>*</c> matches within one segment, <c>[Kind]</c> matches
/// a segment whose entity kind is <c>Kind</c>, and an optional <c>#fieldGlob</c> after the last segment
/// matches the field name, for example <c>tracks/[Track]/devices/[Device]#plugin.state</c>.
/// </summary>
public sealed record MergePolicyRuleConfig(string Match, MergeStrategy Strategy, int Priority = 0);

/// <summary>Merge policy options.</summary>
public sealed record MergePolicyConfig
{
    public IReadOnlyList<MergePolicyRuleConfig> Rules { get; init; } = [];

    public bool AllowSequenceMerge { get; init; } = true;

    public bool AllowAudioEquivalence { get; init; }

    public static MergePolicyConfig Default { get; } = new();
}
