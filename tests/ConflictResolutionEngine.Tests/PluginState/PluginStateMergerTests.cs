using System.Text;
using ConflictResolutionEngine.Core.Abstractions;
using ConflictResolutionEngine.Core.Conflicts;
using ConflictResolutionEngine.Core.Merge;
using ConflictResolutionEngine.Core.Model;
using ConflictResolutionEngine.Engine;
using ConflictResolutionEngine.Native.Codecs;
using ConflictResolutionEngine.PluginState;
using ConflictResolutionEngine.PluginState.Clap;
using ConflictResolutionEngine.PluginState.Merge;
using ConflictResolutionEngine.PluginState.Text;
using ConflictResolutionEngine.Tests.Fixtures;

namespace ConflictResolutionEngine.Tests.PluginState;

public sealed class PluginStateMergerTests
{
    private static readonly EntityId Device = new(EntityKind.Device, "device:1");
    private static readonly JsonStateCodec JsonCodec = new();
    private static readonly XmlStateCodec XmlCodec = new();

    [Fact]
    public void ByteEquality_ShortCircuitsToAutoOutcomes()
    {
        byte[] baseBytes = [1, 2, 3];
        byte[] oursBytes = [1, 2, 4];
        byte[] theirsBytes = [1, 2, 5];

        var identical = Merge(Request(baseBytes, oursBytes, oursBytes));
        Assert.Equal(PluginStateMergeOutcome.IdenticalChange, identical.Outcome);
        Assert.Equal(oursBytes, identical.MergedBlob);
        Assert.Equal(ContentHash.Of(oursBytes), identical.Evidence!.MergedHash);

        var unchangedOurs = Merge(Request(baseBytes, oursBytes, baseBytes));
        Assert.Equal(PluginStateMergeOutcome.UnchangedOurs, unchangedOurs.Outcome);
        Assert.Equal(oursBytes, unchangedOurs.MergedBlob);

        var unchangedTheirs = Merge(Request(baseBytes, baseBytes, theirsBytes));
        Assert.Equal(PluginStateMergeOutcome.UnchangedTheirs, unchangedTheirs.Outcome);
        Assert.Equal(theirsBytes, unchangedTheirs.MergedBlob);
    }

    [Fact]
    public void Vst3ChunkUnion_MergesDisjointChunksAndFillsEvidence()
    {
        var baseBlob = PluginStateFixtureBuilder.Vst3Preset(("Comp", [1]), ("Info", [2]));
        var oursBlob = PluginStateFixtureBuilder.Vst3Preset(("Comp", [9]), ("Info", [2]));
        var theirsBlob = PluginStateFixtureBuilder.Vst3Preset(("Comp", [1]), ("Info", [8]));

        var result = Merge(Request(baseBlob, oursBlob, theirsBlob));

        Assert.Equal(PluginStateMergeOutcome.MergedByChunks, result.Outcome);
        Assert.Equal("vst3.chunks", result.Method);
        Assert.Empty(result.Issues);
        var expected = PluginStateFixtureBuilder.Vst3Preset(("Comp", [9]), ("Info", [8]));
        Assert.Equal(expected, result.MergedBlob);
        var evidence = result.Evidence!;
        Assert.Equal("vst3.chunks", evidence.Method);
        Assert.True(evidence.ReloadVerified);
        Assert.Equal(ContentHash.Of(expected), evidence.MergedHash);
        Assert.Equal(["Comp"], evidence.ChunksBaseToOurs!.ChangedChunkIds);
        Assert.Equal(["Info"], evidence.ChunksBaseToTheirs!.ChangedChunkIds);
    }

    [Fact]
    public void Vst3SameChunkConflict_FallsThroughToOpaqueConflict()
    {
        var baseBlob = PluginStateFixtureBuilder.Vst3Preset(("Comp", [1]));
        var oursBlob = PluginStateFixtureBuilder.Vst3Preset(("Comp", [2]));
        var theirsBlob = PluginStateFixtureBuilder.Vst3Preset(("Comp", [3]));

        var result = Merge(Request(baseBlob, oursBlob, theirsBlob));

        Assert.Equal(PluginStateMergeOutcome.Conflict, result.Outcome);
        Assert.Null(result.MergedBlob);
        Assert.Contains(result.Issues, issue => issue.Code == "opaque.both-changed-same-chunk");
        Assert.Contains(result.Issues, issue => issue.Code == "opaque.uninspectable");
        Assert.NotNull(result.Evidence?.ChunksBaseToOurs);
        Assert.Equal(["Comp"], result.Evidence!.ChunksBaseToOurs!.ChangedChunkIds);
    }

    [Fact]
    public void JsonCodec_ThreeWayMerge_MergesLeavesAndFillsEvidence()
    {
        var baseBlob = PluginStateFixtureBuilder.Json("{\"gain\":0.5,\"tone\":1}");
        var oursBlob = PluginStateFixtureBuilder.Json("{\"gain\":0.75,\"tone\":1}");
        var theirsBlob = PluginStateFixtureBuilder.Json("{\"gain\":0.5,\"tone\":2}");

        var result = Merge(Request(baseBlob, oursBlob, theirsBlob));

        Assert.Equal(PluginStateMergeOutcome.MergedByCodec, result.Outcome);
        Assert.Equal("json.leaves", result.Method);
        Assert.Empty(result.Issues);
        var merged = DecodeJson(result.MergedBlob);
        Assert.Equal(0.75, Param(merged, "gain").Normalized);
        Assert.Equal(2.0, Param(merged, "tone").Normalized);
        var evidence = result.Evidence!;
        Assert.Equal("json.leaves", evidence.Method);
        Assert.Equal(["gain"], evidence.BaseToOurs!.ChangedParameterIds);
        Assert.Equal(["tone"], evidence.BaseToTheirs!.ChangedParameterIds);
        Assert.True(evidence.ReloadVerified);
        Assert.False(evidence.ResidualChanged);
        Assert.Null(evidence.NonParameterDonor);
        Assert.Equal(ContentHash.Of(result.MergedBlob!), evidence.MergedHash);
        Assert.Equal(2, result.Decisions.Count);
        Assert.Equal(("gain", "ours"), (result.Decisions[0].ParameterId, result.Decisions[0].Source));
        Assert.Equal(("tone", "theirs"), (result.Decisions[1].ParameterId, result.Decisions[1].Source));
    }

    [Fact]
    public void JsonCodec_IdenticalParameterChange_RecordsMergedSource()
    {
        var baseBlob = PluginStateFixtureBuilder.Json("{\"gain\":0.5,\"tone\":1}");
        var oursBlob = PluginStateFixtureBuilder.Json("{\"gain\":0.75,\"tone\":1}");
        var theirsBlob = PluginStateFixtureBuilder.Json("{\"gain\": 0.75, \"tone\": 1}");

        var result = Merge(Request(baseBlob, oursBlob, theirsBlob));

        Assert.Equal(PluginStateMergeOutcome.MergedByCodec, result.Outcome);
        var decision = Assert.Single(result.Decisions);
        Assert.Equal("gain", decision.ParameterId);
        Assert.Equal("merged", decision.Source);
        Assert.Equal(0.75, Param(DecodeJson(result.MergedBlob), "gain").Normalized);
        Assert.False(result.Evidence!.ResidualChanged);
    }

    [Fact]
    public void JsonCodec_LeafConflict_ReportsParameterIds()
    {
        var baseBlob = PluginStateFixtureBuilder.Json("{\"gain\":0.5,\"tone\":1}");
        var oursBlob = PluginStateFixtureBuilder.Json("{\"gain\":0.75,\"tone\":1}");
        var theirsBlob = PluginStateFixtureBuilder.Json("{\"gain\":0.6,\"tone\":1}");

        var result = Merge(Request(baseBlob, oursBlob, theirsBlob));

        Assert.Equal(PluginStateMergeOutcome.Conflict, result.Outcome);
        Assert.Null(result.MergedBlob);
        Assert.Equal("json.leaves", result.Method);
        var issue = Assert.Single(result.Issues);
        Assert.Equal("parameter.conflict", issue.Code);
        Assert.Equal(["gain"], issue.ParameterIds);
        Assert.NotNull(result.Evidence?.BaseToOurs);
        Assert.NotNull(result.Evidence?.BaseToTheirs);
    }

    [Fact]
    public void JsonCodec_ResidualOnBothSides_ConflictsWithResidualWouldBeLost()
    {
        var baseBlob = PluginStateFixtureBuilder.Json("{\"gain\":0.5}");
        var oursBlob = PluginStateFixtureBuilder.Json("{\"gain\":0.5 }");
        var theirsBlob = PluginStateFixtureBuilder.Json("{\"gain\":0.5  }");

        var result = Merge(Request(baseBlob, oursBlob, theirsBlob));

        Assert.Equal(PluginStateMergeOutcome.Conflict, result.Outcome);
        Assert.Null(result.MergedBlob);
        var issue = Assert.Single(result.Issues);
        Assert.Equal("residual.would-be-lost", issue.Code);
        Assert.Equal("json.leaves", result.Evidence!.Method);
        Assert.True(result.Evidence.ResidualChanged);
    }

    [Fact]
    public void JsonCodec_ResidualSide_BecomesNonParameterDonor()
    {
        var baseBlob = PluginStateFixtureBuilder.Json("{\"gain\":0.5,\"tone\":1}");
        var oursBlob = PluginStateFixtureBuilder.Json("{\"gain\":0.5,\"tone\":1 }");
        var theirsBlob = PluginStateFixtureBuilder.Json("{\"gain\":0.5,\"tone\":2}");

        var result = Merge(Request(baseBlob, oursBlob, theirsBlob));

        Assert.Equal(PluginStateMergeOutcome.MergedByCodec, result.Outcome);
        var merged = DecodeJson(result.MergedBlob);
        Assert.Equal(0.5, Param(merged, "gain").Normalized);
        Assert.Equal(2.0, Param(merged, "tone").Normalized);
        Assert.True(result.Evidence!.ResidualChanged);
        Assert.Equal(DonorSide.Ours, result.Evidence.NonParameterDonor);
        Assert.True(result.Evidence.ReloadVerified);
    }

    [Fact]
    public void JsonCodec_NonRoundTrippableMerge_FallsThroughWithRoundtripIssue()
    {
        var baseBlob = PluginStateFixtureBuilder.Json("{\"gain\":0.5,\"spare\":1}");
        var oursBlob = PluginStateFixtureBuilder.Json("{\"gain\":1e400,\"spare\":1}");
        var theirsBlob = PluginStateFixtureBuilder.Json("{\"gain\":0.5,\"spare\":2}");

        var result = Merge(Request(baseBlob, oursBlob, theirsBlob));

        Assert.Equal(PluginStateMergeOutcome.Conflict, result.Outcome);
        Assert.Null(result.MergedBlob);
        Assert.Contains(result.Issues, issue => issue.Code == "codec.roundtrip-unsafe");
        Assert.Contains(result.Issues, issue => issue.Code == "opaque.uninspectable");
    }

    [Fact]
    public void NonParametric_WhenParametersEqualButBytesDiffer()
    {
        byte[] baseBlob = [0x01, 0x02, 0x03];
        var oursBlob = PluginStateFixtureBuilder.Json("{\"gain\":0.5}");
        var theirsBlob = PluginStateFixtureBuilder.Json("{\n  \"gain\": 0.50\n}");

        var result = Merge(Request(baseBlob, oursBlob, theirsBlob));

        Assert.Equal(PluginStateMergeOutcome.Conflict, result.Outcome);
        Assert.Null(result.MergedBlob);
        Assert.Equal("json.leaves", result.Method);
        var issue = Assert.Single(result.Issues);
        Assert.Equal("nonparametric.change", issue.Code);
        Assert.True(result.Evidence!.ResidualChanged);
    }

    [Fact]
    public void UnknownPayloads_ConflictWithOpaqueUninspectable()
    {
        byte[] baseBlob = [0x10, 0x20];
        byte[] oursBlob = [0x30, 0x40];
        byte[] theirsBlob = [0x50, 0x60];

        var result = Merge(Request(baseBlob, oursBlob, theirsBlob));

        Assert.Equal(PluginStateMergeOutcome.Conflict, result.Outcome);
        Assert.Null(result.MergedBlob);
        Assert.Null(result.Method);
        var issue = Assert.Single(result.Issues);
        Assert.Equal("opaque.uninspectable", issue.Code);
        Assert.Contains("unknown", issue.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ProbeAllowedWithoutProbe_DoesNotClaimProbeSuccess()
    {
        byte[] baseBlob = [0x10, 0x20];
        byte[] oursBlob = [0x30, 0x40];
        byte[] theirsBlob = [0x50, 0x60];

        var result = Merge(Request(baseBlob, oursBlob, theirsBlob, probeAllowed: true, allowResynthesis: true));

        Assert.Equal(PluginStateMergeOutcome.Conflict, result.Outcome);
        Assert.NotEqual(PluginStateMergeOutcome.MergedByProbe, result.Outcome);
        Assert.Contains(result.Issues, issue => issue.Code == "opaque.uninspectable");
        Assert.NotNull(result.Evidence?.Notes);
        Assert.Contains(result.Evidence!.Notes!, note => note.Contains("probe", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void WrappedJsonPayload_MergesAndRewrapsZlib()
    {
        var baseBlob = PluginStateFixtureBuilder.Zlib(PluginStateFixtureBuilder.Json("{\"gain\":0.5,\"tone\":1}"));
        var oursBlob = PluginStateFixtureBuilder.Zlib(PluginStateFixtureBuilder.Json("{\"gain\":0.75,\"tone\":1}"));
        var theirsBlob = PluginStateFixtureBuilder.Zlib(PluginStateFixtureBuilder.Json("{\"gain\":0.5,\"tone\":2}"));

        var result = Merge(Request(baseBlob, oursBlob, theirsBlob));

        Assert.Equal(PluginStateMergeOutcome.MergedByCodec, result.Outcome);
        Assert.True(ZlibCodec.TryDecompress(result.MergedBlob!, out var payload));
        var merged = DecodeJson(payload);
        Assert.Equal(0.75, Param(merged, "gain").Normalized);
        Assert.Equal(2.0, Param(merged, "tone").Normalized);
    }

    [Fact]
    public void HexZlibJsonPayload_MergesAndRewrapsAllLayers()
    {
        var baseBlob = PluginStateFixtureBuilder.Hex(PluginStateFixtureBuilder.Zlib(PluginStateFixtureBuilder.Json("{\"gain\":0.5,\"tone\":1}")));
        var oursBlob = PluginStateFixtureBuilder.Hex(PluginStateFixtureBuilder.Zlib(PluginStateFixtureBuilder.Json("{\"gain\":0.75,\"tone\":1}")));
        var theirsBlob = PluginStateFixtureBuilder.Hex(PluginStateFixtureBuilder.Zlib(PluginStateFixtureBuilder.Json("{\"gain\":0.5,\"tone\":2}")));

        var result = Merge(Request(baseBlob, oursBlob, theirsBlob, encoding: "hex"));

        Assert.Equal(PluginStateMergeOutcome.MergedByCodec, result.Outcome);
        var zlibBytes = Convert.FromHexString(Encoding.ASCII.GetString(result.MergedBlob!));
        Assert.True(ZlibCodec.TryDecompress(zlibBytes, out var payload));
        var merged = DecodeJson(payload);
        Assert.Equal(0.75, Param(merged, "gain").Normalized);
        Assert.Equal(2.0, Param(merged, "tone").Normalized);
        Assert.Equal("json.leaves", result.Evidence!.Method);
        Assert.True(result.Evidence.ReloadVerified);
    }

    [Fact]
    public void XmlCodec_ThreeWayMerge_MergesTextLeaves()
    {
        var baseBlob = PluginStateFixtureBuilder.Xml("<root><gain>0.5</gain><tone>1</tone></root>");
        var oursBlob = PluginStateFixtureBuilder.Xml("<root><gain>0.75</gain><tone>1</tone></root>");
        var theirsBlob = PluginStateFixtureBuilder.Xml("<root><gain>0.5</gain><tone>2</tone></root>");

        var result = Merge(Request(baseBlob, oursBlob, theirsBlob));

        Assert.Equal(PluginStateMergeOutcome.MergedByCodec, result.Outcome);
        Assert.Equal("xml.elements", result.Method);
        Assert.True(XmlCodec.TryDecode(result.MergedBlob!, out var merged, out _));
        Assert.Equal("0.75", Param(merged!, "0#text").Display);
        Assert.Equal("2", Param(merged!, "1#text").Display);
        Assert.Equal(2, result.Decisions.Count);
        Assert.True(result.Evidence!.ReloadVerified);
    }

    [Fact]
    public void XmlWithComment_DoesNotAutoMergeThroughCodec()
    {
        var baseBlob = PluginStateFixtureBuilder.Xml("<root><!-- base --><gain>0.5</gain><tone>1</tone></root>");
        var oursBlob = PluginStateFixtureBuilder.Xml("<root><!-- base --><gain>0.75</gain><tone>1</tone></root>");
        var theirsBlob = PluginStateFixtureBuilder.Xml("<root><!-- base --><gain>0.5</gain><tone>2</tone></root>");

        var result = Merge(Request(baseBlob, oursBlob, theirsBlob));

        Assert.Equal(PluginStateMergeOutcome.Conflict, result.Outcome);
        Assert.Null(result.MergedBlob);
        Assert.Contains(result.Issues, issue => issue.Code == "opaque.uninspectable");
    }

    [Fact]
    public void AlsProcessorStateFixture_OpaquePayloadConflicts()
    {
        var baseCarrier = PluginStateFixtureBuilder.AlsProcessorState([0x01, 0x02, 0x03]);
        var oursCarrier = PluginStateFixtureBuilder.AlsProcessorState([0x04, 0x05, 0x06]);
        var theirsCarrier = PluginStateFixtureBuilder.AlsProcessorState([0x07, 0x08, 0x09]);

        var decoded = Merge(Request(
            baseCarrier.DecodedBytes,
            oursCarrier.DecodedBytes,
            theirsCarrier.DecodedBytes,
            encoding: "hex"));
        Assert.Equal(PluginStateMergeOutcome.Conflict, decoded.Outcome);
        Assert.Null(decoded.MergedBlob);
        var decodedIssue = Assert.Single(decoded.Issues);
        Assert.Equal("opaque.uninspectable", decodedIssue.Code);
        Assert.Contains("zlib>unknown", decodedIssue.Message, StringComparison.Ordinal);

        var carrier = Merge(Request(
            PluginStateFixtureBuilder.Hex(baseCarrier.DecodedBytes),
            PluginStateFixtureBuilder.Hex(oursCarrier.DecodedBytes),
            PluginStateFixtureBuilder.Hex(theirsCarrier.DecodedBytes),
            encoding: "hex"));
        Assert.Equal(PluginStateMergeOutcome.Conflict, carrier.Outcome);
        Assert.Contains("hex>zlib>unknown", carrier.Issues[0].Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Probe_AllowedClapState_MergesByProbeWithReloadVerified()
    {
        using var environment = new ClapProbeTestEnvironment();
        var baseBlob = ClapTestPluginState.Create(gain: 0.5, tone: 0, residue: 7);
        var oursBlob = ClapTestPluginState.Create(gain: 0.75, tone: 0, residue: 7);
        var theirsBlob = ClapTestPluginState.Create(gain: 0.5, tone: 2, residue: 7);
        var pipeline = new PluginStatePipeline(environment.Resynthesizer);

        var result = PluginStateMerger.Merge(
            ProbeRequest(environment.Identity, baseBlob, oursBlob, theirsBlob),
            pipeline,
            TestContext.Current.CancellationToken);

        Assert.Equal(PluginStateMergeOutcome.MergedByProbe, result.Outcome);
        Assert.Equal("clap.probe", result.Method);
        Assert.True(result.Evidence!.ReloadVerified);
        Assert.Empty(result.Issues);
        var merged = ClapTestPluginState.Parse(result.MergedBlob!);
        Assert.Equal(0.75, merged.Gain, 9);
        Assert.Equal(2.0, merged.Tone, 9);
        Assert.Equal(7u, merged.Residue);

        var decision = FieldMerger.Merge(ProbeFieldRequest(
            environment.Identity,
            baseBlob,
            oursBlob,
            theirsBlob,
            new PluginStateMergeService(environment.Resynthesizer)));
        Assert.Null(decision.Conflict);
        Assert.Equal("plugin.clap.probe", decision.RuleId);
        Assert.Equal(MergeSources.Merged, decision.Source);
        var mergedBlob = Assert.IsType<BlobFieldValue>(decision.Value);
        Assert.Equal(ContentHash.Of(result.MergedBlob!), mergedBlob.Hash);
    }

    [Fact]
    public void Probe_NotAllowed_ConflictsAsPluginOpaqueState()
    {
        using var environment = new ClapProbeTestEnvironment();
        var baseBlob = ClapTestPluginState.Create(gain: 0.5);
        var oursBlob = ClapTestPluginState.Create(gain: 0.75);
        var theirsBlob = ClapTestPluginState.Create(gain: 0.9);
        var pipeline = new PluginStatePipeline(environment.Resynthesizer);

        var result = PluginStateMerger.Merge(
            ProbeRequest(environment.Identity, baseBlob, oursBlob, theirsBlob, probeAllowed: false),
            pipeline,
            TestContext.Current.CancellationToken);
        Assert.Equal(PluginStateMergeOutcome.Conflict, result.Outcome);
        Assert.Contains(result.Issues, issue => issue.Code == "opaque.uninspectable");

        var service = new PluginStateMergeService(environment.Resynthesizer);
        var decision = FieldMerger.Merge(ProbeFieldRequest(
            environment.Identity,
            baseBlob,
            oursBlob,
            theirsBlob,
            service,
            probeAllowed: false));
        Assert.NotNull(decision.Conflict);
        Assert.Equal(ConflictKind.PluginOpaqueState, decision.Conflict!.Kind);
        Assert.Equal(["ours", "theirs"], decision.Conflict.Options.Select(option => option.Id).ToArray());
    }

    [Fact]
    public void Probe_ResidualOnBothSides_ConflictsAsPluginResidualState()
    {
        using var environment = new ClapProbeTestEnvironment();
        var baseBlob = ClapTestPluginState.Create(gain: 0.5, residue: 7);
        var oursBlob = ClapTestPluginState.Create(gain: 0.5, residue: 11);
        var theirsBlob = ClapTestPluginState.Create(gain: 0.5, residue: 12);
        var service = new PluginStateMergeService(environment.Resynthesizer);

        var decision = FieldMerger.Merge(ProbeFieldRequest(
            environment.Identity,
            baseBlob,
            oursBlob,
            theirsBlob,
            service));

        Assert.NotNull(decision.Conflict);
        Assert.Equal(ConflictKind.PluginResidualState, decision.Conflict!.Kind);
        Assert.Equal(["ours", "theirs"], decision.Conflict.Options.Select(option => option.Id).ToArray());
        Assert.Contains(decision.Conflict.PluginState!.Issues!, issue => issue.Code == "residual.would-be-lost");
        Assert.True(decision.Conflict.PluginState.Evidence!.ResidualChanged);
        Assert.Equal("clap.probe", decision.Conflict.PluginState.Evidence!.Method);
    }

    private static PluginStateMergeRequest ProbeRequest(
        PluginIdentity identity,
        byte[] baseBlob,
        byte[] oursBlob,
        byte[] theirsBlob,
        bool probeAllowed = true,
        bool allowResynthesis = true)
    {
        return new PluginStateMergeRequest(
            Device,
            "Session:1/Track:1/Device:1",
            identity,
            baseBlob,
            oursBlob,
            theirsBlob,
            "binary",
            probeAllowed,
            allowResynthesis);
    }

    private static FieldMergeRequest ProbeFieldRequest(
        PluginIdentity identity,
        byte[] baseBlob,
        byte[] oursBlob,
        byte[] theirsBlob,
        IPluginStateMergeHook hook,
        bool probeAllowed = true,
        bool allowResynthesis = true)
    {
        return new FieldMergeRequest(
            Device,
            "Session:1/Track:1/Device:1",
            new FieldDescriptor("plugin.state", MediaType: "plugin-state"),
            BinaryBlob(baseBlob),
            BinaryBlob(oursBlob),
            BinaryBlob(theirsBlob),
            MergeStrategy.ThreeWay,
            PluginStateHook: hook,
            PluginIdentity: identity,
            DisplayPath: "Session:1/Track:1/Device:1",
            ProbeAllowed: probeAllowed,
            AllowResynthesis: allowResynthesis);
    }

    private static BlobFieldValue BinaryBlob(byte[] bytes)
    {
        return new BlobFieldValue(ContentHash.Of(bytes), bytes.LongLength, "binary", "plugin-state", null, bytes);
    }

    private static PluginStateMergeResult Merge(PluginStateMergeRequest request)
    {
        return PluginStateMerger.Merge(request, pipeline: null, TestContext.Current.CancellationToken);
    }

    private static PluginStateMergeRequest Request(
        byte[]? baseBlob,
        byte[]? oursBlob,
        byte[]? theirsBlob,
        string encoding = "binary",
        bool probeAllowed = false,
        bool allowResynthesis = false)
    {
        return new PluginStateMergeRequest(
            Device,
            "Session:1/Track:1/Device:1",
            new PluginIdentity(PluginFormat.Vst3, "device:vst3:test"),
            baseBlob,
            oursBlob,
            theirsBlob,
            encoding,
            probeAllowed,
            allowResynthesis);
    }

    private static ParameterSnapshot DecodeJson(byte[]? blob)
    {
        Assert.NotNull(blob);
        Assert.True(JsonCodec.TryDecode(blob!, out var snapshot, out var reason), reason);
        return snapshot!;
    }

    private static PluginParameterValue Param(ParameterSnapshot snapshot, string id)
    {
        return Assert.Single(snapshot.Parameters, parameter => string.Equals(parameter.Id, id, StringComparison.Ordinal));
    }
}
