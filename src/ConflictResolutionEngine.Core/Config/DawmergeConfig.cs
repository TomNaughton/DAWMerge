namespace ConflictResolutionEngine.Core.Config;

/// <summary>Complete dawmerge configuration with defaults for every section.</summary>
public sealed record DawmergeConfig
{
    public AdaptersConfig Adapters { get; init; } = AdaptersConfig.Default;

    public MergePolicyConfig MergePolicy { get; init; } = MergePolicyConfig.Default;

    public PluginProbeConfig PluginProbe { get; init; } = PluginProbeConfig.Default;

    public AudioConfig Audio { get; init; } = AudioConfig.Default;

    public DriverConfig Driver { get; init; } = DriverConfig.Default;

    public PerforceConfig Perforce { get; init; } = PerforceConfig.Default;

    public ReportConfig Report { get; init; } = ReportConfig.Default;

    public static DawmergeConfig Default { get; } = new();
}
