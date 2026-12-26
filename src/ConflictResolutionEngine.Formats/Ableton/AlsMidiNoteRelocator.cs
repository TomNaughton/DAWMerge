using System.Globalization;
using System.Text;
using ConflictResolutionEngine.Core.Model;
using ConflictResolutionEngine.Formats.Patching;
using ConflictResolutionEngine.Native.Text;

namespace ConflictResolutionEngine.Formats.Ableton;

/// <summary>Result of rebuilding a clip's MIDI notes into pitch-grouped <c>KeyTrack</c> elements.</summary>
public sealed record AlsNoteRebuildResult(
    IReadOnlyList<string> KeyTracks,
    int NextNoteId,
    IReadOnlyList<string> Issues);

/// <summary>
/// Rebuilds the MIDI note layout of a clip: notes are grouped under the <c>KeyTrack</c> whose
/// <c>MidiKey</c> equals the note pitch (so a pitch change moves a note to the matching
/// <c>KeyTrack</c>, creating one when absent) and each <c>MidiNoteEvent</c> carries its merged
/// <c>NoteId</c>. <see cref="AlsNoteRebuildResult.NextNoteId"/> is the value the clip's
/// <c>NoteIdGenerator/NextId</c> must exceed.
/// </summary>
public static class AlsMidiNoteRelocator
{
    public static AlsNoteRebuildResult Rebuild(ProjectGraph mergedGraph, EntityId clipId)
    {
        ArgumentNullException.ThrowIfNull(mergedGraph);
        var issues = new List<string>();
        if (!mergedGraph.TryGetEntity(clipId, out var clip) || clip is null)
        {
            issues.Add($"Clip '{clipId}' is missing from the merged graph.");
            return new AlsNoteRebuildResult([], 1, issues);
        }

        var groups = new List<(string Pitch, List<AlsNoteSpec> Notes)>();
        var groupIndex = new Dictionary<string, int>(StringComparer.Ordinal);
        var highestNoteId = 0;
        foreach (var childId in clip.Children)
        {
            if (!mergedGraph.TryGetEntity(childId, out var note) || note is null || note.Kind != EntityKind.MidiNote)
            {
                continue;
            }

            var spec = BuildSpec(childId, note, issues);
            if (int.TryParse(spec.NoteId, NumberStyles.Integer, CultureInfo.InvariantCulture, out var numeric)
                && numeric + 1 > highestNoteId)
            {
                highestNoteId = numeric + 1;
            }

            if (!groupIndex.TryGetValue(spec.PitchGroup, out var index))
            {
                index = groups.Count;
                groupIndex[spec.PitchGroup] = index;
                groups.Add((spec.PitchRaw, []));
            }

            groups[index].Notes.Add(spec);
        }

        var keyTracks = new List<string>(groups.Count);
        for (var index = 0; index < groups.Count; index++)
        {
            keyTracks.Add(BuildKeyTrack(index, groups[index].Pitch, groups[index].Notes));
        }

        return new AlsNoteRebuildResult(keyTracks, Math.Max(highestNoteId, 1), issues);
    }

    private static AlsNoteSpec BuildSpec(EntityId entityId, ProjectEntity note, List<string> issues)
    {
        var noteId = ExtractNoteId(entityId.LocalId);
        if (noteId is null)
        {
            issues.Add($"Merged note id '{entityId}' cannot be written as an ALS NoteId attribute.");
            noteId = "0";
        }

        var pitchRaw = PatchSupport.FormatValue(Field(note, "note.pitch"));
        if (string.IsNullOrEmpty(pitchRaw))
        {
            pitchRaw = "0";
        }

        var enabled = note.Fields.TryGetValue("note.enabled", out var enabledValue) && enabledValue is BoolFieldValue boolean
            ? boolean.Value
            : (bool?)null;
        return new AlsNoteSpec(
            pitchRaw,
            pitchRaw,
            DefaultRaw(Field(note, "note.time"), "0"),
            DefaultRaw(Field(note, "note.duration"), "0"),
            DefaultRaw(Field(note, "note.velocity"), "0"),
            DefaultRaw(Field(note, "note.offVelocity"), "0"),
            noteId,
            enabled);
    }

    private static FieldValue? Field(ProjectEntity entity, string name)
    {
        return entity.Fields.TryGetValue(name, out var value) ? value : null;
    }

    private static string DefaultRaw(FieldValue? value, string fallback)
    {
        var raw = PatchSupport.FormatValue(value);
        return string.IsNullOrEmpty(raw) ? fallback : raw;
    }

    private static string? ExtractNoteId(string localId)
    {
        const string prefix = "als:note:";
        if (!localId.StartsWith(prefix, StringComparison.Ordinal))
        {
            return null;
        }

        var trailing = localId[(localId.LastIndexOf(':') + 1)..];
        return trailing.Length > 0
            && int.TryParse(trailing, NumberStyles.Integer, CultureInfo.InvariantCulture, out _)
            ? trailing
            : null;
    }

    private static string BuildKeyTrack(int index, string pitchRaw, IReadOnlyList<AlsNoteSpec> notes)
    {
        var builder = new StringBuilder();
        builder.Append("<KeyTrack Id=\"")
            .Append(index.ToString(CultureInfo.InvariantCulture))
            .Append("\"><Notes>");
        foreach (var note in notes)
        {
            builder.Append("<MidiNoteEvent Time=\"")
                .Append(Escape(note.TimeRaw))
                .Append("\" Duration=\"")
                .Append(Escape(note.DurationRaw))
                .Append("\" Velocity=\"")
                .Append(Escape(note.VelocityRaw))
                .Append("\" OffVelocity=\"")
                .Append(Escape(note.OffVelocityRaw))
                .Append("\" NoteId=\"")
                .Append(Escape(note.NoteId))
                .Append('"');
            if (note.Enabled is { } enabled)
            {
                builder.Append(" IsEnabled=\"").Append(enabled ? "true" : "false").Append('"');
            }

            builder.Append("/>");
        }

        builder.Append("</Notes><MidiKey Value=\"")
            .Append(Escape(pitchRaw))
            .Append("\"/></KeyTrack>");
        return builder.ToString();
    }

    private static string Escape(string value)
    {
        return XmlTextWriter.EscapeAttribute(value);
    }

    private sealed record AlsNoteSpec(
        string PitchGroup,
        string PitchRaw,
        string TimeRaw,
        string DurationRaw,
        string VelocityRaw,
        string OffVelocityRaw,
        string NoteId,
        bool? Enabled);
}