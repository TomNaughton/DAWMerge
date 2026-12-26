using ConflictResolutionEngine.Core.Diff;
using ConflictResolutionEngine.Core.Model;
using ConflictResolutionEngine.Engine;
using ConflictResolutionEngine.PluginState.Diff;
using ConflictResolutionEngine.PluginState.Text;
using ConflictResolutionEngine.Tests.Fixtures;

namespace ConflictResolutionEngine.Tests.PluginState;

public sealed class PluginStateDifferTests
{
    [Fact]
    public void DiffSnapshots_AppliesNumericToleranceAndDisplayRules()
    {
        var baseSnapshot = Snapshot(
            Value("tol", 0.5, "0.5"),
            Value("beyond", 0.5, "0.5"),
            Value("display", 0.5, "0.5"),
            Value("text", null, "a"),
            Value("removed", 1, "1"));
        var otherSnapshot = Snapshot(
            Value("tol", 0.5 + 1e-9, "0.5"),
            Value("beyond", 0.5001, "0.5"),
            Value("display", 0.5, "0.50"),
            Value("text", null, "a"),
            Value("added", 2, "2"));

        var deltas = PluginStateDiffer.DiffSnapshots(baseSnapshot, otherSnapshot);

        Assert.Equal(["beyond", "display", "removed", "added"], deltas.Select(delta => delta.Id).ToArray());
        var beyond = deltas[0];
        Assert.Equal(ParameterDeltaKind.Changed, beyond.Kind);
        Assert.Equal(0.5, beyond.Base);
        Assert.Equal(0.5001, beyond.Other);
        Assert.Equal("0.5", beyond.BaseDisplay);
        Assert.Equal("0.5", beyond.OtherDisplay);

        var display = deltas[1];
        Assert.Equal(ParameterDeltaKind.Changed, display.Kind);
        Assert.Equal(display.Base, display.Other);
        Assert.Equal("0.5", display.BaseDisplay);
        Assert.Equal("0.50", display.OtherDisplay);

        Assert.Equal(ParameterDeltaKind.Removed, deltas[2].Kind);
        Assert.Null(deltas[2].Other);
        Assert.Equal(ParameterDeltaKind.Added, deltas[3].Kind);
        Assert.Null(deltas[3].Base);
    }

    [Fact]
    public void Diff_JsonPayloads_ReportsParameterDeltas()
    {
        var baseBlob = PluginStateFixtureBuilder.Json("{\"gain\":0.5,\"tone\":1}");
        var otherBlob = PluginStateFixtureBuilder.Json("{\"gain\":0.75,\"tone\":1}");

        var diff = PluginStateDiffer.Diff(baseBlob, otherBlob);

        Assert.True(diff.BlobChanged);
        Assert.Equal("json.leaves", diff.Method);
        Assert.True(diff.IsFullyExplained);
        Assert.False(diff.NonParameterChanged);
        Assert.Empty(diff.Chunks);
        var delta = Assert.Single(diff.Parameters);
        Assert.Equal("gain", delta.Id);
        Assert.Equal(ParameterDeltaKind.Changed, delta.Kind);
        Assert.Equal(0.5, delta.Base);
        Assert.Equal(0.75, delta.Other);
        Assert.Equal("0.5", delta.BaseDisplay);
        Assert.Equal("0.75", delta.OtherDisplay);
    }

    [Fact]
    public void Diff_JsonResidualOnly_IsNonParameterChangedAndNotExplained()
    {
        var baseBlob = PluginStateFixtureBuilder.Utf8("{\"gain\":0.5}");
        var otherBlob = PluginStateFixtureBuilder.Utf8("{\n  \"gain\": 0.5\n}");

        var diff = PluginStateDiffer.Diff(baseBlob, otherBlob);

        Assert.True(diff.BlobChanged);
        Assert.Empty(diff.Parameters);
        Assert.True(diff.NonParameterChanged);
        Assert.Equal("json.leaves", diff.Method);
        Assert.False(diff.IsFullyExplained);
    }

    [Fact]
    public void Diff_Vst3Presets_ReportsChunkDeltasAndIsNotFullyExplained()
    {
        var baseBlob = PluginStateFixtureBuilder.Vst3Preset(("Comp", [1]), ("Info", [2]));
        var otherBlob = PluginStateFixtureBuilder.Vst3Preset(("Comp", [9]), ("Cont", [3]));

        var diff = PluginStateDiffer.Diff(baseBlob, otherBlob);

        Assert.True(diff.BlobChanged);
        Assert.Equal("vst3.chunks", diff.Method);
        Assert.False(diff.IsFullyExplained);
        Assert.False(diff.NonParameterChanged);
        Assert.Empty(diff.Parameters);
        Assert.Equal(3, diff.Chunks.Count);

        var comp = diff.Chunks[0];
        Assert.Equal("Comp", comp.Id);
        Assert.Equal(ChunkDeltaKind.Changed, comp.Kind);
        Assert.Equal(1, comp.BaseSize);
        Assert.Equal(1, comp.OtherSize);
        Assert.Equal(ContentHash.Of(new byte[] { 1 }), comp.BaseHash);
        Assert.Equal(ContentHash.Of(new byte[] { 9 }), comp.OtherHash);
        Assert.Equal(("Info", ChunkDeltaKind.Removed), (diff.Chunks[1].Id, diff.Chunks[1].Kind));
        Assert.Equal(("Cont", ChunkDeltaKind.Added), (diff.Chunks[2].Id, diff.Chunks[2].Kind));
    }

    [Fact]
    public void Diff_XmlPayloads_UseTheXmlCodec()
    {
        var baseBlob = PluginStateFixtureBuilder.Xml("<root><gain>0.5</gain></root>");
        var otherBlob = PluginStateFixtureBuilder.Xml("<root><gain>0.75</gain></root>");

        var diff = PluginStateDiffer.Diff(baseBlob, otherBlob);

        Assert.Equal("xml.elements", diff.Method);
        Assert.True(diff.IsFullyExplained);
        var delta = Assert.Single(diff.Parameters);
        Assert.Equal("0#text", delta.Id);
        Assert.Equal(0.5, delta.Base);
        Assert.Equal(0.75, delta.Other);
    }

    [Fact]
    public void Diff_XmlWithComment_IsNotFullyExplained()
    {
        var baseBlob = PluginStateFixtureBuilder.Xml("<root><!-- a --><gain>0.5</gain></root>");
        var otherBlob = PluginStateFixtureBuilder.Xml("<root><!-- a --><gain>0.75</gain></root>");

        var diff = PluginStateDiffer.Diff(baseBlob, otherBlob);

        Assert.Equal("xml.elements", diff.Method);
        Assert.Single(diff.Parameters);
        Assert.False(diff.IsFullyExplained);
    }

    [Fact]
    public void Diff_UnknownAndEqualBlobs_AreNotExplained()
    {
        var unknown = PluginStateDiffer.Diff([0xDE, 0xAD], [0xBE, 0xEF]);
        Assert.True(unknown.BlobChanged);
        Assert.Null(unknown.Method);
        Assert.False(unknown.IsFullyExplained);
        Assert.Empty(unknown.Parameters);
        Assert.Empty(unknown.Chunks);
        Assert.False(unknown.NonParameterChanged);

        byte[] same = [1, 2, 3];
        var equal = PluginStateDiffer.Diff(same, [.. same]);
        Assert.False(equal.BlobChanged);
        Assert.Null(equal.Method);
        Assert.True(equal.IsFullyExplained);
    }

    [Fact]
    public void MergeServiceDescribe_FillsPluginStateChangeForSemanticDiffer()
    {
        var before = PluginStateFixtureBuilder.TextBlob("{\"gain\":0.5,\"tone\":1}");
        var after = PluginStateFixtureBuilder.TextBlob("{\"gain\":0.75,\"tone\":1}");
        var left = BuildPluginGraph(before);
        var right = BuildPluginGraph(after);

        var plain = SemanticDiffer.Diff(left, right);
        var plainChange = Assert.Single(Assert.Single(plain.Changes).Fields).PluginState!;
        Assert.Null(plainChange.Method);
        Assert.Null(plainChange.Parameters);

        var diff = SemanticDiffer.Diff(
            left,
            right,
            new DiffOptions { PluginStateDiffHook = new PluginStateMergeService() });
        var field = Assert.Single(Assert.Single(diff.Changes).Fields);
        var state = field.PluginState!;
        Assert.Equal("json.leaves", state.Method);
        Assert.NotNull(state.Parameters);
        Assert.Equal("json.leaves", state.Parameters!.Method);
        Assert.Equal(1, state.Parameters.ChangedCount);
        Assert.Equal(["gain"], state.Parameters.ChangedParameterIds);
        Assert.Null(state.Chunks);
        Assert.True(state.IsFullyExplained);
        Assert.Equal(before.Hash, state.BeforeHash);
        Assert.Equal(after.Hash, state.AfterHash);
    }

    [Fact]
    public void MergeServiceDescribe_ReportsVst3ChunkEvidence()
    {
        var before = PluginStateFixtureBuilder.BinaryBlob(PluginStateFixtureBuilder.Vst3Preset(("Comp", [1]), ("Info", [2])));
        var after = PluginStateFixtureBuilder.BinaryBlob(PluginStateFixtureBuilder.Vst3Preset(("Comp", [9]), ("Info", [2])));

        var diff = SemanticDiffer.Diff(
            BuildPluginGraph(before),
            BuildPluginGraph(after),
            new DiffOptions { PluginStateDiffHook = new PluginStateMergeService() });

        var state = Assert.Single(Assert.Single(diff.Changes).Fields).PluginState!;
        Assert.Equal("vst3.chunks", state.Method);
        Assert.Null(state.Parameters);
        Assert.NotNull(state.Chunks);
        Assert.Equal(["Comp"], state.Chunks!.ChangedChunkIds);
        Assert.False(state.IsFullyExplained);
    }

    private static ProjectGraph BuildPluginGraph(BlobFieldValue blob)
    {
        var session = new EntityId(EntityKind.Session, "session:1");
        var device = new EntityId(EntityKind.Device, "device:1");
        var builder = new ProjectGraphBuilder("test.format", "1", 1)
            .AddEntity(session, EntityKind.Session)
            .AddEntity(device, EntityKind.Device, session, "Serum")
            .AddChild(session, device);
        builder.SetField(device, "plugin.state", blob);
        return builder.Build();
    }

    private static PluginParameterValue Value(string id, double? normalized, string display)
    {
        return new PluginParameterValue(id, null, id, normalized, normalized, display);
    }

    private static ParameterSnapshot Snapshot(params PluginParameterValue[] values)
    {
        return new ParameterSnapshot("json.leaves", values, IsComplete: true, ContentHash.OfString("snapshot"));
    }
}
