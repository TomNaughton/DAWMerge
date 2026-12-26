namespace ConflictResolutionEngine.PluginState.Clap;

/// <summary>One MIDI note of the instrument render stimulus.</summary>
public sealed record ClapStimulusNote(double StartSeconds, double DurationSeconds, int Pitch, int Velocity);

/// <summary>
/// The deterministic render stimulus of the CLAP render probe — the single definition used by the
/// worker (<see cref="ClapProbeSession.Render(string, double, int)"/>) and by the engine's
/// <c>TestStimulus</c>. The effect stimulus is 0.25 s of silence followed by 1.75 s of a 1 kHz sine
/// at −18 dBFS RMS plus deterministic xorshift noise (seed <see cref="NoiseSeed"/>); the instrument
/// stimulus feeds silence and note-ons 48 (C3) at 0.1 s, 55 at 0.6 s and 60 at 1.1 s, 0.4 s each,
/// velocity 100. Nothing here reads a clock or a random source.
/// </summary>
public static class ClapRenderStimulus
{
    public const string Effect = "effect";
    public const string Instrument = "instrument";
    public const double DefaultSeconds = 2.0;
    public const int DefaultSampleRate = 48000;
    public const double EffectSilenceSeconds = 0.25;
    public const double SineFrequencyHz = 1000.0;
    public const double SineRmsDbfs = -18.0;
    public const uint NoiseSeed = 0xD4Au;
    public const double NoiseAmplitude = 0.004;
    public const int Velocity = 100;
    public const double VelocityNormalized = Velocity / 127.0;

    /// <summary>The instrument stimulus notes, in time order.</summary>
    public static IReadOnlyList<ClapStimulusNote> InstrumentNotes { get; } =
    [
        new(0.1, 0.4, 48, Velocity),
        new(0.6, 0.4, 55, Velocity),
        new(1.1, 0.4, 60, Velocity),
    ];

    public static bool IsKnown(string? stimulus)
    {
        return string.Equals(stimulus, Effect, StringComparison.Ordinal)
            || string.Equals(stimulus, Instrument, StringComparison.Ordinal);
    }

    public static long FramesFor(double seconds, int sampleRate)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(sampleRate);
        if (!double.IsFinite(seconds) || seconds <= 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(seconds), seconds, "Stimulus duration must be positive.");
        }

        return (long)Math.Round(seconds * sampleRate);
    }

    /// <summary>
    /// Builds the mono float input signal of one stimulus: the effect signal for
    /// <see cref="Effect"/> and silence for <see cref="Instrument"/> (which is driven by note
    /// events, not audio).
    /// </summary>
    public static float[] BuildInput(string stimulus, int sampleRate, long frameCount)
    {
        ArgumentException.ThrowIfNullOrEmpty(stimulus);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(sampleRate);
        ArgumentOutOfRangeException.ThrowIfNegative(frameCount);
        if (!IsKnown(stimulus))
        {
            throw new ArgumentException($"Unknown render stimulus '{stimulus}'. Expected 'effect' or 'instrument'.", nameof(stimulus));
        }

        var samples = new float[frameCount];
        if (!string.Equals(stimulus, Effect, StringComparison.Ordinal))
        {
            return samples;
        }

        var sineAmplitude = Math.Pow(10.0, SineRmsDbfs / 20.0) * Math.Sqrt(2.0);
        var silenceFrames = (long)Math.Round(EffectSilenceSeconds * sampleRate);
        var state = NoiseSeed == 0 ? 0x9E3779B9u : NoiseSeed;
        for (long frame = 0; frame < frameCount; frame++)
        {
            if (frame < silenceFrames)
            {
                // So the xorshift stream is the same sequence the silence block would produce.
                NextUnit(ref state);
                continue;
            }

            var t = frame / (double)sampleRate;
            var sine = sineAmplitude * Math.Sin(2.0 * Math.PI * SineFrequencyHz * t);
            var noise = ((NextUnit(ref state) * 2.0) - 1.0) * NoiseAmplitude;
            samples[frame] = (float)(sine + noise);
        }

        return samples;
    }

    /// <summary>
    /// The note events of the instrument stimulus that fall inside
    /// <c>[startFrame, startFrame + frameCount)</c>: note-ons and note-offs with sample-accurate
    /// offsets relative to the block start.
    /// </summary>
    public static IReadOnlyList<(long Frame, bool IsNoteOn, int Pitch, double Velocity)> NoteEvents(
        int sampleRate,
        long startFrame,
        long frameCount)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(sampleRate);
        var events = new List<(long Frame, bool IsNoteOn, int Pitch, double Velocity)>();
        foreach (var note in InstrumentNotes)
        {
            var onFrame = (long)Math.Round(note.StartSeconds * sampleRate);
            var offFrame = (long)Math.Round((note.StartSeconds + note.DurationSeconds) * sampleRate);
            var velocity = note.Velocity / 127.0;
            if (onFrame >= startFrame && onFrame < startFrame + frameCount)
            {
                events.Add((onFrame, true, note.Pitch, velocity));
            }

            if (offFrame >= startFrame && offFrame < startFrame + frameCount)
            {
                events.Add((offFrame, false, note.Pitch, velocity));
            }
        }

        events.Sort(static (left, right) => left.Frame.CompareTo(right.Frame));
        return events;
    }

    private static double NextUnit(ref uint state)
    {
        state ^= state << 13;
        state ^= state >> 17;
        state ^= state << 5;
        return (state >> 8) * (1.0 / 16777216.0);
    }
}