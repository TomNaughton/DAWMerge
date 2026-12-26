namespace ConflictResolutionEngine.Core.Model;

/// <summary>
/// Unit of a numeric field value. Serialized in camelCase (for example <c>linearGain</c>).
/// </summary>
public enum ValueUnit
{
    None,
    LinearGain,
    Decibels,
    Beats,
    Seconds,
    Hertz,
    Percent,
    Semitones,
    MidiPitch,
    Tempo,
    Ratio,
}
