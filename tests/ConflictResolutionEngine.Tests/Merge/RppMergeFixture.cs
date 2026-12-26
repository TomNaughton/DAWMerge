using System.Globalization;
using System.Text;
using ConflictResolutionEngine.Core.Abstractions;
using ConflictResolutionEngine.Core.Model;
using ConflictResolutionEngine.Formats.Reaper;
using ConflictResolutionEngine.Native.Text;
using ConflictResolutionEngine.Tests.Fixtures;

namespace ConflictResolutionEngine.Tests.Merge;

/// <summary>REAPER RPP fixture with three tracks, a MIDI item and plugin FX for merge scenarios.</summary>
public sealed class RppMergeFixture : IMergeFixture
{
    private const string Seed = "conformance";

    public string Name => "reaper.rpp";

    public IProjectAdapter Adapter { get; } = new ReaperRppAdapter();

    public string FileName => "project.rpp";

    public byte[] Base => CreateBaseBuilder().BuildBytes();

    public EntityId TrackA => new(EntityKind.Track, "rpp:track:" + GuidFor("drums"));

    public EntityId TrackB => new(EntityKind.Track, "rpp:track:" + GuidFor("bass"));

    public EntityId TrackC => new(EntityKind.Track, "rpp:track:" + GuidFor("keys"));

    public EntityId ClipA => new(EntityKind.Clip, "rpp:item:" + GuidFor("item-midi"));

    public EntityId PluginDevice => new(EntityKind.Device, "rpp:fx:" + GuidFor("fx-vst"));

    public EntityId NoteA1 => new(
        EntityKind.MidiNote,
        "~n:note:rpp:item:" + GuidFor("item-midi") + ":0:60");

    public string NotePitchField => "note.pitch";

    public string NoteVelocityField => "note.velocity";

    public string VolumeField => "volume";

    public string PanField => "pan";

    public double ChangedNoteVelocity => 111.0;

    public int AddedNotePitch => 67;

    public int MovedPitch => 61;

    public string AddedTrackToken => RppFixtureBuilder.GuidFor(Seed, "added");

    public ProjectGraph Lift(byte[] bytes)
    {
        var document = Adapter.Codec.Decode(bytes, FileName);
        return Adapter.Lift(document, LiftOptions.Default, CancellationToken.None);
    }

    public byte[] EditTrackName(byte[] bytes, EntityId track, string name)
    {
        return Edit(bytes, text => ReplaceInBlock(
            text,
            GuidTokenOf(track),
            block => ReplaceFirstLine(
                block,
                line => line.TrimStart().StartsWith("NAME \"", StringComparison.Ordinal),
                "NAME \"" + name + "\"")));
    }

    public byte[] EditTrackVolume(byte[] bytes, EntityId track, double value)
    {
        return Edit(bytes, text => ReplaceInBlock(text, GuidTokenOf(track), block => ReplaceVolpan(block, value, null)));
    }

    public byte[] EditTrackPan(byte[] bytes, EntityId track, double value)
    {
        return Edit(bytes, text => ReplaceInBlock(text, GuidTokenOf(track), block => ReplaceVolpan(block, null, value)));
    }

    public byte[] AddTrack(byte[] bytes, string token, string name)
    {
        return Edit(bytes, text =>
        {
            var block = "  <TRACK " + token + "\n"
                + "    NAME \"" + name + "\"\n"
                + "    PEAKCOL 16576\n"
                + "    BEAT 0\n"
                + "    VOLPAN 1 0 1 -1\n"
                + "    MUTESOLO 0 0 0\n"
                + "    TRACKID " + RppFixtureBuilder.GuidFor(Seed, "added-trackid:" + token) + "\n"
                + "  >\n";
            var insertAt = text.LastIndexOf(">\n", StringComparison.Ordinal);
            return text[..insertAt] + block + text[insertAt..];
        });
    }

    public byte[] RemoveTrack(byte[] bytes, EntityId track)
    {
        return Edit(bytes, text =>
        {
            var (start, end) = FindBlock(text, GuidTokenOf(track));
            return text[..start] + text[end..];
        });
    }

    public byte[] ReorderTracks(byte[] bytes, params EntityId[] order)
    {
        return Edit(bytes, text =>
        {
            var blocks = FindTopLevelTracks(text);
            var byToken = new Dictionary<string, (int Start, int End, string Token, string Text)>(StringComparer.Ordinal);
            foreach (var block in blocks)
            {
                byToken[block.Token] = block;
            }

            var desired = new List<(int Start, int End, string Token, string Text)>();
            var chosen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var trackId in order)
            {
                var token = GuidTokenOf(trackId);
                chosen.Add(token);
                if (!byToken.TryGetValue(token, out var entry))
                {
                    Assert.Fail("Missing track token " + token + " in [" + string.Join(", ", byToken.Keys) + "]");
                }

                desired.Add(entry);
            }

            foreach (var block in blocks)
            {
                if (!chosen.Contains(block.Token))
                {
                    desired.Add(block);
                }
            }

            var first = blocks[0];
            var last = blocks[^1];
            var replacement = string.Concat(desired.Select(block => block.Text));
            return text[..first.Start] + replacement + text[last.End..];
        });
    }

    public byte[] AddTrailingNote(byte[] bytes)
    {
        return Edit(bytes, text => text.Replace(
            "        E 960 80 40 00\n",
            "        E 960 80 40 00\n        E 0 90 43 5a\n        E 480 80 43 00\n",
            StringComparison.Ordinal));
    }

    public byte[] ChangeNoteVelocity(byte[] bytes, EntityId note)
    {
        _ = note;
        return Edit(bytes, text => text.Replace(
            "E 0 90 3c 64",
            "E 0 90 3c " + ((int)ChangedNoteVelocity).ToString("x2", CultureInfo.InvariantCulture),
            StringComparison.Ordinal));
    }

    public byte[] RemoveNote(byte[] bytes, EntityId note)
    {
        _ = note;
        return Edit(bytes, text => text
            .Replace("        E 0 90 3c 64\n", string.Empty, StringComparison.Ordinal)
            .Replace("        E 0 80 3c 00\n", string.Empty, StringComparison.Ordinal));
    }

    public byte[] ChangeNotePitch(byte[] bytes, EntityId note)
    {
        _ = note;
        var pitchHex = MovedPitch.ToString("x2", CultureInfo.InvariantCulture);
        return Edit(bytes, text => text
            .Replace("E 0 90 3c 64", "E 0 90 " + pitchHex + " 64", StringComparison.Ordinal)
            .Replace("E 0 80 3c 00", "E 0 80 " + pitchHex + " 00", StringComparison.Ordinal));
    }

    public byte[] ChangePluginState(byte[] bytes, EntityId device, byte[] stateBytes)
    {
        _ = device;
        var document = Assert.IsType<LosslessChunkDocument>(Adapter.Codec.Decode(bytes, FileName));
        var chunk = FindFirstChunk(document, "VST");
        var patched = document.Apply([RppPluginChunkCodec.RewriteBlob(chunk, stateBytes)]);
        return Adapter.Codec.Encode(patched);
    }

    public byte[] ChangeOpaque(byte[] bytes, EntityId track, int variant)
    {
        return Edit(bytes, text => ReplaceInBlock(
            text,
            GuidTokenOf(track),
            block => ReplaceOnce(
                block,
                "    BEAT 0\n",
                "    BEAT 0\n    CUSTOMDATA " + (variant == 1 ? "42" : "43") + "\n")));
    }

    private static string ReplaceOnce(string text, string oldValue, string newValue)
    {
        var index = text.IndexOf(oldValue, StringComparison.Ordinal);
        return index < 0
            ? text
            : text[..index] + newValue + text[(index + oldValue.Length)..];
    }

    private byte[] Edit(byte[] bytes, Func<string, string> edit)
    {
        var document = Assert.IsType<LosslessChunkDocument>(Adapter.Codec.Decode(bytes, FileName));
        var text = edit(document.Text);
        var parsed = LosslessChunkParser.Parse(text, RppCodec.StreamId, RppCodec.FormatIdValue, RppCodec.ContainerKind);
        return Adapter.Codec.Encode(parsed);
    }

    private static string GuidFor(string label) => RppFixtureBuilder.GuidFor(Seed, label);

    private static string GuidTokenOf(EntityId track) => track.LocalId["rpp:track:".Length..];

    private static (int Start, int End) FindBlock(string text, string token)
    {
        var header = "  <TRACK " + token;
        var start = text.IndexOf(header, StringComparison.Ordinal);
        Assert.True(start >= 0, $"Track block '{token}' was not found.");
        var end = text.IndexOf("\n  >\n", start, StringComparison.Ordinal) + 5;
        return (start, end);
    }

    private static List<(int Start, int End, string Token, string Text)> FindTopLevelTracks(string text)
    {
        var blocks = new List<(int Start, int End, string Token, string Text)>();
        var position = 0;
        while (true)
        {
            var lineBreak = text.IndexOf("\n  <TRACK ", position, StringComparison.Ordinal);
            if (lineBreak < 0)
            {
                break;
            }

            var start = lineBreak + 1;
            var headerEnd = text.IndexOf('\n', start);
            var token = text[(start + "  <TRACK ".Length)..headerEnd].Trim();
            var end = text.IndexOf("\n  >\n", start, StringComparison.Ordinal) + 5;
            blocks.Add((start, end, token, text[start..end]));
            position = end - 1;
        }

        return blocks;
    }

    private static string ReplaceInBlock(string text, string token, Func<string, string> edit)
    {
        var (start, end) = FindBlock(text, token);
        return text[..start] + edit(text[start..end]) + text[end..];
    }

    private static string ReplaceFirstLine(string block, Func<string, bool> predicate, string newContent)
    {
        var lines = block.Split('\n');
        for (var index = 0; index < lines.Length; index++)
        {
            if (predicate(lines[index]))
            {
                var indent = lines[index][..(lines[index].Length - lines[index].TrimStart().Length)];
                lines[index] = indent + newContent;
                break;
            }
        }

        return string.Join('\n', lines);
    }

    private static string ReplaceVolpan(string block, double? volume, double? pan)
    {
        var lines = block.Split('\n');
        for (var index = 0; index < lines.Length; index++)
        {
            var trimmed = lines[index].TrimStart();
            if (!trimmed.StartsWith("VOLPAN ", StringComparison.Ordinal))
            {
                continue;
            }

            var indent = lines[index][..(lines[index].Length - trimmed.Length)];
            var tokens = trimmed.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
            if (volume is { } volumeValue)
            {
                tokens[1] = volumeValue.ToString("R", CultureInfo.InvariantCulture);
            }

            if (pan is { } panValue)
            {
                tokens[2] = panValue.ToString("R", CultureInfo.InvariantCulture);
            }

            lines[index] = indent + string.Join(' ', tokens);
            break;
        }

        return string.Join('\n', lines);
    }

    private static RppChunkNode FindFirstChunk(LosslessChunkDocument document, string token)
    {
        foreach (var node in document.Nodes)
        {
            var found = FindChunk(node, token);
            if (found is not null)
            {
                return found;
            }
        }

        throw new InvalidOperationException($"Chunk '<{token}>' was not found.");
    }

    private static RppChunkNode? FindChunk(RppNode node, string token)
    {
        if (node is not RppChunkNode chunk)
        {
            return null;
        }

        if (string.Equals(chunk.Token, token, StringComparison.Ordinal))
        {
            return chunk;
        }

        foreach (var child in chunk.ChildChunks)
        {
            var found = FindChunk(child, token);
            if (found is not null)
            {
                return found;
            }
        }

        return null;
    }

    private static RppFixtureBuilder CreateBaseBuilder()
    {
        var builder = RppFixtureBuilder.CreateRich(Seed);
        builder.WithTrack("Keys", GuidFor("keys"));
        return builder;
    }
}