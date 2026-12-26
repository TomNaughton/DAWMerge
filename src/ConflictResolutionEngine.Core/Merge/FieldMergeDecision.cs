using ConflictResolutionEngine.Core.Abstractions;
using ConflictResolutionEngine.Core.Conflicts;
using ConflictResolutionEngine.Core.Model;

namespace ConflictResolutionEngine.Core.Merge;

/// <summary>
/// Outcome of merging one field: the chosen value, the side/source it came from, the auto-resolution
/// rule id (when a policy or plugin rule fired) and the conflict (when the merge could not decide).
/// Unresolved conflicts carry our side as <see cref="Value"/>.
/// </summary>
public sealed record FieldMergeDecision(
    FieldValue? Value,
    string Source,
    string? RuleId,
    Conflict? Conflict = null,
    PluginStateMergeResult? PluginResult = null)
{
    public bool IsConflict => Conflict is not null;
}

/// <summary>Source labels used by <see cref="FieldMergeDecision.Source"/>.</summary>
public static class MergeSources
{
    public const string Ours = "ours";
    public const string Theirs = "theirs";
    public const string Base = "base";
    public const string Unchanged = "unchanged";
    public const string Merged = "merged";
}
