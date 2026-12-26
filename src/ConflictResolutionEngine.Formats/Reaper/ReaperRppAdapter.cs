using System.Globalization;
using ConflictResolutionEngine.Core.Abstractions;
using ConflictResolutionEngine.Core.Model;
using ConflictResolutionEngine.Native.Text;

namespace ConflictResolutionEngine.Formats.Reaper;

/// <summary>
/// REAPER project (<c>.rpp</c>) adapter: plain-chunk codec plus the project/track/FX/item/MIDI/
/// envelope lifter. Patching and donor-id allocation are completed in step 8; this version performs
/// a clean no-op for an empty operation list and reports any other operation as an explicit issue.
/// </summary>
public sealed class ReaperRppAdapter : IProjectAdapter
{
    private const string MidiUnparsedReason = "reaper midi source unparsed";
    private const string NoSourceReason = "reaper item has no audio source";
    private const string PlaybackRateReason = "reaper item playbackRate != 1";
    private const string StretchMarkersReason = "reaper item has stretch markers";
    private const string TakeFxReason = "reaper item has take FX";

    public string FormatId => RppCodec.FormatIdValue;

    public string DisplayName => "REAPER Project (.rpp)";

    public IFormatCodec Codec { get; } = new RppCodec();

    public ProjectGraph Lift(NativeDocument document, LiftOptions options, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(options);
        cancellationToken.ThrowIfCancellationRequested();
        return document switch
        {
            LosslessChunkDocument chunk => RppLifter.Lift(chunk, options, cancellationToken),
            _ => throw new ArgumentException(
                $"Expected an RPP chunk document, got '{document.GetType().Name}'.",
                nameof(document)),
        };
    }

    public NativePatchResult Apply(NativeDocument ours, NativePatchContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(ours);
        ArgumentNullException.ThrowIfNull(context);
        cancellationToken.ThrowIfCancellationRequested();
        if (ours is not LosslessChunkDocument chunkDocument)
        {
            throw new ArgumentException(
                $"Expected an RPP chunk document, got '{ours.GetType().Name}'.",
                nameof(ours));
        }

        return RppPatcher.Apply(chunkDocument, context, cancellationToken);
    }

    public TimelineProjection? ProjectTimeline(ProjectGraph graph, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(graph);
        cancellationToken.ThrowIfCancellationRequested();
        return ProjectTimelineCore(graph, cancellationToken);
    }

    public IEntityIdAllocator CreateIdAllocator(ProjectGraph targetGraph)
    {
        ArgumentNullException.ThrowIfNull(targetGraph);
        return new RppIdAllocator(targetGraph);
    }

    private static TimelineProjection ProjectTimelineCore(ProjectGraph graph, CancellationToken cancellationToken)
    {
        var trackEntities = new List<ProjectEntity>();
        CollectTracks(graph, graph.RootId, trackEntities, cancellationToken);
        var tracks = new List<TimelineTrack>(trackEntities.Count);
        var maxClipEnd = 0.0;
        foreach (var track in trackEntities)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var clips = new List<TimelineClip>();
            var notes = new List<TimelineNote>();
            foreach (var childId in track.Children)
            {
                var clip = graph.Entity(childId);
                if (clip.Kind != EntityKind.Clip)
                {
                    continue;
                }

                var position = ReadDouble(clip, "position");
                var length = ReadDouble(clip, "length");
                var name = ReadText(clip, "takeName") ?? clip.Name;
                var sourceType = ReadText(clip, "sourceType");
                if (string.Equals(sourceType, "MIDI", StringComparison.OrdinalIgnoreCase))
                {
                    var reason = clip.IsOpaque ? MidiUnparsedReason : null;
                    clips.Add(new TimelineClip(
                        clip.Id,
                        name,
                        TimelineContentKind.Midi,
                        position,
                        length,
                        reason is null,
                        track.Id,
                        reason));
                    foreach (var noteChildId in clip.Children)
                    {
                        var noteEntity = graph.Entity(noteChildId);
                        if (noteEntity.Kind != EntityKind.MidiNote)
                        {
                            continue;
                        }

                        notes.Add(new TimelineNote(
                            noteEntity.Id,
                            clip.Id,
                            (int)Math.Round(ReadDouble(noteEntity, "note.pitch"), MidpointRounding.AwayFromZero),
                            position + ReadDouble(noteEntity, "note.startSeconds"),
                            ReadDouble(noteEntity, "note.durationSeconds"),
                            ReadDouble(noteEntity, "note.velocity")));
                    }
                }
                else
                {
                    var sourceFile = ReadText(clip, "sourceFile");
                    var resolved = ResolveSourceFile(sourceFile, graph.Source?.FileName);
                    var reason = AudioUnsupportedReason(clip, sourceFile, resolved);
                    clips.Add(new TimelineClip(
                        clip.Id,
                        name,
                        TimelineContentKind.Audio,
                        position,
                        length,
                        reason is null,
                        track.Id,
                        reason,
                        resolved,
                        SourceOffsetSeconds: 0.0,
                        ReadDouble(clip, "volume", 1.0),
                        ReadDouble(clip, "fadeIn"),
                        ReadDouble(clip, "fadeOut")));
                }

                var end = position + length;
                if (end > maxClipEnd)
                {
                    maxClipEnd = end;
                }
            }

            tracks.Add(new TimelineTrack(
                track.Id,
                track.Name ?? string.Empty,
                clips,
                notes,
                ReadDouble(track, "volume", 1.0),
                ReadDouble(track, "pan"),
                ReadBool(track, "mute"),
                ReadBool(track, "solo")));
        }

        var projectLength = ReadDouble(graph.Entity(graph.RootId), "projectLength");
        return new TimelineProjection(tracks, Math.Max(projectLength, maxClipEnd));
    }

    private static void CollectTracks(ProjectGraph graph, EntityId id, List<ProjectEntity> tracks, CancellationToken cancellationToken)
    {
        if (!graph.TryGetEntity(id, out var entity) || entity is null)
        {
            return;
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (entity.Kind == EntityKind.Track)
        {
            tracks.Add(entity);
        }

        foreach (var childId in entity.Children)
        {
            CollectTracks(graph, childId, tracks, cancellationToken);
        }
    }

    private static string? AudioUnsupportedReason(ProjectEntity clip, string? sourceFile, string? resolvedSourceFile)
    {
        if (string.IsNullOrEmpty(sourceFile) || string.IsNullOrEmpty(resolvedSourceFile))
        {
            return NoSourceReason;
        }

        var playbackRate = ReadDouble(clip, "playbackRate", 1.0);
        if (Math.Abs(playbackRate - 1.0) > 1e-9)
        {
            return PlaybackRateReason;
        }

        if (ReadDouble(clip, "stretchMarkerCount") > 0.0)
        {
            return StretchMarkersReason;
        }

        if (clip.Fields.TryGetValue("takeFx", out var takeFx) && takeFx is BoolFieldValue { Value: true })
        {
            return TakeFxReason;
        }

        return null;
    }

    private static string? ResolveSourceFile(string? sourceFile, string? projectFileName)
    {
        if (string.IsNullOrEmpty(sourceFile))
        {
            return null;
        }

        var normalized = sourceFile.Replace('\\', '/');
        if (Path.IsPathRooted(normalized))
        {
            return normalized;
        }

        if (!string.IsNullOrEmpty(projectFileName))
        {
            var directory = Path.GetDirectoryName(projectFileName.Replace('\\', Path.DirectorySeparatorChar));
            if (!string.IsNullOrEmpty(directory))
            {
                return Path.Combine(directory, sourceFile).Replace('\\', '/');
            }
        }

        return normalized;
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
}
