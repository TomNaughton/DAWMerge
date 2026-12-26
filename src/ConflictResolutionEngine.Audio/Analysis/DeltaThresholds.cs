using ConflictResolutionEngine.Core.Config;

namespace ConflictResolutionEngine.Audio.Analysis;

/// <summary>
/// Every numeric threshold the acoustic classifier uses. Thresholds live here only; callers feed
/// the values from <see cref="AudioConfig"/> through <see cref="FromAudioConfig"/>.
/// </summary>
public sealed record DeltaThresholds
{
    public static DeltaThresholds Default { get; } = new();

    /// <summary>Loudness difference at or below which two renders are inaudibly different (LU).</summary>
    public double InaudibleLoudnessDeltaLufs { get; init; } = 0.1;

    /// <summary>Loudness difference above which a render is audible (LU).</summary>
    public double AudibleLoudnessDeltaLufs { get; init; } = 1.0;

    /// <summary>Loudness difference above which a render is a major change (LU).</summary>
    public double MajorLoudnessDeltaLufs { get; init; } = 3.0;

    /// <summary>Band energy difference at or below which a band counts as unchanged (dB).</summary>
    public double InaudibleBandDeltaDb { get; init; } = 0.1;

    /// <summary>Band energy difference above which a render is audible (dB).</summary>
    public double AudibleBandDeltaDb { get; init; } = 1.5;

    /// <summary>Residual RMS at or below which the null test is a full cancellation (dBFS).</summary>
    public double InaudibleResidualRmsDbfs { get; init; } = -60.0;

    public static DeltaThresholds FromAudioConfig(AudioConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        return Default with { InaudibleResidualRmsDbfs = config.NullTestThresholdDb };
    }
}
