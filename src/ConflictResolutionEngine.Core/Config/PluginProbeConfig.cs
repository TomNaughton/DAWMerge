namespace ConflictResolutionEngine.Core.Config;

public enum PluginProbeMode
{
    Off,
    Allowlist,
}

/// <summary>
/// Maps a device display path (glob) to a CLAP plugin id and binary path when the project file does
/// not carry the binary path itself (for example a DAWproject <c>ClapPlugin</c>).
/// </summary>
public sealed record PluginProbeBindingConfig
{
    public string DeviceMatch { get; init; } = string.Empty;

    public string? PluginId { get; init; }

    public string? BinaryPath { get; init; }
}

/// <summary>
/// Plugin probe settings. The probe is off by default; when enabled only allowlisted plugins in OS
/// plugin directories may run, always in a killable child process with a timeout. Bindings map
/// devices whose lifted identity lacks a plugin binary path to an allowlistable binary.
/// </summary>
public sealed record PluginProbeConfig
{
    public PluginProbeMode Mode { get; init; } = PluginProbeMode.Off;

    public IReadOnlyList<string> AllowedPlugins { get; init; } = [];

    public int TimeoutSeconds { get; init; } = 10;

    public long MaxStateBytes { get; init; } = 64L * 1024 * 1024;

    public bool AllowResynthesis { get; init; }

    public IReadOnlyList<PluginProbeBindingConfig> Bindings { get; init; } = [];

    public static PluginProbeConfig Default { get; } = new();
}
