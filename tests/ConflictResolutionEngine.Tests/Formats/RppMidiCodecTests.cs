using ConflictResolutionEngine.Formats.Reaper;
using ConflictResolutionEngine.Native.Text;

namespace ConflictResolutionEngine.Tests.Formats;

public sealed class RppMidiCodecTests
{
    private const string StreamId = "test:rpp";

    [Fact]
    public void ParseSource_PairsNotes_AndResolvesDeltaAndAbsoluteTicks()
    {
        var source = ParseSourceChunk(
            "HASDATA 1 960 QN",
            "CCINTERP 32",
            "PATTERN 0 16",
            "E 0 b0 7b 00",
            "E 0 90 3c 64",
            "e 480 80 3c 00",
            "E 0 90 40 50",
            "E 960 80 40 00");

        var result = RppMidiCodec.ParseSource(source);

        Assert.True(result.IsMidi);
        Assert.True(result.IsParsed);
        Assert.Null(result.Error);
        Assert.Equal(960, result.TicksPerQuarterNote);
        Assert.Equal([0L, 0L, 480L, 480L, 1440L], result.Events.Select(item => item.AbsoluteTicks).ToArray());
        Assert.Equal("E 0 90 3c 64", RppMidiCodec.FormatEventLine(result.Events[1]));

        Assert.Equal(2, result.Notes.Count);
        var first = result.Notes[0];
        Assert.Equal(0, first.Ordinal);
        Assert.Equal(0, first.OnTicks);
        Assert.Equal(480, first.OffTicks);
        Assert.Equal(60, first.Pitch);
        Assert.Equal(100, first.Velocity);
        Assert.Equal(0, first.Channel);
        Assert.NotNull(first.OffLine);

        var second = result.Notes[1];
        Assert.Equal(1, second.Ordinal);
        Assert.Equal(480, second.OnTicks);
        Assert.Equal(1440, second.OffTicks);
        Assert.Equal(64, second.Pitch);
        Assert.Equal(80, second.Velocity);
        Assert.Equal(0, second.Channel);
    }

    [Fact]
    public void ParseSource_NoteOnZeroVelocity_IsNoteOff_AndUnmatchedNoteOnHasZeroLength()
    {
        var source = ParseSourceChunk(
            "HASDATA 1 960 QN",
            "E 0 90 3c 50",
            "E 240 90 3c 00",
            "E 0 91 3e 40");

        var result = RppMidiCodec.ParseSource(source);

        Assert.True(result.IsParsed);
        Assert.Equal(2, result.Notes.Count);
        var paired = result.Notes[0];
        Assert.Equal(60, paired.Pitch);
        Assert.Equal(80, paired.Velocity);
        Assert.Equal(0, paired.Channel);
        Assert.Equal(0, paired.OnTicks);
        Assert.Equal(240, paired.OffTicks);

        var unmatched = result.Notes[1];
        Assert.Equal(62, unmatched.Pitch);
        Assert.Equal(64, unmatched.Velocity);
        Assert.Equal(1, unmatched.Channel);
        Assert.Equal(240, unmatched.OnTicks);
        Assert.Equal(240, unmatched.OffTicks);
        Assert.Null(unmatched.OffLine);
    }

    [Fact]
    public void ParseSource_IgnoresNoiseStructs_AndNonMidiSourceIsNotMidi()
    {
        var noiseSource = ParseSourceChunk(
            "HASDATA 1 480 QN",
            "DOCKED 1",
            "E 0 90 3c 64",
            "E 480 80 3c 00");
        var parsed = RppMidiCodec.ParseSource(noiseSource);
        Assert.True(parsed.IsParsed);
        Assert.Equal(480, parsed.TicksPerQuarterNote);
        Assert.Single(parsed.Notes);

        var wave = ParseSourceChunk(["FILE \"audio/kick.wav\""], "SOURCE WAVE");
        var notMidi = RppMidiCodec.ParseSource(wave);
        Assert.False(notMidi.IsMidi);
        Assert.False(notMidi.IsParsed);
        Assert.Empty(notMidi.Notes);
    }

    [Fact]
    public void TryParseEventLine_AndFormatEventLine_RoundTrip()
    {
        var structure = ParseStruct("E 0 90 3c 64");

        Assert.True(RppMidiCodec.TryParseEventLine(structure, out var parsed, out var error));
        Assert.Null(error);
        Assert.NotNull(parsed);
        Assert.Equal("E 0 90 3c 64", RppMidiCodec.FormatEventLine(parsed!));
        Assert.Equal('E', parsed!.Kind);
        Assert.Equal(0, parsed.Ticks);
        Assert.Equal(0x90, parsed.Status);
        Assert.Equal(0x3C, parsed.Data1);
        Assert.Equal(0x64, parsed.Data2);

        var uppercase = ParseStruct("e 48 9A 3C 0F");
        Assert.True(RppMidiCodec.TryParseEventLine(uppercase, out var normalized, out _));
        Assert.Equal("e 48 9a 3c 0f", RppMidiCodec.FormatEventLine(normalized!));
        Assert.False(RppMidiCodec.TryParseEventLine(ParseStruct("NOPE 0 90 3c 64"), out _, out _));
    }

    [Fact]
    public void ParseSource_UnsupportedInput_ReturnsUnparsed_NeverThrows()
    {
        var inputs = new[]
        {
            ParseSourceChunk("E 0 90 3c 64", "E 480 80 3c 00"),
            ParseSourceChunk("HASDATA 1 nope QN", "E 0 90 3c 64"),
            ParseSourceChunk("HASDATA 1 960 QN", "E 0 9g 3c 64"),
            ParseSourceChunk("HASDATA 1 960 QN", "E 0 90 3c"),
            ParseSourceChunk("HASDATA 1 960 QN", "E 0 90 3c 64 00"),
            ParseSourceChunk("HASDATA 1 960 QN", "FOO 1 2"),
            ParseSourceChunk("HASDATA 1 960 QN", "not a struct"),
            ParseProjectSource("<SOURCE MIDI\n    HASDATA 1 960 QN\n    <ODD\n    >\n  >\n"),
        };

        foreach (var source in inputs)
        {
            var result = RppMidiCodec.ParseSource(source);
            Assert.True(result.IsMidi);
            Assert.False(result.IsParsed);
            Assert.Empty(result.Notes);
            Assert.Empty(result.Events);
            Assert.False(string.IsNullOrEmpty(result.Error));
        }
    }

    private static RppChunkNode ParseSourceChunk(params string[] lines)
    {
        return ParseSourceChunk(lines, "SOURCE MIDI");
    }

    private static RppChunkNode ParseSourceChunk(string[] lines, string header)
    {
        var builder = new System.Text.StringBuilder();
        builder.Append("<REAPER_PROJECT 0.1 \"7.0/win64\" 0\n");
        builder.Append("  <").Append(header).Append('\n');
        foreach (var line in lines)
        {
            builder.Append("    ").Append(line).Append('\n');
        }

        builder.Append("  >\n>\n");
        return FirstChildChunk(builder.ToString());
    }

    private static RppChunkNode ParseProjectSource(string sourceChunk)
    {
        return FirstChildChunk("<REAPER_PROJECT 0.1 \"7.0/win64\" 0\n  " + sourceChunk + ">\n");
    }

    private static RppChunkNode FirstChildChunk(string text)
    {
        var document = LosslessChunkParser.Parse(text, StreamId);
        var project = Assert.IsType<RppChunkNode>(Assert.Single(document.Nodes));
        return Assert.Single(project.ChildChunks);
    }

    private static RppStructNode ParseStruct(string line)
    {
        var document = LosslessChunkParser.Parse("<PROJECT\n  " + line + "\n>\n", StreamId);
        var project = Assert.IsType<RppChunkNode>(Assert.Single(document.Nodes));
        return Assert.Single(project.ChildStructs);
    }
}
