using System.Text;
using ConflictResolutionEngine.Core.Abstractions;
using ConflictResolutionEngine.Native.Text;

namespace ConflictResolutionEngine.Tests.Native;

public sealed class LosslessChunkParserTests
{
    private const string StreamId = "test:rpp";

    private const string SampleRpp = """
        <REAPER_PROJECT 0.1 "7.0/win64" 1700000000
          RIPPLE 0
          TEMPO 120 4 4
          <TRACK {11111111-2222-3333-4444-555555555555}
            NAME Drums
            VOLPAN 0.75 -0.25 1 -1
            MUTESOLO 0 0 0
            <FXCHAIN
              BYPASS 0 0 0
              <VST "VST3: Test Synth (Synthetic)" "C:\Plugins\test_synth.vst3" 0 "" 1234
                QUJDREVGR0g=
                aGVsbG8gd29ybGQh/w==
              >
              FXID {66666666-7777-8888-9999-AAAAAAAAAAAA}
            >
            <ITEM
              POSITION 0
              LENGTH 4
              NAME `Take "One"`
              <SOURCE WAVE
                FILE "audio/kick.wav"
              >
            >
          >
        >
        """;

    [Fact]
    public void ParsesNestedChunksStructsAndQuotedParams()
    {
        var document = LosslessChunkParser.Parse(SampleRpp, StreamId);
        var project = Assert.IsType<RppChunkNode>(Assert.Single(document.Nodes));

        Assert.Equal("REAPER_PROJECT", project.Token);
        Assert.Equal(["0.1", "7.0/win64", "1700000000"], project.HeaderParams);
        Assert.False(project.HasTrailingMarker);
        Assert.Equal(project.RawHeader, project.HeaderSpan.Slice(document.Text));
        Assert.Equal(SampleRpp.IndexOf("<REAPER_PROJECT", StringComparison.Ordinal), project.Start);
        Assert.Equal(0, project.HeaderSpan.Start);

        var ripple = Assert.IsType<RppStructNode>(project.Children[0]);
        Assert.Equal("RIPPLE", ripple.Token);
        Assert.Equal(["0"], ripple.Params);
        Assert.Equal("RIPPLE", ripple.TokenSpan.Slice(document.Text));

        var track = Assert.IsType<RppChunkNode>(project.Children[2]);
        Assert.Equal("TRACK", track.Token);
        Assert.Equal(["{11111111-2222-3333-4444-555555555555}"], track.HeaderParams);

        var name = Assert.IsType<RppStructNode>(track.Children[0]);
        Assert.Equal("Drums", Assert.Single(name.Params));

        var volpan = Assert.IsType<RppStructNode>(track.Children[1]);
        Assert.Equal(["0.75", "-0.25", "1", "-1"], volpan.Params);
        Assert.Equal(4, volpan.ParamSpans.Count);
        for (var index = 0; index < volpan.Params.Count; index++)
        {
            Assert.Equal(volpan.Params[index], volpan.ParamSpans[index].Slice(document.Text));
        }

        var fxChain = FindChunk(track, "FXCHAIN");
        var vst = Assert.Single(fxChain.ChildChunks);
        Assert.Equal("VST", vst.Token);
        Assert.Equal(
            ["VST3: Test Synth (Synthetic)", "C:\\Plugins\\test_synth.vst3", "0", string.Empty, "1234"],
            vst.HeaderParams);
        Assert.Equal("\"VST3: Test Synth (Synthetic)\"", vst.HeaderParamSpans[0].Slice(document.Text));
        Assert.Equal("\"\"", vst.HeaderParamSpans[3].Slice(document.Text));

        Assert.Equal(2, vst.Children.Count);
        var firstPayload = Assert.IsType<RppRawLineNode>(vst.Children[0]);
        Assert.Equal("        QUJDREVGR0g=", firstPayload.RawLine);
        Assert.Equal(
            "        QUJDREVGR0g=",
            document.Text.Substring(firstPayload.Start, firstPayload.End - firstPayload.Start).TrimEnd('\r', '\n'));

        var item = FindChunk(track, "ITEM");
        var takeName = item.FindStruct("NAME");
        Assert.NotNull(takeName);
        Assert.Equal(["Take \"One\""], takeName.Params);
        Assert.Equal("`Take \"One\"`", takeName.ParamSpans[0].Slice(document.Text));

        var source = FindChunk(item, "SOURCE");
        Assert.Equal(["WAVE"], source.HeaderParams);
        var file = source.FindStruct("FILE");
        Assert.NotNull(file);
        Assert.Equal(["audio/kick.wav"], file.Params);
    }

    private static RppChunkNode FindChunk(RppChunkNode parent, string token)
    {
        foreach (var child in parent.ChildChunks)
        {
            if (string.Equals(child.Token, token, StringComparison.Ordinal))
            {
                return child;
            }
        }

        throw new InvalidOperationException($"Chunk '{token}' not found.");
    }

    [Fact]
    public void NoOpEncode_IsByteIdentical_IncludingCrLfAndBom()
    {
        var variants = new[]
        {
            SampleRpp,
            SampleRpp.Replace("\n", "\r\n", StringComparison.Ordinal),
            "\uFEFF" + SampleRpp,
            string.Empty,
            "RIPPLE 0",
        };

        foreach (var text in variants)
        {
            var document = LosslessChunkParser.Parse(text, StreamId);
            Assert.Equal(text, document.Text);
            Assert.Equal(text, Encoding.UTF8.GetString(document.Encode()));
            Assert.Equal(text, Encoding.UTF8.GetString(document.Apply([]).Encode()));
            Assert.Equal(StreamId, Assert.Single(document.Streams).Id);
        }
    }

    [Fact]
    public void ParsesTrailingMarkers_OnChunkHeaders()
    {
        const string text = "<PROJECT\n  <ENV +\n    PT 0 1 0\n  >\n  <TRACK <\n  >\n>\n";
        var document = LosslessChunkParser.Parse(text, StreamId);
        var project = Assert.IsType<RppChunkNode>(Assert.Single(document.Nodes));
        var env = project.ChildChunks.First();
        var track = project.ChildChunks.Last();

        Assert.Equal('+', env.TrailingMarker);
        Assert.Empty(env.HeaderParams);
        Assert.Equal("  <ENV +", env.RawHeader);
        Assert.Equal(' ', env.RawHeader[^2]);

        Assert.Equal('<', track.TrailingMarker);
        Assert.True(track.HasTrailingMarker);
        Assert.Empty(track.HeaderParams);
        Assert.Equal("  <TRACK <", track.RawHeader);

        Assert.Equal("PT", env.ChildStructs.Single().Token);
    }

    [Fact]
    public void FindByPath_ResolvesNestedNodes()
    {
        var document = LosslessChunkParser.Parse(SampleRpp, StreamId);

        var project = Assert.IsType<RppChunkNode>(document.FindByPath("0"));
        Assert.Equal("REAPER_PROJECT", project.Token);
        Assert.Equal("TEMPO", Assert.IsType<RppStructNode>(document.FindByPath("0/1")).Token);
        Assert.Equal("TRACK", Assert.IsType<RppChunkNode>(document.FindByPath("0/2")).Token);
        Assert.Equal("FXCHAIN", Assert.IsType<RppChunkNode>(document.FindByPath("0/2/3")).Token);
        Assert.Equal("VST", Assert.IsType<RppChunkNode>(document.FindByPath("0/2/3/1")).Token);
        Assert.Equal("FILE", Assert.IsType<RppStructNode>(document.FindByPath("0/2/4/3/0")).Token);

        Assert.Null(document.TryFindByPath("0/99"));
        Assert.Null(document.TryFindByPath("0//1"));
        Assert.Null(document.TryFindByPath(string.Empty));
        Assert.Throws<KeyNotFoundException>(() => document.FindByPath("0/99"));
        Assert.Throws<KeyNotFoundException>(() => document.FindByPath("0/0/0"));
        Assert.Throws<FormatException>(() => document.FindByPath("0//1"));
        Assert.Throws<KeyNotFoundException>(() => document.FindByPath(string.Empty));
    }

    [Fact]
    public void Splices_ReplaceParamSpan_AndRevalidate()
    {
        var document = LosslessChunkParser.Parse(SampleRpp, StreamId);
        var volpan = Assert.IsType<RppStructNode>(document.FindByPath("0/2/1"));
        var span = volpan.ParamSpans[0];
        Assert.Equal("0.75", span.Slice(document.Text));

        var patched = document.Apply([new TextSplice(StreamId, span.Start, span.Length, "0.50")]);

        Assert.Contains("VOLPAN 0.50 -0.25 1 -1", patched.Text, StringComparison.Ordinal);
        var patchedVolpan = Assert.IsType<RppStructNode>(patched.FindByPath("0/2/1"));
        Assert.Equal(["0.50", "-0.25", "1", "-1"], patchedVolpan.Params);
        Assert.Equal("0.75", span.Slice(document.Text));
        Assert.Equal(SampleRpp, document.Text);
    }

    [Fact]
    public void Splices_RejectOverlapBoundsAndWrongStream()
    {
        const string text = "<PROJECT\n  TEMPO 120\n>\n";
        var document = LosslessChunkParser.Parse(text, StreamId);

        Assert.Throws<ArgumentException>(() => document.Apply([new TextSplice("other:stream", 0, 1, "x")]));
        Assert.Throws<ArgumentOutOfRangeException>(() => document.Apply([new TextSplice(StreamId, 0, text.Length + 1, "x")]));
        Assert.Throws<ArgumentException>(() => document.Apply(
        [
            new TextSplice(StreamId, 0, 5, "AAAAA"),
            new TextSplice(StreamId, 3, 2, "BB"),
        ]));
    }

    [Fact]
    public void UnbalancedInput_ReportsLineNumbers()
    {
        var unbalanced = Assert.Throws<FormatException>(() => LosslessChunkParser.Parse("RIPPLE 0\n>\n", StreamId));
        Assert.Contains("line 2", unbalanced.Message, StringComparison.Ordinal);

        var unterminated = Assert.Throws<FormatException>(
            () => LosslessChunkParser.Parse("RIPPLE 0\n<TRACK x\n  NAME a\n", StreamId));
        Assert.Contains("line 2", unterminated.Message, StringComparison.Ordinal);

        var unterminatedQuote = Assert.Throws<FormatException>(
            () => LosslessChunkParser.Parse("RIPPLE 0\nNAME \"unterminated\n", StreamId));
        Assert.Contains("line 2", unterminatedQuote.Message, StringComparison.Ordinal);

        var unterminatedBacktick = Assert.Throws<FormatException>(
            () => LosslessChunkParser.Parse("NAME `open\n", StreamId));
        Assert.Contains("line 1", unterminatedBacktick.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void UnknownLines_AreKeptAsRawLines()
    {
        const string text = "  cGF5bG9hZA==\nplain\n  <ODD ?\n>\n";
        var document = LosslessChunkParser.Parse(text, StreamId);

        // The 'cGF5bG9hZA==' line is base64-like and raw; the '<ODD ?' header opens a chunk with a
        // trailing '?' parameter not treated as a marker.
        var first = Assert.IsType<RppRawLineNode>(document.Nodes[0]);
        Assert.Equal("  cGF5bG9hZA==", first.RawLine);
        var plain = Assert.IsType<RppStructNode>(document.Nodes[1]);
        Assert.Equal("plain", plain.Token);
        Assert.Empty(plain.Params);
        var odd = Assert.IsType<RppChunkNode>(document.Nodes[2]);
        Assert.Equal("ODD", odd.Token);
        Assert.Equal(["?"], odd.HeaderParams);

        Assert.Equal(text, Encoding.UTF8.GetString(document.Encode()));
    }
}
