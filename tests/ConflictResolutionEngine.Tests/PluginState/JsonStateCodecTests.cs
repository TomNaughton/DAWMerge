using ConflictResolutionEngine.Core.Model;
using ConflictResolutionEngine.PluginState.Text;
using ConflictResolutionEngine.Tests.Fixtures;

namespace ConflictResolutionEngine.Tests.PluginState;

public sealed class JsonStateCodecTests
{
    private static readonly JsonStateCodec Codec = new();

    [Fact]
    public void TryDecode_FlattensObjectPathsArrayIndexesAndKeys()
    {
        const string Text =
            "{\"a\":{\"b\":1,\"c\":\"x\"},\"list\":[{\"id\":\"one\",\"gain\":0.5},{\"id\":\"two\",\"gain\":0.25}],"
            + "\"arr\":[10,20],\"flag\":true,\"none\":null}";
        var payload = PluginStateFixtureBuilder.Utf8(Text);

        Assert.True(Codec.TryDecode(payload, out var snapshot, out var reason));
        Assert.Null(reason);
        Assert.NotNull(snapshot);
        Assert.Equal("json.leaves", snapshot!.Method);
        Assert.True(snapshot.IsComplete);
        Assert.Equal(ContentHash.Of(payload), snapshot.BlobHash);
        Assert.Equal(
            [
                "a.b",
                "a.c",
                "list[id=one].id",
                "list[id=one].gain",
                "list[id=two].id",
                "list[id=two].gain",
                "arr[0]",
                "arr[1]",
                "flag",
                "none",
            ],
            snapshot.Parameters.Select(parameter => parameter.Id).ToArray());

        var ab = Find(snapshot, "a.b");
        Assert.Equal("a", ab.Module);
        Assert.Equal("b", ab.Name);
        Assert.Equal(1.0, ab.Normalized);
        Assert.Equal(1.0, ab.Plain);
        Assert.Equal("1", ab.Display);

        var ac = Find(snapshot, "a.c");
        Assert.Null(ac.Normalized);
        Assert.Equal("x", ac.Display);

        var gain = Find(snapshot, "list[id=two].gain");
        Assert.Equal("list[id=two]", gain.Module);
        Assert.Equal("gain", gain.Name);
        Assert.Equal(0.25, gain.Normalized);
        Assert.Equal("0.25", gain.Display);

        var arr = Find(snapshot, "arr[1]");
        Assert.Equal("arr", arr.Module);
        Assert.Equal("[1]", arr.Name);
        Assert.Equal(20.0, arr.Normalized);

        var flag = Find(snapshot, "flag");
        Assert.Equal(1.0, flag.Normalized);
        Assert.Equal("true", flag.Display);

        var none = Find(snapshot, "none");
        Assert.Null(none.Normalized);
        Assert.Equal("null", none.Display);
    }

    [Fact]
    public void TryDecode_UsesNameKeysAndFallsBackToIndexes()
    {
        var named = PluginStateFixtureBuilder.Utf8("{\"devs\":[{\"name\":\"x\",\"v\":1},{\"name\":\"y\",\"v\":2}]}");
        Assert.True(Codec.TryDecode(named, out var namedSnapshot, out _));
        Assert.Equal(
            ["devs[name=x].name", "devs[name=x].v", "devs[name=y].name", "devs[name=y].v"],
            namedSnapshot!.Parameters.Select(parameter => parameter.Id).ToArray());

        var duplicatedKeys = PluginStateFixtureBuilder.Utf8("{\"d\":[{\"id\":\"a\",\"v\":1},{\"id\":\"a\",\"v\":2}]}");
        Assert.True(Codec.TryDecode(duplicatedKeys, out var duplicateSnapshot, out _));
        Assert.Equal(
            ["d[0].id", "d[0].v", "d[1].id", "d[1].v"],
            duplicateSnapshot!.Parameters.Select(parameter => parameter.Id).ToArray());
    }

    [Fact]
    public void TryDecode_RejectsInvalidAndDuplicateIdDocuments()
    {
        Assert.False(Codec.TryDecode(PluginStateFixtureBuilder.Utf8("{not json"), out var invalidSnapshot, out var invalidReason));
        Assert.Null(invalidSnapshot);
        Assert.NotNull(invalidReason);
        Assert.StartsWith("json.invalid", invalidReason, StringComparison.Ordinal);

        Assert.False(Codec.TryDecode(PluginStateFixtureBuilder.Utf8("{\"a.b\":1,\"a\":{\"b\":2}}"), out _, out var duplicateReason));
        Assert.NotNull(duplicateReason);
        Assert.Contains("json.duplicate-id", duplicateReason, StringComparison.Ordinal);
    }

    [Fact]
    public void TryApply_EditsOnlyTheTargetLeaves()
    {
        const string Text = "{\"gain\":0.5,\"tone\":1,\"nested\":{\"mix\":0.25},\"label\":\"old\",\"on\":true}";
        var payload = PluginStateFixtureBuilder.Utf8(Text);
        Assert.True(Codec.TryDecode(payload, out var original, out _));

        ParameterEdit[] edits =
        [
            new("gain", 0.75, "0.75"),
            new("label", null, "new"),
            new("on", 0, "false"),
        ];

        Assert.True(Codec.TryApply(payload, edits, out var result, out var reason));
        Assert.Null(reason);
        Assert.NotNull(result);
        Assert.NotEqual(payload, result);
        Assert.NotEqual(0xEF, result![0]);

        Assert.True(Codec.TryDecode(result, out var updated, out _));
        Assert.Equal(0.75, Find(updated!, "gain").Normalized);
        Assert.Equal("0.75", Find(updated!, "gain").Display);
        Assert.Equal("new", Find(updated!, "label").Display);
        Assert.Equal("false", Find(updated!, "on").Display);
        Assert.Equal(Find(original!, "tone"), Find(updated!, "tone"));
        Assert.Equal(Find(original!, "nested.mix"), Find(updated!, "nested.mix"));
        Assert.Contains(
            "\"gain\": 0.75",
            System.Text.Encoding.UTF8.GetString(result),
            StringComparison.Ordinal);
    }

    [Fact]
    public void TryApply_EditsLeavesInsideKeyedAndIndexedArrays()
    {
        var payload = PluginStateFixtureBuilder.Utf8(
            "{\"list\":[{\"id\":\"one\",\"gain\":0.5},{\"id\":\"two\",\"gain\":0.25}],\"arr\":[10,20]}");
        Assert.True(Codec.TryDecode(payload, out var original, out _));

        ParameterEdit[] edits =
        [
            new("list[id=two].gain", 0.75, "0.75"),
            new("arr[1]", 25, "25"),
        ];

        Assert.True(Codec.TryApply(payload, edits, out var result, out var reason), reason);
        Assert.NotNull(result);
        Assert.True(Codec.TryDecode(result!, out var updated, out _));
        Assert.Equal(0.75, Find(updated!, "list[id=two].gain").Normalized);
        Assert.Equal(Find(original!, "list[id=one].gain"), Find(updated!, "list[id=one].gain"));
        Assert.Equal(25.0, Find(updated!, "arr[1]").Normalized);
        Assert.Equal(Find(original!, "arr[0]"), Find(updated!, "arr[0]"));
    }

    [Fact]
    public void TryApply_EmptyEdits_ReturnsPayloadUnchanged()
    {
        var payload = PluginStateFixtureBuilder.Utf8("{\"gain\":0.5}");

        Assert.True(Codec.TryApply(payload, [], out var result, out var reason));

        Assert.Null(reason);
        Assert.Equal(payload, result);
    }

    [Fact]
    public void TryApply_UnknownLeaf_Fails()
    {
        var payload = PluginStateFixtureBuilder.Utf8("{\"gain\":0.5}");

        Assert.False(Codec.TryApply(payload, [new ParameterEdit("missing", 1, "1")], out var result, out var reason));

        Assert.Null(result);
        Assert.NotNull(reason);
        Assert.Contains("json.leaf-missing", reason, StringComparison.Ordinal);
    }

    [Fact]
    public void TryApply_NonRoundTrippableEdit_FailsRoundtripUnsafe()
    {
        var payload = PluginStateFixtureBuilder.Utf8("{\"gain\":0.5}");

        Assert.False(Codec.TryApply(
            payload,
            [new ParameterEdit("gain", double.PositiveInfinity, "Infinity")],
            out var result,
            out var reason));

        Assert.Null(result);
        Assert.NotNull(reason);
        Assert.StartsWith(JsonStateCodec.RoundtripUnsafe, reason, StringComparison.Ordinal);
    }

    [Fact]
    public void TryApply_InvalidPayload_Fails()
    {
        Assert.False(Codec.TryApply(PluginStateFixtureBuilder.Utf8("not json"), [], out _, out var reason));
        Assert.NotNull(reason);
        Assert.StartsWith("json.invalid", reason, StringComparison.Ordinal);
    }

    private static PluginParameterValue Find(ParameterSnapshot snapshot, string id)
    {
        return Assert.Single(snapshot.Parameters, parameter => string.Equals(parameter.Id, id, StringComparison.Ordinal));
    }
}
