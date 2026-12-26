using ConflictResolutionEngine.Core.Model;

namespace ConflictResolutionEngine.Core.Conflicts;

/// <summary>
/// Kinds of conflict the merge engine can emit. Every kind blocks a clean merge until resolved.
/// </summary>
public enum ConflictKind
{
    FieldValue,
    DeleteModify,
    AddAdd,
    Reorder,
    MoveMove,
    ParentChange,
    ReferenceIntegrity,
    OpaqueChange,
    PluginOpaqueState,
    PluginResidualState,
    PluginNonParametric,
    UnsupportedEntity,

    /// <summary>
    /// Acoustic verification failed for an emitted merge: the merged render contradicts the chosen
    /// side or changed something outside every verified scope. Options are <c>accept-merged</c>
    /// (keep the merged result and accept the finding), <c>ours</c> and <c>theirs</c>.
    /// </summary>
    AcousticVerification,
}

/// <summary>
/// An unresolved or resolved merge conflict. Conflicts never choose a value themselves: the merge
/// engine emits <see cref="OursValue"/> (or our side) for unresolved conflicts and records the
/// chosen <see cref="Resolution"/> once a decision is applied.
/// </summary>
public sealed record Conflict(
    string Id,
    ConflictKind Kind,
    EntityId Entity,
    string? Field,
    string EntityKey,
    string Explanation,
    IReadOnlyList<ResolutionOption> Options,
    AcousticScope? AcousticScope = null,
    FieldValue? BaseValue = null,
    FieldValue? OursValue = null,
    FieldValue? TheirsValue = null,
    PluginStateEvidence? PluginState = null,
    ConflictResolution? Resolution = null)
{
    public bool IsResolved => Resolution is not null;

    public ResolutionOption? FindOption(string optionId)
    {
        foreach (var option in Options)
        {
            if (string.Equals(option.Id, optionId, StringComparison.Ordinal))
            {
                return option;
            }
        }

        return null;
    }

    /// <summary>Returns this conflict with <see cref="Resolution"/> set.</summary>
    public Conflict Resolve(ConflictResolution resolution)
    {
        ArgumentNullException.ThrowIfNull(resolution);
        return this with { Resolution = resolution };
    }
}
