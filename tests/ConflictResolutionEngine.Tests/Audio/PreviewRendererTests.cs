using ConflictResolutionEngine.Audio.Render;
using ConflictResolutionEngine.Audio.Wav;
using ConflictResolutionEngine.Core.Model;
using ConflictResolutionEngine.Native.Text;
using ConflictResolutionEngine.Tests.Core;

namespace ConflictResolutionEngine.Tests.Audio;

public sealed class PreviewRendererTests
{
    [Fact]
    public void TwoTonesAtKnownOffsetsAndGains_MixToExpectedSamples()
    {
        using var directory = new TestDirectory();
        WriteWav(directory, "a.wav", Constant(0.25f, 0.5));
        WriteWav(directory, "b.wav", Constant(0.25f, 0.5));
        var trackA = new EntityId(EntityKind.Track, "t1");
        var trackB = new EntityId(EntityKind.Track, "t2");
        var clipA = new TimelineClip(Clip("c1"), "a", TimelineContentKind.Audio, 0.0, 0.5, true, trackA, null, "a.wav", 0.0, 0.5);
        var clipB = new TimelineClip(Clip("c2"), "b", TimelineContentKind.Audio, 0.25, 0.5, true, trackB, null, "b.wav");
        var timeline = new TimelineProjection(
            [
                new TimelineTrack(trackA, "A", [clipA], []),
                new TimelineTrack(trackB, "B", [clipB], []),
            ],
            0.75);
        var resolver = new FileMediaResolver(directory.Root);

        var first = PreviewRenderer.Render(timeline, resolver, RenderOptions.Default, CancellationToken.None);

        Assert.Null(first.UnsupportedReason);
        Assert.Empty(first.SkippedClips);
        var buffer = first.Buffer;
        Assert.Equal(48000, buffer.SampleRate);
        Assert.Equal(2, buffer.Channels);
        Assert.Equal(36000, buffer.FrameCount);
        AssertLeftAndRight(buffer, 0, 0.125f);
        AssertLeftAndRight(buffer, 11999, 0.125f);
        AssertLeftAndRight(buffer, 12000, 0.375f);
        AssertLeftAndRight(buffer, 23999, 0.375f);
        AssertLeftAndRight(buffer, 24000, 0.25f);
        AssertLeftAndRight(buffer, 35999, 0.25f);

        var second = PreviewRenderer.Render(timeline, new FileMediaResolver(directory.Root), RenderOptions.Default, CancellationToken.None);

        Assert.Equal(first.Buffer.Interleaved, second.Buffer.Interleaved);
    }

    [Fact]
    public void Fades_ApplyLinearRampsAtClipEdges()
    {
        using var directory = new TestDirectory();
        WriteWav(directory, "dc.wav", Constant(1.0f, 1.0));
        var trackId = new EntityId(EntityKind.Track, "t1");
        var clip = new TimelineClip(
            Clip("c1"),
            "dc",
            TimelineContentKind.Audio,
            0.0,
            1.0,
            true,
            trackId,
            null,
            "dc.wav",
            SourceOffsetSeconds: 0.0,
            Gain: 1.0,
            FadeInSeconds: 0.25,
            FadeOutSeconds: 0.25);
        var timeline = new TimelineProjection([new TimelineTrack(trackId, "DC", [clip], [])], 1.0);

        var result = PreviewRenderer.Render(timeline, new FileMediaResolver(directory.Root), RenderOptions.Default, CancellationToken.None);
        var buffer = result.Buffer;

        Assert.Equal(48000, buffer.FrameCount);
        AssertLeftAndRight(buffer, 0, 0.0f);
        AssertLeftAndRight(buffer, 6000, 0.5f);
        AssertLeftAndRight(buffer, 12000, 1.0f);
        AssertLeftAndRight(buffer, 35999, 1.0f);
        AssertLeftAndRight(buffer, 42000, 0.5f);
        Assert.InRange(Left(buffer, 47999), 0.0f, 0.0005f);
        var rampA = Left(buffer, 3000);
        var rampB = Left(buffer, 6000);
        Assert.True(rampB > rampA, "fade-in must rise monotonically");
    }

    [Fact]
    public void MuteAndSolo_SilenceTracks()
    {
        using var directory = new TestDirectory();
        WriteWav(directory, "dc.wav", Constant(0.25f, 0.25, channels: 2));
        var a = new EntityId(EntityKind.Track, "a");
        var b = new EntityId(EntityKind.Track, "b");
        var c = new EntityId(EntityKind.Track, "c");

        var soloed = Render(directory, new TimelineTrack(a, "A", [Clip("c1", a)], []), new TimelineTrack(b, "B", [Clip("c2", b)], [], Solo: true), new TimelineTrack(c, "C", [Clip("c3", c)], []));
        var muted = Render(directory, new TimelineTrack(a, "A", [Clip("c1", a)], [], Mute: true), new TimelineTrack(b, "B", [Clip("c2", b)], []), new TimelineTrack(c, "C", [Clip("c3", c)], []));
        var full = Render(directory, new TimelineTrack(a, "A", [Clip("c1", a)], []), new TimelineTrack(b, "B", [Clip("c2", b)], []), new TimelineTrack(c, "C", [Clip("c3", c)], []));

        AssertLeftAndRight(soloed.Buffer, 100, 0.25f);
        AssertLeftAndRight(muted.Buffer, 100, 0.5f);
        AssertLeftAndRight(full.Buffer, 100, 0.75f);

        static TimelineClip Clip(string id, EntityId trackId)
        {
            return new TimelineClip(new EntityId(EntityKind.Clip, id), id, TimelineContentKind.Audio, 0.0, 0.25, true, trackId, null, "dc.wav");
        }

        static PreviewRenderResult Render(TestDirectory directory, params TimelineTrack[] tracks)
        {
            var timeline = new TimelineProjection(tracks, 0.25);
            return PreviewRenderer.Render(timeline, new FileMediaResolver(directory.Root), RenderOptions.Default, CancellationToken.None);
        }
    }

    [Fact]
    public void UnsupportedMidiAndTimelineClips_AreSkippedWithReasons_NeverSilently()
    {
        using var directory = new TestDirectory();
        var trackId = new EntityId(EntityKind.Track, "t1");
        var warped = new TimelineClip(
            Clip("c1"),
            "warped",
            TimelineContentKind.Audio,
            0.0,
            1.0,
            false,
            trackId,
            "dawproject clip has warps",
            "zip:audio/kick.wav");
        var midi = new TimelineClip(Clip("c2"), "notes", TimelineContentKind.Midi, 0.0, 1.0, true, trackId);
        var timeline = new TimelineProjection([new TimelineTrack(trackId, "Drums", [warped, midi], [])], 1.0);

        var result = PreviewRenderer.Render(timeline, new FileMediaResolver(directory.Root), RenderOptions.Default, CancellationToken.None);

        Assert.Null(result.UnsupportedReason);
        Assert.Equal(2, result.SkippedClips.Count);
        Assert.Equal(new SkippedClip(warped.Id, "Drums", "dawproject clip has warps"), result.SkippedClips[0]);
        Assert.Equal(new SkippedClip(midi.Id, "Drums", PreviewRenderer.ClipNotAudioReason), result.SkippedClips[1]);
        Assert.Equal(double.NegativeInfinity, result.Buffer.PeakDbfs);

        var unsupported = new TimelineProjection(
            [new TimelineTrack(trackId, "Drums", [warped], [])],
            0.0,
            "ableton tempo map not lifted in v1");
        var blocked = PreviewRenderer.Render(unsupported, new FileMediaResolver(directory.Root), RenderOptions.Default, CancellationToken.None);

        Assert.Equal("ableton tempo map not lifted in v1", blocked.UnsupportedReason);
        Assert.Equal(0, blocked.Buffer.FrameCount);
        Assert.Equal(
            new SkippedClip(warped.Id, "Drums", "ableton tempo map not lifted in v1"),
            Assert.Single(blocked.SkippedClips));
    }

    [Fact]
    public void MissingMedia_SampleRateMismatch_AndOddChannelLayouts_AreSkippedWithReasons()
    {
        using var directory = new TestDirectory();
        WriteWav(directory, "44k.wav", Constant(0.25f, 0.1, sampleRate: 44100));
        WriteWav(directory, "three.wav", Constant(0.25f, 0.1, channels: 3));
        var trackId = new EntityId(EntityKind.Track, "t1");
        var missing = AudioClip("c1", trackId, "missing.wav");
        var wrongRate = AudioClip("c2", trackId, "44k.wav");
        var oddChannels = AudioClip("c3", trackId, "three.wav");
        var noSource = new TimelineClip(Clip("c4"), "none", TimelineContentKind.Audio, 0.0, 0.1, true, trackId);
        var timeline = new TimelineProjection(
            [new TimelineTrack(trackId, "T", [missing, wrongRate, oddChannels, noSource], [])],
            0.1);

        var result = PreviewRenderer.Render(timeline, new FileMediaResolver(directory.Root), RenderOptions.Default, CancellationToken.None);

        Assert.Equal(4, result.SkippedClips.Count);
        Assert.Equal(MediaReasons.Missing, result.SkippedClips[0].Reason);
        Assert.Equal(PreviewRenderer.SampleRateUnsupportedReason, result.SkippedClips[1].Reason);
        Assert.Equal(PreviewRenderer.ChannelLayoutUnsupportedReason, result.SkippedClips[2].Reason);
        Assert.Equal(MediaReasons.Missing, result.SkippedClips[3].Reason);
        Assert.Equal(double.NegativeInfinity, result.Buffer.PeakDbfs);

        static TimelineClip AudioClip(string id, EntityId trackId, string source)
        {
            return new TimelineClip(Clip(id), id, TimelineContentKind.Audio, 0.0, 0.1, true, trackId, null, source);
        }
    }

    [Fact]
    public void UnplaceableClips_AreReported_NotDroppedSilently()
    {
        using var directory = new TestDirectory();
        WriteWav(directory, "dc.wav", Constant(0.25f, 0.1));
        var trackId = new EntityId(EntityKind.Track, "t1");
        var zeroLength = new TimelineClip(Clip("c1"), "zero", TimelineContentKind.Audio, 0.0, 0.0, true, trackId, null, "dc.wav");
        var negativeStart = new TimelineClip(Clip("c2"), "neg", TimelineContentKind.Audio, -1.0, 0.1, true, trackId, null, "dc.wav");
        var pastEnd = new TimelineClip(
            Clip("c3"),
            "past",
            TimelineContentKind.Audio,
            0.0,
            0.1,
            true,
            trackId,
            null,
            "dc.wav",
            SourceOffsetSeconds: 5.0);
        var timeline = new TimelineProjection(
            [new TimelineTrack(trackId, "T", [zeroLength, negativeStart, pastEnd], [])],
            0.1);

        var result = PreviewRenderer.Render(timeline, new FileMediaResolver(directory.Root), RenderOptions.Default, CancellationToken.None);

        Assert.Equal(3, result.SkippedClips.Count);
        Assert.Equal(PreviewRenderer.ClipZeroLengthReason, result.SkippedClips[0].Reason);
        Assert.Equal(PreviewRenderer.ClipStartNegativeReason, result.SkippedClips[1].Reason);
        Assert.Equal(PreviewRenderer.MediaOffsetOutOfRangeReason, result.SkippedClips[2].Reason);
        Assert.Equal(double.NegativeInfinity, result.Buffer.PeakDbfs);
    }

    [Fact]
    public void FileMediaResolver_RefusesPathsOutsideTheRoot_UnlessAllowed()
    {
        using var root = new TestDirectory();
        using var outside = new TestDirectory();
        WriteWav(root, "songs/media/a.wav", Constant(0.25f, 0.1));
        WriteWav(root, "outside.wav", Constant(0.25f, 0.1));
        var outsidePath = WriteWav(outside, "outside.wav", Constant(0.25f, 0.1));
        var resolver = new FileMediaResolver(root.PathOf("songs"), allowedRoot: root.Root);

        var ok = resolver.Resolve("media/a.wav");
        Assert.NotNull(ok);
        Assert.True(ok!.Resolved);
        Assert.NotNull(ok.Buffer);
        Assert.Equal(48000, ok.Buffer!.SampleRate);

        var missing = resolver.Resolve("missing.wav");
        Assert.NotNull(missing);
        Assert.False(missing!.Resolved);
        Assert.Equal(MediaReasons.Missing, missing.Reason);

        var parentSegment = new FileMediaResolver(root.PathOf("songs")).Resolve("../outside.wav");
        Assert.NotNull(parentSegment);
        Assert.False(parentSegment!.Resolved);
        Assert.Equal(MediaReasons.OutsideRoot, parentSegment.Reason);
        Assert.True(resolver.Resolve("../outside.wav")!.Resolved);

        var absolute = resolver.Resolve(outsidePath);
        Assert.NotNull(absolute);
        Assert.False(absolute!.Resolved);
        Assert.Equal(MediaReasons.OutsideRoot, absolute.Reason);

        Assert.Null(resolver.Resolve("zip:audio/kick.wav"));

        Assert.Same(ok, resolver.Resolve("media/a.wav"));
        File.Delete(root.PathOf("songs/media/a.wav"));
        Assert.Same(ok, resolver.Resolve("media/a.wav"));

        var relaxed = new FileMediaResolver(root.PathOf("songs"), allowedRoot: root.Root, allowExternalMedia: true);
        Assert.True(relaxed.Resolve(outsidePath)!.Resolved);
    }

    [Fact]
    public void ZipMediaResolver_ResolvesZipEntries_AndCaches()
    {
        using var directory = new TestDirectory();
        var kickPath = WriteWav(directory, "kick.wav", Constant(0.25f, 0.1, channels: 2));
        var timestamp = new DateTimeOffset(2024, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var document = new ZipProjectDocument(
        [
            ZipEntryDocument.CreateText("project.xml", "<Project/>", timestamp),
            ZipEntryDocument.CreateBinary("audio/kick.wav", File.ReadAllBytes(kickPath), timestamp),
            ZipEntryDocument.CreateText("audio/notes.xml", "<Notes/>", timestamp),
        ]);
        var resolver = new ZipMediaResolver(document);

        var resolved = resolver.Resolve("zip:audio/kick.wav");

        Assert.NotNull(resolved);
        Assert.True(resolved!.Resolved);
        Assert.Equal(48000, resolved.Buffer!.SampleRate);
        Assert.Equal(2, resolved.Buffer.Channels);
        Assert.Same(resolved, resolver.Resolve("zip:audio/kick.wav"));

        var missing = resolver.Resolve("zip:audio/nope.wav");
        Assert.NotNull(missing);
        Assert.False(missing!.Resolved);
        Assert.Equal(MediaReasons.Missing, missing.Reason);

        var notAudio = resolver.Resolve("zip:audio/notes.xml");
        Assert.NotNull(notAudio);
        Assert.False(notAudio!.Resolved);
        Assert.Equal(MediaReasons.Unreadable, notAudio.Reason);

        Assert.Null(resolver.Resolve("audio/kick.wav"));
    }

    private static EntityId Clip(string id)
    {
        return new EntityId(EntityKind.Clip, id);
    }

    private static AudioBuffer Constant(float value, double seconds, int sampleRate = 48000, int channels = 1)
    {
        var frames = (long)Math.Round(seconds * sampleRate);
        var samples = new float[frames * channels];
        Array.Fill(samples, value);
        return new AudioBuffer(sampleRate, channels, samples, frames);
    }

    private static string WriteWav(TestDirectory directory, string relativePath, AudioBuffer buffer)
    {
        var path = directory.PathOf(relativePath);
        var parent = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(parent))
        {
            Directory.CreateDirectory(parent);
        }

        using (var stream = File.Create(path))
        {
            WavWriter.Write(stream, buffer, WavSampleFormat.Pcm16);
        }

        return path;
    }

    private static float Left(AudioBuffer buffer, long frame)
    {
        return buffer.Interleaved[frame * buffer.Channels];
    }

    private static void AssertLeftAndRight(AudioBuffer buffer, long frame, float expected)
    {
        var offset = frame * buffer.Channels;
        Assert.Equal(expected, buffer.Interleaved[offset], 3);
        Assert.Equal(expected, buffer.Interleaved[offset + 1], 3);
    }
}
