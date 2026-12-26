using ConflictResolutionEngine.PluginState.Clap;

namespace ConflictResolutionEngine.Engine;

/// <summary>One note of the instrument render stimulus.</summary>
public sealed record TestStimulusNote(double StartSeconds, double DurationSeconds, int Pitch, int Velocity);

/// <summary>
/// The deterministic render stimulus of the CLAP render probe, as the engine sees it: a fixed
/// effect signal (0.25 s of silence, then 1.75 s of a 1 kHz sine at −18 dBFS RMS plus xorshift
/// noise seeded <see cref="NoiseSeed"/>) and a fixed three-note instrument phrase (48 at 0.1 s,
/// 55 at 0.6 s, 60 at 1.1 s, 0.4 s each, velocity 100). The definitions live once, in
/// <see cref="ClapRenderStimulus"/>, so the worker and the engine can never drift apart; nothing
/// here reads a clock or a random source.
/// </summary>
public static class TestStimulus
{
    public const string Effect = ClapRenderStimulus.Effect;
    public const string Instrument = ClapRenderStimulus.Instrument;
    public const double DefaultSeconds = ClapRenderStimulus.DefaultSeconds;
    public const int DefaultSampleRate = ClapRenderStimulus.DefaultSampleRate;
    public const double EffectSilenceSeconds = ClapRenderStimulus.EffectSilenceSeconds;
    public const double SineFrequencyHz = ClapRenderStimulus.SineFrequencyHz;
    public const double SineRmsDbfs = ClapRenderStimulus.SineRmsDbfs;
    public const uint NoiseSeed = ClapRenderStimulus.NoiseSeed;
    public const double NoiseAmplitude = ClapRenderStimulus.NoiseAmplitude;
    public const int Velocity = ClapRenderStimulus.Velocity;

    /// <summary>The instrument stimulus notes, in time order.</summary>
    public static IReadOnlyList<TestStimulusNote> InstrumentNotes { get; } =
    [
        .. ClapRenderStimulus.InstrumentNotes.Select(static note =>
            new TestStimulusNote(note.StartSeconds, note.DurationSeconds, note.Pitch, note.Velocity)),
    ];

    public static bool IsKnown(string? stimulus)
    {
        return ClapRenderStimulus.IsKnown(stimulus);
    }

    /// <summary>The mono float input signal for a stimulus of <paramref name="seconds"/>.</summary>
    public static float[] BuildInput(string stimulus, int sampleRate, double seconds)
    {
        return ClapRenderStimulus.BuildInput(
            stimulus,
            sampleRate,
            ClapRenderStimulus.FramesFor(seconds, sampleRate));
    }

    /// <summary>The note-on/note-off events of the instrument stimulus over <paramref name="seconds"/>.</summary>
    public static IReadOnlyList<(long Frame, bool IsNoteOn, int Pitch, double Velocity)> NoteEvents(int sampleRate, double seconds)
    {
        return ClapRenderStimulus.NoteEvents(
            sampleRate,
            0,
            ClapRenderStimulus.FramesFor(seconds, sampleRate));
    }
}