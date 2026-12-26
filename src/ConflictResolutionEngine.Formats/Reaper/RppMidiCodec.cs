using System.Globalization;
using ConflictResolutionEngine.Native.Text;

namespace ConflictResolutionEngine.Formats.Reaper;

/// <summary>
/// One MIDI event line inside a <c>&lt;SOURCE MIDI</c> chunk. <see cref="Kind"/> is <c>E</c>
/// (delta ticks from the previous event) or <c>e</c> (absolute ticks); <see cref="Ticks"/> is the
/// value as written and <see cref="AbsoluteTicks"/> is the resolved absolute position in ticks.
/// </summary>
public sealed record RppMidiEvent(
    char Kind,
    long Ticks,
    long AbsoluteTicks,
    byte Status,
    byte Data1,
    byte Data2,
    RppStructNode Node);

/// <summary>A paired note-on/note-off (or orphan note-on with <see cref="OffTicks"/> equal to <see cref="OnTicks"/>).</summary>
public sealed record RppMidiNote(
    int Ordinal,
    long OnTicks,
    long OffTicks,
    int Pitch,
    int Velocity,
    int Channel,
    RppStructNode OnLine,
    RppStructNode? OffLine);

/// <summary>Result of parsing a <c>&lt;SOURCE MIDI</c> chunk; never thrown, failures are reported as unparsed.</summary>
public sealed record RppMidiParseResult(
    bool IsMidi,
    bool IsParsed,
    int TicksPerQuarterNote,
    IReadOnlyList<RppMidiEvent> Events,
    IReadOnlyList<RppMidiNote> Notes,
    string? Error)
{
    public static RppMidiParseResult NotMidi { get; } = new(false, false, 0, [], [], null);

    public static RppMidiParseResult Unparsed(int ticksPerQuarterNote, string error)
    {
        return new RppMidiParseResult(true, false, ticksPerQuarterNote, [], [], error);
    }
}

/// <summary>
/// Parser and serialiser for REAPER MIDI source event lines. Pinned grammar (locked by
/// <c>RppMidiCodecTests</c>):
/// <list type="bullet">
/// <item><description><c>HASDATA &lt;version&gt; &lt;ticks-per-quarter&gt; &lt;q-note-unit&gt;</c> (required; <c>960 QN</c> in practice).</description></item>
/// <item><description><c>CCINTERP &lt;n&gt;</c> and <c>PATTERN &lt;a&gt; &lt;b&gt;</c> metadata structs are ignored.</description></item>
/// <item><description><c>E &lt;delta-ticks&gt; &lt;status-hex&gt; &lt;data1-hex&gt; &lt;data2-hex&gt;</c> — delta ticks from the previous event.</description></item>
/// <item><description><c>e &lt;absolute-ticks&gt; &lt;status-hex&gt; &lt;data1-hex&gt; &lt;data2-hex&gt;</c> — absolute ticks.</description></item>
/// </list>
/// Status/data bytes are exactly two hexadecimal digits. Note-on (status <c>9n</c>, velocity &gt; 0)
/// and note-off (status <c>8n</c> or <c>9n</c> with velocity 0) messages are paired FIFO per
/// <c>(channel, pitch)</c>; an unmatched note-on becomes a zero-length note. Anything else (a raw
/// non-blank line, an unknown struct token, a chunk, a wrong parameter count, a bad hex byte or a
/// missing <c>HASDATA</c>) makes the whole source unparsed — this class never throws.
/// </summary>
public static class RppMidiCodec
{
    private const string HasDataToken = "HASDATA";

    private static readonly HashSet<string> MetadataTokens = new(["HASDATA", "CCINTERP", "PATTERN"], StringComparer.Ordinal);

    /// <summary>Parses a <c>&lt;SOURCE MIDI</c> chunk into events and notes.</summary>
    public static RppMidiParseResult ParseSource(RppChunkNode sourceChunk)
    {
        ArgumentNullException.ThrowIfNull(sourceChunk);
        if (!string.Equals(sourceChunk.Token, "SOURCE", StringComparison.Ordinal)
            || sourceChunk.HeaderParams.Count == 0
            || !string.Equals(sourceChunk.HeaderParams[0], "MIDI", StringComparison.OrdinalIgnoreCase))
        {
            return RppMidiParseResult.NotMidi;
        }

        var ticksPerQuarter = 0;
        var rawEvents = new List<RppMidiEvent>();
        foreach (var child in sourceChunk.Children)
        {
            switch (child)
            {
                case RppStructNode structure:
                    if (RppNoiseFields.IsNoise(structure.Token))
                    {
                        continue;
                    }

                    if (string.Equals(structure.Token, HasDataToken, StringComparison.Ordinal))
                    {
                        if (structure.Params.Count < 2
                            || !int.TryParse(structure.Params[1], NumberStyles.None, CultureInfo.InvariantCulture, out ticksPerQuarter)
                            || ticksPerQuarter <= 0)
                        {
                            return RppMidiParseResult.Unparsed(0, "HASDATA ticks-per-quarter is missing or invalid");
                        }

                        continue;
                    }

                    if (MetadataTokens.Contains(structure.Token))
                    {
                        continue;
                    }

                    if (structure.Token is "E" or "e")
                    {
                        if (!TryParseEventLine(structure, out var parsed, out var parseError) || parsed is null)
                        {
                            return RppMidiParseResult.Unparsed(ticksPerQuarter, parseError ?? "invalid MIDI event line");
                        }

                        rawEvents.Add(parsed);
                        continue;
                    }

                    return RppMidiParseResult.Unparsed(ticksPerQuarter, $"unsupported MIDI struct '{structure.Token}'");
                case RppRawLineNode raw:
                    if (raw.RawLine.Trim().Length == 0)
                    {
                        continue;
                    }

                    return RppMidiParseResult.Unparsed(ticksPerQuarter, "unsupported raw line in MIDI source");
                case RppChunkNode chunk:
                    return RppMidiParseResult.Unparsed(ticksPerQuarter, $"unsupported chunk '<{chunk.Token}>' in MIDI source");
                default:
                    return RppMidiParseResult.Unparsed(ticksPerQuarter, "unsupported node in MIDI source");
            }
        }

        if (ticksPerQuarter <= 0)
        {
            return RppMidiParseResult.Unparsed(0, "HASDATA ticks-per-quarter is missing");
        }

        var events = new List<RppMidiEvent>(rawEvents.Count);
        var currentTicks = 0L;
        foreach (var rawEvent in rawEvents)
        {
            currentTicks = rawEvent.Kind == 'E' ? currentTicks + rawEvent.Ticks : rawEvent.Ticks;
            events.Add(rawEvent with { AbsoluteTicks = currentTicks });
        }

        var notes = BuildNotes(events);
        return new RppMidiParseResult(true, true, ticksPerQuarter, events, notes, null);
    }

    /// <summary>Parses one event struct line (<c>E</c>/<c>e</c> + four parameters).</summary>
    public static bool TryParseEventLine(RppStructNode node, out RppMidiEvent? midiEvent, out string? error)
    {
        ArgumentNullException.ThrowIfNull(node);
        midiEvent = null;
        error = null;
        if (node.Token is not ("E" or "e"))
        {
            error = $"struct '{node.Token}' is not a MIDI event line";
            return false;
        }

        if (node.Params.Count != 4)
        {
            error = $"event line '{node.RawLine.Trim()}' must have 4 parameters";
            return false;
        }

        if (!long.TryParse(node.Params[0], NumberStyles.None, CultureInfo.InvariantCulture, out var ticks) || ticks < 0)
        {
            error = $"event line '{node.RawLine.Trim()}' has an invalid tick count";
            return false;
        }

        if (!TryParseHexByte(node.Params[1], out var status)
            || !TryParseHexByte(node.Params[2], out var data1)
            || !TryParseHexByte(node.Params[3], out var data2))
        {
            error = $"event line '{node.RawLine.Trim()}' has a non-hex status or data byte";
            return false;
        }

        midiEvent = new RppMidiEvent(node.Token[0], ticks, ticks, status, data1, data2, node);
        return true;
    }

    /// <summary>Formats an event as the canonical lowercase-hex event line (<c>E 0 90 3c 64</c>).</summary>
    public static string FormatEventLine(RppMidiEvent midiEvent)
    {
        ArgumentNullException.ThrowIfNull(midiEvent);
        return string.Create(
            CultureInfo.InvariantCulture,
            $"{midiEvent.Kind} {midiEvent.Ticks} {midiEvent.Status:x2} {midiEvent.Data1:x2} {midiEvent.Data2:x2}");
    }

    /// <summary>Canonical text of the note's on/off event lines, used as the note's native digest input.</summary>
    public static string CanonicalNoteText(RppMidiNote note)
    {
        ArgumentNullException.ThrowIfNull(note);
        var text = string.Create(
            CultureInfo.InvariantCulture,
            $"on {note.OnTicks} {note.Pitch} {note.Velocity} {note.Channel}");
        if (note.OffLine is not null)
        {
            text += string.Create(
                CultureInfo.InvariantCulture,
                $"\noff {note.OffTicks} {note.Pitch} {note.Channel}");
        }

        return text;
    }

    private static List<RppMidiNote> BuildNotes(IReadOnlyList<RppMidiEvent> events)
    {
        var queues = new Dictionary<(int Channel, int Pitch), Queue<RppMidiEvent>>();
        var matchedLines = new HashSet<RppStructNode>();
        var notes = new List<RppMidiNote>();
        foreach (var midiEvent in events)
        {
            var type = midiEvent.Status & 0xF0;
            var channel = midiEvent.Status & 0x0F;
            var pitch = (int)midiEvent.Data1;
            if (type == 0x90 && midiEvent.Data2 > 0)
            {
                if (!queues.TryGetValue((channel, pitch), out var queue))
                {
                    queue = new Queue<RppMidiEvent>();
                    queues.Add((channel, pitch), queue);
                }

                queue.Enqueue(midiEvent);
                continue;
            }

            var isNoteOff = type == 0x80 || (type == 0x90 && midiEvent.Data2 == 0);
            if (isNoteOff
                && queues.TryGetValue((channel, pitch), out var pending)
                && pending.Count > 0)
            {
                var on = pending.Dequeue();
                matchedLines.Add(on.Node);
                notes.Add(new RppMidiNote(
                    0,
                    on.AbsoluteTicks,
                    midiEvent.AbsoluteTicks,
                    pitch,
                    on.Data2,
                    channel,
                    on.Node,
                    midiEvent.Node));
            }
        }

        foreach (var midiEvent in events)
        {
            var type = midiEvent.Status & 0xF0;
            if (type == 0x90 && midiEvent.Data2 > 0 && !matchedLines.Contains(midiEvent.Node))
            {
                notes.Add(new RppMidiNote(
                    0,
                    midiEvent.AbsoluteTicks,
                    midiEvent.AbsoluteTicks,
                    midiEvent.Data1,
                    midiEvent.Data2,
                    midiEvent.Status & 0x0F,
                    midiEvent.Node,
                    null));
            }
        }

        notes.Sort(static (left, right) =>
        {
            var byOn = left.OnTicks.CompareTo(right.OnTicks);
            if (byOn != 0)
            {
                return byOn;
            }

            var byPitch = left.Pitch.CompareTo(right.Pitch);
            if (byPitch != 0)
            {
                return byPitch;
            }

            var byChannel = left.Channel.CompareTo(right.Channel);
            return byChannel != 0 ? byChannel : left.OnLine.Start.CompareTo(right.OnLine.Start);
        });
        for (var index = 0; index < notes.Count; index++)
        {
            notes[index] = notes[index] with { Ordinal = index };
        }

        return notes;
    }

    private static bool TryParseHexByte(string text, out byte value)
    {
        value = 0;
        return text.Length == 2 && byte.TryParse(text, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out value);
    }
}
