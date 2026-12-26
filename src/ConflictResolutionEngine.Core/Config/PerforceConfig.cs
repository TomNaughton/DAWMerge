namespace ConflictResolutionEngine.Core.Config;

/// <summary>Perforce integration options.</summary>
public sealed record PerforceConfig
{
    public string P4Executable { get; init; } = "p4";

    public int TimeoutSeconds { get; init; } = 30;

    public bool TriggerEnabled { get; init; }

    /// <summary>
    /// When <c>resolve --apply --p4-accept</c> writes the final file for a Perforce state, call
    /// <c>p4 resolve -ay &lt;file&gt;</c> so the submit is unblocked (default on).
    /// </summary>
    public bool AcceptYoursAfterApply { get; init; } = true;

    /// <summary>Reserved: use the documented <c>P4MERGE</c> environment hook once verified.</summary>
    public bool UseMergeTool { get; init; }

    public static PerforceConfig Default { get; } = new();
}
