using DAWMerge.Core.Abstractions;

namespace DAWMerge.Core.Conflicts;

/// <summary>
/// Plugin-state evidence attached to a plugin-state conflict: the hook outcome, any merged blob and
/// the issue/decision lists reported by <see cref="IPluginStateMergeHook"/>.
/// </summary>
public sealed record PluginStateEvidence(
    string? Method = null,
    byte[]? MergedBlob = null,
    PluginStateMergeEvidence? Evidence = null,
    IReadOnlyList<PluginStateMergeIssue>? Issues = null,
    IReadOnlyList<ParameterDecision>? Decisions = null);
