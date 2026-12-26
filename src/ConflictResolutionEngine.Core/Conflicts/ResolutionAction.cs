namespace ConflictResolutionEngine.Core.Conflicts;

/// <summary>
/// How a conflict resolution option changes the default merge result.
/// </summary>
public enum ResolutionAction
{
    /// <summary>Apply our side (already the default for a conflicted merge).</summary>
    TakeOurs,

    /// <summary>Apply their side.</summary>
    TakeTheirs,

    /// <summary>Restore the base version.</summary>
    TakeBase,

    /// <summary>Keep both added entities (only valid for <see cref="ConflictKind.AddAdd"/>).</summary>
    KeepBoth,

    /// <summary>Use the merged plugin-state blob produced by the plugin-state hook.</summary>
    TakeMergedPluginState,

    /// <summary>Use the option's custom field value.</summary>
    TakeCustomValue,

    /// <summary>Keep the merged result as emitted and accept the reported finding.</summary>
    AcceptMerged,
}
