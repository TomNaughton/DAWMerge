using ConflictResolutionEngine.Audio.Wav;
using ConflictResolutionEngine.Core.Model;

namespace ConflictResolutionEngine.Audio.Render;

/// <summary>One track's rendered audio plus the mixer values applied by <see cref="TimelineMixer"/>.</summary>
public sealed record TrackMixInput(
    EntityId TrackId,
    string TrackName,
    AudioBuffer Buffer,
    double Volume = 1.0,
    double Pan = 0.0,
    bool Mute = false,
    bool Solo = false);

/// <summary>
/// The track pass of the preview renderer: any soloed track silences the rest, muted tracks stay
/// silent, volume is a linear gain and pan is a <b>linear balance approximation</b> —
/// <c>left = 1 − max(0, pan)</c>, <c>right = 1 + min(0, pan)</c> with pan clamped to <c>[-1, 1]</c>.
/// The approximation is stated in every report that shows preview renders. Mono buffers are
/// duplicated to both channels. Summing is plain float addition in track order, so the result is
/// deterministic.
/// </summary>
public static class TimelineMixer
{
    public const int OutputChannels = 2;

    public static AudioBuffer Mix(IReadOnlyList<TrackMixInput> tracks, long frameCount, int sampleRate)
    {
        ArgumentNullException.ThrowIfNull(tracks);
        ArgumentOutOfRangeException.ThrowIfNegative(frameCount);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(sampleRate);
        if (frameCount * OutputChannels > int.MaxValue)
        {
            throw new ArgumentOutOfRangeException(nameof(frameCount), frameCount, "Mix is too long for a single buffer.");
        }

        var anySolo = false;
        foreach (var track in tracks)
        {
            if (track.Solo)
            {
                anySolo = true;
                break;
            }
        }

        var output = new float[frameCount * OutputChannels];
        foreach (var track in tracks)
        {
            ArgumentNullException.ThrowIfNull(track);
            if (track.Mute || (anySolo && !track.Solo))
            {
                continue;
            }

            var buffer = track.Buffer;
            var volume = Math.Max(0.0, track.Volume);
            var pan = Math.Clamp(track.Pan, -1.0, 1.0);
            var leftGain = (1.0 - Math.Max(0.0, pan)) * volume;
            var rightGain = (1.0 + Math.Min(0.0, pan)) * volume;
            if (leftGain == 0.0 && rightGain == 0.0)
            {
                continue;
            }

            var frames = Math.Min(frameCount, buffer.FrameCount);
            var channels = buffer.Channels;
            for (long frame = 0; frame < frames; frame++)
            {
                var offset = frame * channels;
                var left = buffer.Interleaved[offset];
                var right = channels >= 2 ? buffer.Interleaved[offset + 1] : left;
                var outOffset = frame * OutputChannels;
                output[outOffset] += (float)(left * leftGain);
                output[outOffset + 1] += (float)(right * rightGain);
            }
        }

        return new AudioBuffer(sampleRate, OutputChannels, output, frameCount);
    }
}
