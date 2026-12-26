using ConflictResolutionEngine.Audio.Wav;
using ConflictResolutionEngine.Core.Model;

namespace ConflictResolutionEngine.Audio.Render;

/// <summary>Options of the preview renderer: output sample rate and trailing silence padding.</summary>
public sealed record RenderOptions
{
    public const int DefaultSampleRate = 48000;

    public int SampleRate { get; init; } = DefaultSampleRate;

    public double PadSeconds { get; init; }

    public static RenderOptions Default { get; } = new();
}

/// <summary>A clip the preview renderer could not render, with the machine-readable reason.</summary>
public sealed record SkippedClip(EntityId ClipId, string? TrackName, string Reason);

/// <summary>
/// Result of one preview render: the stereo mixdown, the clips that were skipped and the
/// timeline-level reason when the whole timeline is unsupported.
/// </summary>
public sealed record PreviewRenderResult(
    AudioBuffer Buffer,
    IReadOnlyList<SkippedClip> SkippedClips,
    string? UnsupportedReason);

/// <summary>
/// Deterministic preview renderer for the linear audio-clip subset: a clip renders only when it is
/// preview-supported, its media resolves, its sample rate matches the output and its channel layout
/// is mono or stereo; everything else is reported in <see cref="PreviewRenderResult.SkippedClips"/>
/// and never silently dropped. Clips are sliced from <see cref="TimelineClip.SourceOffsetSeconds"/>,
/// scaled by clip gain, faded linearly at both edges and summed at their start position; the track
/// pass applies mute/solo, linear volume and the documented pan balance approximation. Same inputs
/// always produce an identical float buffer — no clock, no randomness.
/// </summary>
public static class PreviewRenderer
{
    public const string ClipNotAudioReason = "clip-not-audio";
    public const string ClipUnsupportedReason = "clip-preview-unsupported";
    public const string SampleRateUnsupportedReason = "sample-rate-unsupported";
    public const string ChannelLayoutUnsupportedReason = "channel-layout-unsupported";
    public const string ClipStartNegativeReason = "clip-start-negative";
    public const string ClipZeroLengthReason = "clip-zero-length";
    public const string MediaOffsetOutOfRangeReason = "media-offset-out-of-range";
    public const string ClipOutsideTimelineReason = "clip-outside-timeline";

    public static PreviewRenderResult Render(
        TimelineProjection timeline,
        IMediaResolver media,
        RenderOptions options,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(timeline);
        ArgumentNullException.ThrowIfNull(media);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(options.SampleRate);
        ArgumentOutOfRangeException.ThrowIfNegative(options.PadSeconds);
        cancellationToken.ThrowIfCancellationRequested();

        var skipped = new List<SkippedClip>();
        if (timeline.PreviewUnsupportedReason is { } timelineReason)
        {
            foreach (var track in timeline.Tracks)
            {
                foreach (var clip in track.Clips)
                {
                    skipped.Add(new SkippedClip(clip.Id, track.Name, timelineReason));
                }
            }

            return new PreviewRenderResult(
                AudioBuffer.Silence(options.SampleRate, TimelineMixer.OutputChannels, 0),
                skipped,
                timelineReason);
        }

        var frameCount = (long)Math.Round(TotalSeconds(timeline, options) * options.SampleRate);
        if (frameCount * TimelineMixer.OutputChannels > int.MaxValue)
        {
            throw new InvalidOperationException("The timeline is too long to render into a single preview buffer.");
        }

        var mixInputs = new List<TrackMixInput>(timeline.Tracks.Count);
        foreach (var track in timeline.Tracks)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var trackBuffer = RenderTrack(track, media, options, frameCount, skipped, cancellationToken);
            mixInputs.Add(new TrackMixInput(
                track.Id,
                track.Name,
                trackBuffer,
                track.Volume,
                track.Pan,
                track.Mute,
                track.Solo));
        }

        var mixed = TimelineMixer.Mix(mixInputs, frameCount, options.SampleRate);
        return new PreviewRenderResult(mixed, skipped, null);
    }

    private static double TotalSeconds(TimelineProjection timeline, RenderOptions options)
    {
        var maxEnd = 0.0;
        foreach (var track in timeline.Tracks)
        {
            foreach (var clip in track.Clips)
            {
                var end = clip.StartSeconds + clip.LengthSeconds;
                if (end > maxEnd)
                {
                    maxEnd = end;
                }
            }
        }

        return Math.Max(0.0, maxEnd) + options.PadSeconds;
    }

    private static AudioBuffer RenderTrack(
        TimelineTrack track,
        IMediaResolver media,
        RenderOptions options,
        long frameCount,
        List<SkippedClip> skipped,
        CancellationToken cancellationToken)
    {
        var samples = new float[frameCount * TimelineMixer.OutputChannels];
        foreach (var clip in track.Clips)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (clip.Kind != TimelineContentKind.Audio)
            {
                skipped.Add(new SkippedClip(clip.Id, track.Name, ClipNotAudioReason));
                continue;
            }

            if (!clip.IsPreviewSupported)
            {
                skipped.Add(new SkippedClip(clip.Id, track.Name, clip.PreviewUnsupportedReason ?? ClipUnsupportedReason));
                continue;
            }

            if (string.IsNullOrEmpty(clip.SourceFile))
            {
                skipped.Add(new SkippedClip(clip.Id, track.Name, MediaReasons.Missing));
                continue;
            }

            var resolved = media.Resolve(clip.SourceFile);
            if (resolved is null || !resolved.Resolved || resolved.Buffer is null)
            {
                skipped.Add(new SkippedClip(clip.Id, track.Name, resolved?.Reason ?? MediaReasons.Missing));
                continue;
            }

            var source = resolved.Buffer;
            if (source.SampleRate != options.SampleRate)
            {
                skipped.Add(new SkippedClip(clip.Id, track.Name, SampleRateUnsupportedReason));
                continue;
            }

            if (source.Channels is < 1 or > 2)
            {
                skipped.Add(new SkippedClip(clip.Id, track.Name, ChannelLayoutUnsupportedReason));
                continue;
            }

            var reason = MixClip(samples, clip, source, options.SampleRate, frameCount);
            if (reason is not null)
            {
                skipped.Add(new SkippedClip(clip.Id, track.Name, reason));
            }
        }

        return new AudioBuffer(options.SampleRate, TimelineMixer.OutputChannels, samples, frameCount);
    }

    /// <summary>
    /// Mixes one clip into the track buffer. Returns <c>null</c> when samples were mixed, otherwise
    /// the machine-readable reason the clip produced no audio — a clip is never dropped silently.
    /// </summary>
    private static string? MixClip(float[] destination, TimelineClip clip, AudioBuffer source, int sampleRate, long frameCount)
    {
        var clipFrames = (long)Math.Round(clip.LengthSeconds * sampleRate);
        if (clipFrames <= 0)
        {
            return ClipZeroLengthReason;
        }

        if (clip.StartSeconds < 0.0)
        {
            return ClipStartNegativeReason;
        }

        var startFrame = (long)Math.Round(clip.StartSeconds * sampleRate);
        if (startFrame >= frameCount)
        {
            return ClipOutsideTimelineReason;
        }

        var sourceStartFrame = (long)Math.Round(Math.Max(0.0, clip.SourceOffsetSeconds) * sampleRate);
        if (sourceStartFrame >= source.FrameCount)
        {
            return MediaOffsetOutOfRangeReason;
        }

        var frames = Math.Min(clipFrames, source.FrameCount - sourceStartFrame);
        frames = Math.Min(frames, frameCount - startFrame);
        if (frames <= 0)
        {
            return ClipOutsideTimelineReason;
        }

        var fadeInFrames = (long)Math.Round(Math.Clamp(clip.FadeInSeconds, 0.0, clip.LengthSeconds) * sampleRate);
        var fadeOutFrames = (long)Math.Round(Math.Clamp(clip.FadeOutSeconds, 0.0, clip.LengthSeconds) * sampleRate);
        var gain = clip.Gain;
        var channels = source.Channels;
        for (long frame = 0; frame < frames; frame++)
        {
            var envelope = 1.0;
            if (fadeInFrames > 0 && frame < fadeInFrames)
            {
                envelope = frame / (double)fadeInFrames;
            }

            if (fadeOutFrames > 0 && frame >= frames - fadeOutFrames)
            {
                envelope = Math.Min(envelope, (frames - frame) / (double)fadeOutFrames);
            }

            var scale = (float)(gain * envelope);
            var sourceOffset = (sourceStartFrame + frame) * channels;
            var left = source.Interleaved[sourceOffset] * scale;
            var right = channels >= 2 ? source.Interleaved[sourceOffset + 1] * scale : left;
            var targetOffset = (startFrame + frame) * TimelineMixer.OutputChannels;
            destination[targetOffset] += left;
            destination[targetOffset + 1] += right;
        }

        return null;
    }
}
