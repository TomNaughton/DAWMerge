using ConflictResolutionEngine.Audio.Stems;
using ConflictResolutionEngine.Audio.Wav;
using ConflictResolutionEngine.Core.Abstractions;
using ConflictResolutionEngine.Core.Conflicts;
using ConflictResolutionEngine.Core.Merge;
using ConflictResolutionEngine.Core.Model;
using ConflictResolutionEngine.Core.State;
using ConflictResolutionEngine.Tests.Fixtures;

namespace ConflictResolutionEngine.Tests.Verify;

/// <summary>
/// Shared builders for the verification tests: deterministic WAV payloads, stem entries keyed by
/// project revision and track, small lifted graphs and synthetic merge results.
/// </summary>
internal static class VerifyTestSupport
{
    public const string ProjectPath = "projects/song.als";

    public static readonly EntityId SessionId = new(EntityKind.Session, "session:1");

    public static readonly EntityId TrackA = new(EntityKind.Track, "Track:t1");

    public static readonly EntityId TrackB = new(EntityKind.Track, "Track:t2");

    public static readonly EntityId ClipA = new(EntityKind.Clip, "clip:1");

    public static readonly DateTimeOffset RenderedAt = new(2025, 1, 2, 3, 4, 5, TimeSpan.Zero);

    public static byte[] Wav(AudioBuffer buffer)
    {
        ArgumentNullException.ThrowIfNull(buffer);
        using var stream = new MemoryStream();
        WavWriter.Write(stream, buffer, WavSampleFormat.Float32);
        return stream.ToArray();
    }

    public static AudioBuffer Sine(double rmsDbfs, double seconds, double frequencyHz = 1000.0, int sampleRate = 48000)
    {
        return TestSignals.Sine(frequencyHz, rmsDbfs, seconds, sampleRate, 1);
    }

    /// <summary>
    /// A deterministic chirp (200 Hz → 2 kHz). Unlike a pure 1 kHz sine at 48 kHz — whose period is
    /// exactly 48 frames, so a half-period lag looks like a perfect polarity-inverted match — a
    /// chirp has one unambiguous alignment at lag zero, which is what the null test should see.
    /// </summary>
    public static AudioBuffer Signal(double rmsDbfs, double seconds, double startHz = 200.0, double endHz = 2000.0)
    {
        return TestSignals.Chirp(startHz, endHz, rmsDbfs, seconds);
    }

    public static StemEntry AddStem(
        StemStore store,
        string projectPath,
        ContentHash revision,
        string trackKey,
        AudioBuffer buffer,
        string renderer = "bounce",
        StemScope scope = StemScope.Track,
        double startSeconds = 0.0)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(buffer);
        var duration = buffer.DurationSeconds;
        var entry = new StemEntry
        {
            Id = StemKey.Compute(projectPath, revision, trackKey, scope, startSeconds, duration),
            ProjectPath = projectPath,
            ProjectRevision = revision,
            TrackKey = trackKey,
            TrackName = trackKey,
            Scope = scope,
            StartSeconds = startSeconds,
            DurationSeconds = duration,
            Renderer = renderer,
            ToolVersion = "0.1.0",
            RenderedAtUtc = RenderedAt,
        };
        return store.Add(Wav(buffer), entry);
    }

    /// <summary>A session plus the given tracks (and an optional clip under track A).</summary>
    public static ProjectGraph Graph(bool withClip = false, params EntityId[] tracks)
    {
        var chosen = tracks.Length == 0 ? [TrackA, TrackB] : tracks;
        var builder = new ProjectGraphBuilder("test.format", "1", 1)
            .AddEntity(SessionId, EntityKind.Session, name: "Session", nativeDigest: ContentHash.OfString("session"));
        foreach (var trackId in chosen)
        {
            builder
                .AddEntity(trackId, EntityKind.Track, SessionId, trackId.ToString(), nativeDigest: ContentHash.OfString(trackId.ToString()))
                .AddChild(SessionId, trackId);
        }

        if (withClip)
        {
            builder
                .AddEntity(ClipA, EntityKind.Clip, TrackA, "Kick", nativeDigest: ContentHash.OfString("clip"))
                .AddChild(TrackA, ClipA)
                .SetField(ClipA, "clip.start", new NumberFieldValue(0, ValueUnit.Seconds, "0"))
                .SetField(ClipA, "clip.end", new NumberFieldValue(2, ValueUnit.Seconds, "2"));
        }

        return builder.Build();
    }

    public static TimelineTrack TimelineTrack(EntityId trackId, string name, params TimelineClip[] clips)
    {
        return new TimelineTrack(trackId, name, clips, []);
    }

    public static TimelineProjection Timeline(double lengthSeconds, params TimelineTrack[] tracks)
    {
        return new TimelineProjection(tracks.Length == 0 ? [TimelineTrack(TrackA, "Drums"), TimelineTrack(TrackB, "Bass")] : tracks, lengthSeconds);
    }

    public static MergeResult Result(
        ProjectGraph graph,
        IReadOnlyList<Conflict>? conflicts = null,
        IReadOnlyList<AutoResolution>? autoResolutions = null,
        IReadOnlyList<MergeOperation>? operations = null)
    {
        return new MergeResult(
            graph,
            graph,
            graph,
            graph,
            operations ?? [],
            conflicts ?? [],
            autoResolutions ?? [],
            new MergeStats(),
            MergeStateStatus.Conflicted,
            MergeOptions.Default);
    }

    public static Conflict FieldConflict(
        EntityId entity,
        string field,
        string entityKey,
        AcousticScope? scope = null,
        ConflictKind kind = ConflictKind.FieldValue,
        FieldValue? baseValue = null,
        FieldValue? oursValue = null,
        FieldValue? theirsValue = null)
    {
        return MergeConflictFactory.CreateFieldConflict(
            entity,
            entityKey,
            field,
            baseValue ?? new NumberFieldValue(0.5, ValueUnit.LinearGain, "0.5"),
            oursValue ?? new NumberFieldValue(0.75, ValueUnit.LinearGain, "0.75"),
            theirsValue ?? new NumberFieldValue(0.25, ValueUnit.LinearGain, "0.25"),
            kind,
            scope);
    }
}
