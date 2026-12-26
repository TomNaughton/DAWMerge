namespace ConflictResolutionEngine.Core.Config;

/// <summary>HTML report options.</summary>
public sealed record ReportConfig
{
    public bool IncludeAudio { get; init; } = true;

    public bool EmbedAudioAsDataUri { get; init; } = true;

    public string? OutputDirectory { get; init; }

    /// <summary>Upper bound on the number of audio snippets embedded as data URIs in one report.</summary>
    public int MaxEmbeddedSnippets { get; init; } = 8;

    public static ReportConfig Default { get; } = new();
}
