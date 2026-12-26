namespace ConflictResolutionEngine.Core.Config;

/// <summary>Adapter options: formats disabled for this repository and extra opaque-format globs.</summary>
public sealed record AdaptersConfig
{
    public IReadOnlyList<string> DisabledFormats { get; init; } = [];

    public IReadOnlyList<string> OpaqueGlobs { get; init; } = [];

    public static AdaptersConfig Default { get; } = new();
}
