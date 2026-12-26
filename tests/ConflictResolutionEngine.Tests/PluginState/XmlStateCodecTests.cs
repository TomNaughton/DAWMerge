using System.Text;
using ConflictResolutionEngine.Core.Model;
using ConflictResolutionEngine.PluginState.Text;
using ConflictResolutionEngine.Tests.Fixtures;

namespace ConflictResolutionEngine.Tests.PluginState;

public sealed class XmlStateCodecTests
{
    private static readonly XmlStateCodec Codec = new();

    [Fact]
    public void TryDecode_FlattensAttributesAndElementText()
    {
        const string Text = "<root version=\"1\"><gain>0.5</gain><info id=\"x\" name=\"y\">hello</info><empty/></root>";
        var payload = PluginStateFixtureBuilder.Utf8(Text);

        Assert.True(Codec.TryDecode(payload, out var snapshot, out var reason));
        Assert.Null(reason);
        Assert.NotNull(snapshot);
        Assert.Equal("xml.elements", snapshot!.Method);
        Assert.True(snapshot.IsComplete);
        Assert.Equal(ContentHash.Of(payload), snapshot.BlobHash);
        Assert.Equal(
            ["@version", "0#text", "1@id", "1@name", "1#text"],
            snapshot.Parameters.Select(parameter => parameter.Id).ToArray());

        var version = Find(snapshot, "@version");
        Assert.Null(version.Module);
        Assert.Equal("version", version.Name);
        Assert.Equal(1.0, version.Normalized);
        Assert.Equal("1", version.Display);

        var gain = Find(snapshot, "0#text");
        Assert.Equal("0", gain.Module);
        Assert.Equal("#text", gain.Name);
        Assert.Equal(0.5, gain.Normalized);
        Assert.Equal("0.5", gain.Display);

        var id = Find(snapshot, "1@id");
        Assert.Equal("1", id.Module);
        Assert.Equal("id", id.Name);
        Assert.Null(id.Normalized);
        Assert.Equal("x", id.Display);

        var text = Find(snapshot, "1#text");
        Assert.Null(text.Normalized);
        Assert.Equal("hello", text.Display);
    }

    [Fact]
    public void TryDecode_CommentsCDataAndMixedContent_MarkSnapshotIncomplete()
    {
        var commented = PluginStateFixtureBuilder.Utf8("<root><!-- note --><gain>0.5</gain></root>");
        Assert.True(Codec.TryDecode(commented, out var commentedSnapshot, out _));
        Assert.False(commentedSnapshot!.IsComplete);

        var cdata = PluginStateFixtureBuilder.Utf8("<root><data><![CDATA[x]]></data></root>");
        Assert.True(Codec.TryDecode(cdata, out var cdataSnapshot, out _));
        Assert.False(cdataSnapshot!.IsComplete);

        var mixed = PluginStateFixtureBuilder.Utf8("<root>text<gain>0.5</gain></root>");
        Assert.True(Codec.TryDecode(mixed, out var mixedSnapshot, out _));
        Assert.False(mixedSnapshot!.IsComplete);
    }

    [Fact]
    public void TryApply_TextEdit_LeavesOtherBytesExact()
    {
        const string Text = "<root version=\"1\">\n  <gain>0.5</gain>\n  <info id=\"x\">hello</info>\n</root>";
        var payload = PluginStateFixtureBuilder.Utf8(Text);
        Assert.True(Codec.TryDecode(payload, out var original, out _));

        Assert.True(Codec.TryApply(payload, [new ParameterEdit("0#text", 0.75, "0.75")], out var result, out var reason));

        Assert.Null(reason);
        Assert.NotNull(result);
        var expectedText = Text.Replace("<gain>0.5</gain>", "<gain>0.75</gain>", StringComparison.Ordinal);
        Assert.Equal(expectedText, Encoding.UTF8.GetString(result!));

        Assert.True(Codec.TryDecode(result!, out var updated, out _));
        Assert.Equal("0.75", Find(updated!, "0#text").Display);
        Assert.Equal(Find(original!, "@version"), Find(updated!, "@version"));
        Assert.Equal(Find(original!, "1#text"), Find(updated!, "1#text"));
    }

    [Fact]
    public void TryApply_AttributeEdit_EscapesAndTouchesOnlyTheSpan()
    {
        const string Text = "<root><gain>0.5</gain><info id=\"x\">hello</info></root>";
        var payload = PluginStateFixtureBuilder.Utf8(Text);

        Assert.True(Codec.TryApply(payload, [new ParameterEdit("1@id", null, "a&b")], out var result, out var reason));

        Assert.Null(reason);
        Assert.NotNull(result);
        Assert.Equal(
            "<root><gain>0.5</gain><info id=\"a&amp;b\">hello</info></root>",
            Encoding.UTF8.GetString(result!));

        Assert.True(Codec.TryDecode(result!, out var updated, out _));
        Assert.Equal("a&b", Find(updated!, "1@id").Display);
    }

    [Fact]
    public void TryApply_MissingLeaf_Fails()
    {
        var payload = PluginStateFixtureBuilder.Utf8("<root><gain>0.5</gain></root>");

        Assert.False(Codec.TryApply(payload, [new ParameterEdit("9@nope", null, "x")], out var result, out var reason));

        Assert.Null(result);
        Assert.NotNull(reason);
        Assert.Contains("xml.leaf-missing", reason, StringComparison.Ordinal);
    }

    [Fact]
    public void TryApply_EmptyEdits_ReturnsPayloadUnchanged()
    {
        var payload = PluginStateFixtureBuilder.Utf8("<root><gain>0.5</gain></root>");

        Assert.True(Codec.TryApply(payload, [], out var result, out var reason));

        Assert.Null(reason);
        Assert.Equal(payload, result);
    }

    [Fact]
    public void TryDecode_InvalidXml_Fails()
    {
        Assert.False(Codec.TryDecode(PluginStateFixtureBuilder.Utf8("<root><unclosed></root>"), out _, out var reason));
        Assert.NotNull(reason);
        Assert.StartsWith("xml.invalid", reason, StringComparison.Ordinal);
        Assert.False(Codec.TryDecode([0xFF, 0xFE], out _, out var utf8Reason));
        Assert.Equal("xml.invalid-utf8", utf8Reason);
    }

    private static PluginParameterValue Find(ParameterSnapshot snapshot, string id)
    {
        return Assert.Single(snapshot.Parameters, parameter => string.Equals(parameter.Id, id, StringComparison.Ordinal));
    }
}
