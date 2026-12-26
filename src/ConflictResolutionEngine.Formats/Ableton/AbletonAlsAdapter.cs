using ConflictResolutionEngine.Core.Abstractions;
using ConflictResolutionEngine.Core.Model;
using ConflictResolutionEngine.Native.Text;

namespace ConflictResolutionEngine.Formats.Ableton;

/// <summary>
/// Ableton Live Set (<c>.als</c>) adapter: gzip XML codec, the Live 12 subset lifter and the
/// lossless XML patcher plus donor-id allocator.
/// </summary>
public sealed class AbletonAlsAdapter : IProjectAdapter
{
    public string FormatId => AlsCodec.FormatIdValue;

    public string DisplayName => "Ableton Live Set (.als)";

    public IFormatCodec Codec { get; } = new AlsCodec();

    public ProjectGraph Lift(NativeDocument document, LiftOptions options, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(options);
        cancellationToken.ThrowIfCancellationRequested();
        return document switch
        {
            AlsDocument als => AlsLifter.Lift(als, options, cancellationToken),
            LosslessXmlDocument xml => AlsLifter.Lift(xml, options, cancellationToken),
            _ => throw new ArgumentException(
                $"Expected an ALS document, got '{document.GetType().Name}'.",
                nameof(document)),
        };
    }

    public NativePatchResult Apply(NativeDocument ours, NativePatchContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(ours);
        ArgumentNullException.ThrowIfNull(context);
        cancellationToken.ThrowIfCancellationRequested();
        var document = ours switch
        {
            AlsDocument als => als,
            LosslessXmlDocument xml => new AlsDocument(xml, null),
            _ => throw new ArgumentException(
                $"Expected an ALS document, got '{ours.GetType().Name}'.",
                nameof(ours)),
        };
        return AlsPatcher.Apply(document, context, cancellationToken);
    }

    public TimelineProjection? ProjectTimeline(ProjectGraph graph, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(graph);
        cancellationToken.ThrowIfCancellationRequested();
        return ProjectTimelineCore(graph);
    }

    public IEntityIdAllocator CreateIdAllocator(ProjectGraph targetGraph)
    {
        ArgumentNullException.ThrowIfNull(targetGraph);
        return new AlsIdAllocator(targetGraph);
    }

    private static TimelineProjection ProjectTimelineCore(ProjectGraph graph)
    {
        const string reason = "ableton tempo map not lifted in v1";
        var tracks = new List<TimelineTrack>();
        foreach (var trackId in graph.Entity(graph.RootId).Children)
        {
            var track = graph.Entity(trackId);
            if (track.Kind != EntityKind.Track)
            {
                continue;
            }

            var clips = new List<TimelineClip>();
            var notes = new List<TimelineNote>();
            foreach (var childId in track.Children)
            {
                var child = graph.Entity(childId);
                if (child.Kind != EntityKind.Clip)
                {
                    continue;
                }

                var contentKind = child.Fields.TryGetValue("clip.kind", out var kindValue)
                    && kindValue is TextFieldValue clipKind
                    && string.Equals(clipKind.Value, "AudioClip", StringComparison.Ordinal)
                    ? TimelineContentKind.Audio
                    : TimelineContentKind.Midi;
                var clipName = child.Fields.TryGetValue("clip.name", out var nameValue)
                    && nameValue is TextFieldValue textName
                    ? textName.Value
                    : null;
                clips.Add(new TimelineClip(
                    child.Id,
                    clipName,
                    contentKind,
                    0.0,
                    0.0,
                    IsPreviewSupported: false,
                    track.Id,
                    reason));
                foreach (var noteChildId in child.Children)
                {
                    var note = graph.Entity(noteChildId);
                    if (note.Kind != EntityKind.MidiNote)
                    {
                        continue;
                    }

                    notes.Add(new TimelineNote(
                        note.Id,
                        child.Id,
                        ReadInt(note, "note.pitch"),
                        0.0,
                        0.0,
                        ReadDouble(note, "note.velocity")));
                }
            }

            tracks.Add(new TimelineTrack(
                track.Id,
                track.Name ?? string.Empty,
                clips,
                notes,
                ReadDouble(track, "volume", 1.0),
                ReadDouble(track, "pan")));
        }

        return new TimelineProjection(tracks, 0.0, reason);
    }

    private static double ReadDouble(ProjectEntity entity, string fieldName, double fallback = 0.0)
    {
        return entity.Fields.TryGetValue(fieldName, out var value) && value is NumberFieldValue number
            ? number.Value
            : fallback;
    }

    private static int ReadInt(ProjectEntity entity, string fieldName)
    {
        return entity.Fields.TryGetValue(fieldName, out var value) && value is NumberFieldValue number
            ? (int)Math.Round(number.Value, MidpointRounding.AwayFromZero)
            : 0;
    }
}
