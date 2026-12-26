namespace ConflictResolutionEngine.Cli;

/// <summary>Exit codes shared by every <c>dawmerge</c> verb.</summary>
public static class ExitCodes
{
    /// <summary>Clean success (also used for informational commands and textconv).</summary>
    public const int Success = 0;

    /// <summary>Merge conflicts, verification failures or a failed self-check.</summary>
    public const int ConflictsOrFailed = 1;

    /// <summary>Invalid command line, missing required option or a format mismatch.</summary>
    public const int UsageError = 2;

    /// <summary>Unsupported or corrupt project input.</summary>
    public const int UnsupportedOrCorrupt = 3;
}
