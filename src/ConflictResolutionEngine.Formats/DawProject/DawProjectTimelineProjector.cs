using ConflictResolutionEngine.Core.Model;

namespace ConflictResolutionEngine.Formats.DawProject;

/// <summary>
/// Projects a lifted DAWproject graph onto the format-independent timeline. Beat time units are
/// converted using the session <c>tempo</c> field; second time units are used directly. Audio clips
/// without warps and with linear fades are preview-supported; warped or file-less clips and opaque
/// MIDI clips carry an explicit unsupported reason.
/// </summary>
public static class DawProjectTimelineProjector
{
    private const string WarpsReason = "dawproject clip has warps";
    private const string NoAudioFileReason = "dawproject clip has no audio file";
    private const string OpaqueMidiReason = "dawproject clip is opaque";

    public static TimelineProjection Project(ProjectGraph graph, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(graph);
        cancellationToken.ThrowIfCancellationRequested();
        var tempo = ReadDouble(graph.Entity(graph.RootId), "tempo", 120.0);
        if (tempo <= 0.0)
        {
            tempo = 120.0;
        }

        var tracks = new List<TimelineTrack>();
        var maxEnd = 0.0;
        foreach (var track in CollectTracks(graph, cancellationToken))
        {
            var clips = new List<TimelineClip>();
            var notes = new List<TimelineNote>();
            foreach (var childId in track.Children)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var clip = graph.Entity(childId);
                if (clip.Kind != EntityKind.Clip)
                {
                    continue;
                }

                var start = ToSeconds(clip, "clip.time", tempo);
                var length = ToSeconds(clip, "clip.duration", tempo);
                var contentKind = ClassifyClip(clip);
                TimelineClip timelineClip;
                if (contentKind == TimelineContentKind.Audio)
                {
                    var path = ReadText(clip, "audio.filePath");
                    var reason = AudioUnsupportedReason(clip, path);
                    timelineClip = new TimelineClip(
                        clip.Id,
                        clip.Name,
                        TimelineContentKind.Audio,
                        start,
                        length,
                        reason is null,
                        track.Id,
                        reason,
                        ResolveAudioSource(path),
                        ToSeconds(clip, "clip.playStart", tempo),
                        ReadDouble(clip, "clip.gain", 1.0),
                        ToSeconds(clip, "clip.fadeInTime", tempo),
                        ToSeconds(clip, "clip.fadeOutTime", tempo));
                }
                else
                {
                    var reason = clip.IsOpaque ? OpaqueMidiReason : null;
                    timelineClip = new TimelineClip(
                        clip.Id,
                        clip.Name,
                        TimelineContentKind.Midi,
                        start,
                        length,
                        reason is null,
                        track.Id,
                        reason);
                    foreach (var noteChildId in clip.Children)
                    {
                        var note = graph.Entity(noteChildId);
                        if (note.Kind != EntityKind.MidiNote)
                        {
                            continue;
                        }

                        notes.Add(new TimelineNote(
                            note.Id,
                            clip.Id,
                            (int)Math.Round(ReadDouble(note, "note.key"), MidpointRounding.AwayFromZero),
                            start + ToSeconds(note, "note.time", tempo),
                            ToSeconds(note, "note.duration", tempo),
                            ReadDouble(note, "note.vel")));
                    }
                }

                clips.Add(timelineClip);
                var end = start + length;
                if (end > maxEnd)
                {
                    maxEnd = end;
                }
            }

            tracks.Add(new TimelineTrack(
                track.Id,
                track.Name ?? string.Empty,
                clips,
                notes,
                ReadDouble(track, "mixer.volume", 1.0),
                ReadPan(track),
                ReadBool(track, "mixer.mute"),
                ReadBool(track, "mixer.solo")));
        }

        return new TimelineProjection(tracks, maxEnd);
    }

    private static List<ProjectEntity> CollectTracks(ProjectGraph graph, CancellationToken cancellationToken)
    {
        var tracks = new List<ProjectEntity>();
        Visit(graph.RootId, graph, tracks, cancellationToken);
        return tracks;

        static void Visit(EntityId id, ProjectGraph graph, List<ProjectEntity> tracks, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!graph.TryGetEntity(id, out var entity) || entity is null)
            {
                return;
            }

            if (entity.Kind == EntityKind.Track)
            {
                tracks.Add(entity);
            }

            foreach (var child in entity.Children)
            {
                Visit(child, graph, tracks, cancellationToken);
            }
        }
    }

    private static TimelineContentKind ClassifyClip(ProjectEntity clip)
    {
        if (clip.Fields.ContainsKey("audio.filePath") || clip.Fields.ContainsKey("audio.duration"))
        {
            return TimelineContentKind.Audio;
        }

        var contentType = ReadText(clip, "clip.contentType");
        if (string.Equals(contentType, "audio", StringComparison.Ordinal))
        {
            return TimelineContentKind.Audio;
        }

        if (clip.Children.Any(child => child.Kind == EntityKind.MidiNote))
        {
            return TimelineContentKind.Midi;
        }

        return string.Equals(contentType, "notes", StringComparison.Ordinal)
            ? TimelineContentKind.Midi
            : TimelineContentKind.Audio;
    }

    private static string? AudioUnsupportedReason(ProjectEntity clip, string? path)
    {
        if (string.IsNullOrEmpty(path))
        {
            return NoAudioFileReason;
        }

        return ReadDouble(clip, "warp.count") > 0.0 ? WarpsReason : null;
    }

    private static string? ResolveAudioSource(string? path)
    {
        if (string.IsNullOrEmpty(path))
        {
            return null;
        }

        if (path.StartsWith("zip:", StringComparison.Ordinal)
            || path.StartsWith('/')
            || path.StartsWith('\\')
            || (path.Length >= 2 && path[1] == ':' && char.IsAsciiLetter(path[0])))
        {
            return path;
        }

        return "zip:" + path.Replace('\\', '/');
    }

    private static double ToSeconds(ProjectEntity entity, string fieldName, double tempo)
    {
        if (!entity.Fields.TryGetValue(fieldName, out var value) || value is not NumberFieldValue number)
        {
            return 0.0;
        }

        return number.Unit == ValueUnit.Beats
            ? number.Value * 60.0 / tempo
            : number.Value;
    }

    private static string? ReadText(ProjectEntity entity, string fieldName)
    {
        return entity.Fields.TryGetValue(fieldName, out var value) && value is TextFieldValue text
            ? text.Value
            : null;
    }

    private static double ReadDouble(ProjectEntity entity, string fieldName, double fallback = 0.0)
    {
        return entity.Fields.TryGetValue(fieldName, out var value) && value is NumberFieldValue number
            ? number.Value
            : fallback;
    }

    private static bool ReadBool(ProjectEntity entity, string fieldName)
    {
        return entity.Fields.TryGetValue(fieldName, out var value) && value is BoolFieldValue boolean && boolean.Value;
    }

    /// <summary>
    /// DAWproject writes pan normalised (0.5 = centre); values in <c>[0, 1]</c> are mapped to
    /// <c>[-1, 1]</c> and values outside that range are taken as already balanced.
    /// </summary>
    private static double ReadPan(ProjectEntity track)
    {
        var raw = ReadDouble(track, "mixer.pan", 0.5);
        return raw is >= 0.0 and <= 1.0 ? (raw * 2.0) - 1.0 : raw;
    }
}
