using ConflictResolutionEngine.Audio.Wav;
using ConflictResolutionEngine.Core.Model;

namespace ConflictResolutionEngine.Audio.Render;

/// <summary>Options of the synthetic tone synth. Defaults are the plan values (amplitude 0.2, 5 ms attack, 250 ms decay).</summary>
public sealed record ToneSynthOptions
{
    public int SampleRate { get; init; } = 48000;

    public double Amplitude { get; init; } = 0.2;

    public double AttackSeconds { get; init; } = 0.005;

    public double ReleaseSeconds { get; init; } = 0.005;

    public double DecayTauSeconds { get; init; } = 0.25;

    /// <summary>Silence appended after the last note so decaying tails are never truncated.</summary>
    public double TailSeconds { get; init; } = 1.0;

    /// <summary>Peak ceiling; stacked notes are scaled down deterministically when they exceed it.</summary>
    public double MaxPeak { get; init; } = 0.99;

    public static ToneSynthOptions Default { get; } = new();
}

/// <summary>
/// Synthetic MIDI audibility aid: every note becomes a centred sine at
/// <c>440·2^((pitch−69)/12)</c> with a 5 ms attack, exponential decay τ = 0.25 s and amplitude 0.2,
/// held for the note duration with a 5 ms release. Rendering is purely arithmetic — no clock, no
/// randomness — so the same timeline always produces the same buffer. Stacked notes that would
/// exceed <see cref="ToneSynthOptions.MaxPeak"/> are scaled down as a whole. Track mute/solo are
/// intentionally not applied: the synth is a note audibility aid, not a mix. Output is always
/// synthetic and is labelled as such by every consumer.
/// </summary>
public static class ToneSynth
{
    public const string Label = "synthetic tone synth (sine, 5 ms attack, 250 ms decay, amplitude 0.2)";

    /// <summary>Equal-tempered frequency of a MIDI pitch with A4 (pitch 69) at 440 Hz.</summary>
    public static double FrequencyHz(int pitch)
    {
        return 440.0 * Math.Pow(2.0, (pitch - 69) / 12.0);
    }

    public static AudioBuffer Render(TimelineProjection timeline, ToneSynthOptions options)
    {
        ArgumentNullException.ThrowIfNull(timeline);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(options.SampleRate);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(options.Amplitude);
        ArgumentOutOfRangeException.ThrowIfNegative(options.AttackSeconds);
        ArgumentOutOfRangeException.ThrowIfNegative(options.ReleaseSeconds);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(options.DecayTauSeconds);
        ArgumentOutOfRangeException.ThrowIfNegative(options.TailSeconds);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(options.MaxPeak);

        var maxEnd = 0.0;
        foreach (var track in timeline.Tracks)
        {
            foreach (var note in track.Notes)
            {
                var end = note.StartSeconds + note.DurationSeconds;
                if (end > maxEnd)
                {
                    maxEnd = end;
                }
            }
        }

        var seconds = Math.Max(timeline.LengthSeconds, maxEnd) + options.TailSeconds;
        var frames = (long)Math.Round(seconds * options.SampleRate);
        if (frames * TimelineMixer.OutputChannels > int.MaxValue)
        {
            throw new InvalidOperationException("The timeline is too long to render with the tone synth.");
        }

        var samples = new float[frames * TimelineMixer.OutputChannels];
        var attackFrames = Math.Max(1, (long)Math.Round(options.AttackSeconds * options.SampleRate));
        var releaseFrames = Math.Max(1, (long)Math.Round(options.ReleaseSeconds * options.SampleRate));
        foreach (var track in timeline.Tracks)
        {
            foreach (var note in track.Notes)
            {
                RenderNote(samples, note, options, frames, attackFrames, releaseFrames);
            }
        }

        ScaleIfClipping(samples, options.MaxPeak);
        return new AudioBuffer(options.SampleRate, TimelineMixer.OutputChannels, samples, frames);
    }

    private static void RenderNote(
        float[] destination,
        TimelineNote note,
        ToneSynthOptions options,
        long totalFrames,
        long attackFrames,
        long releaseFrames)
    {
        var startFrame = (long)Math.Round(note.StartSeconds * options.SampleRate);
        if (startFrame < 0 || startFrame >= totalFrames)
        {
            return;
        }

        var noteFrames = Math.Min((long)Math.Round(note.DurationSeconds * options.SampleRate), totalFrames - startFrame);
        if (noteFrames <= 0)
        {
            return;
        }

        var amplitude = options.Amplitude * VelocityGain(note.Velocity);
        var angular = 2.0 * Math.PI * FrequencyHz(note.Pitch) / options.SampleRate;
        var decay = options.DecayTauSeconds;
        var sampleRate = options.SampleRate;
        for (long frame = 0; frame < noteFrames; frame++)
        {
            var envelope = Math.Exp(-(frame / (double)sampleRate) / decay);
            if (frame < attackFrames)
            {
                envelope *= frame / (double)attackFrames;
            }

            var remaining = noteFrames - frame;
            if (remaining < releaseFrames)
            {
                envelope *= remaining / (double)releaseFrames;
            }

            var value = (float)(amplitude * envelope * Math.Sin(angular * frame));
            var offset = (startFrame + frame) * TimelineMixer.OutputChannels;
            destination[offset] += value;
            destination[offset + 1] += value;
        }
    }

    /// <summary>MIDI velocity 0..127 or normalised 0..1; zero or NaN means "not lifted" and plays at unity.</summary>
    private static double VelocityGain(double velocity)
    {
        if (double.IsNaN(velocity) || velocity <= 0.0)
        {
            return 1.0;
        }

        return velocity <= 1.0 ? velocity : Math.Min(velocity / 127.0, 1.0);
    }

    private static void ScaleIfClipping(float[] samples, double maxPeak)
    {
        var peak = 0.0;
        for (var index = 0; index < samples.Length; index++)
        {
            var magnitude = Math.Abs(samples[index]);
            if (magnitude > peak)
            {
                peak = magnitude;
            }
        }

        if (peak <= maxPeak)
        {
            return;
        }

        var scale = (float)(maxPeak / peak);
        for (var index = 0; index < samples.Length; index++)
        {
            samples[index] *= scale;
        }
    }
}
