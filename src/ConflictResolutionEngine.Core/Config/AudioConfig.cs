namespace ConflictResolutionEngine.Core.Config;

/// <summary>Audio source modes accepted by <see cref="AudioConfig.Mode"/>.</summary>
public static class AudioModes
{
    /// <summary>Stems only (the default): rendered track stems are the only audio source.</summary>
    public const string Stems = "stems";

    /// <summary>Stems plus deterministic preview renders of the timeline for sides without stems.</summary>
    public const string StemsAndPreview = "stems+preview";

    public static bool TryParse(string? text, out string mode)
    {
        mode = Stems;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var candidate = text.Trim();
        if (string.Equals(candidate, Stems, StringComparison.OrdinalIgnoreCase))
        {
            mode = Stems;
            return true;
        }

        if (string.Equals(candidate, StemsAndPreview, StringComparison.OrdinalIgnoreCase))
        {
            mode = StemsAndPreview;
            return true;
        }

        return false;
    }
}

/// <summary>Audio analysis, verification and preview rendering options.</summary>
public sealed record AudioConfig
{
    public int SampleRate { get; init; } = 48000;

    public int BitDepth { get; init; } = 24;

    public double NullTestThresholdDb { get; init; } = -60.0;

    public bool GenerateSnippets { get; init; } = true;

    public double SnippetSeconds { get; init; } = 12.0;

    /// <summary>Upper bound on the number of WAV snippet files written for one merge state.</summary>
    public int MaxSnippets { get; init; } = 64;

    /// <summary>Audio source mode: <c>stems</c> (default) or <c>stems+preview</c>.</summary>
    public string Mode { get; init; } = AudioModes.Stems;

    /// <summary>Run the preview invariant checker when preview audio is enabled (default on).</summary>
    public bool EnablePreviewInvariants { get; init; } = true;

    /// <summary>
    /// Explicit opt-in for acoustic equivalence auto-resolutions. Even when set, a conflict is only
    /// auto-resolved when its audio evidence comes from trusted sources (stems or CLAP renders,
    /// never preview) and the conflict is acoustic-sensitive (never structural).
    /// </summary>
    public bool AutoResolveAudioEquivalent { get; init; }

    /// <summary>Upper bound on acoustic verification scopes produced for one verification run.</summary>
    public int MaxScopes { get; init; } = 32;

    /// <summary>Seconds added before and after a scope's window.</summary>
    public double ScopePaddingSeconds { get; init; } = 1.0;

    /// <summary>Opt-in CLAP render probe: renders each side's plugin state through the plugin.</summary>
    public bool PluginRender { get; init; }

    /// <summary>Seconds rendered by the CLAP render probe.</summary>
    public double PluginRenderSeconds { get; init; } = 2.0;

    public static AudioConfig Default { get; } = new();

    public bool PreviewEnabled => string.Equals(Mode, AudioModes.StemsAndPreview, StringComparison.OrdinalIgnoreCase);
}
