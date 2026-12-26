namespace ConflictResolutionEngine.Core.Config;

public enum DriverFallback
{
    Ours,
    Binary,
}

/// <summary>Git merge driver options.</summary>
public sealed record DriverConfig
{
    public DriverFallback Fallback { get; init; } = DriverFallback.Ours;

    public bool RunVerification { get; init; }

    public bool AllowPluginProbe { get; init; }

    public bool WriteReport { get; init; } = true;

    public static DriverConfig Default { get; } = new();
}
