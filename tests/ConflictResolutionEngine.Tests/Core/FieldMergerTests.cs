using ConflictResolutionEngine.Core.Abstractions;
using ConflictResolutionEngine.Core.Conflicts;
using ConflictResolutionEngine.Core.Merge;
using ConflictResolutionEngine.Core.Model;
using ConflictResolutionEngine.Engine;
using ConflictResolutionEngine.Tests.Fixtures;

namespace ConflictResolutionEngine.Tests.Core;

public sealed class FieldMergerTests
{
    private static readonly EntityId DeviceId = new(EntityKind.Device, "device:1");

    [Fact]
    public void Shortcuts_CoverOneSidedIdenticalAndTolerantCases()
    {
        var descriptor = new FieldDescriptor("volume", ValueUnit.LinearGain);
        var baseValue = Number(0.5);
        var oursValue = Number(0.75);
        var theirsValue = Number(0.25);

        var takeOurs = FieldMerger.Merge(descriptor, baseValue, oursValue, baseValue, MergeStrategy.ThreeWay);
        Assert.Same(oursValue, takeOurs.Value);
        Assert.Equal(MergeSources.Ours, takeOurs.Source);
        Assert.Null(takeOurs.Conflict);

        var takeTheirs = FieldMerger.Merge(descriptor, baseValue, baseValue, theirsValue, MergeStrategy.ThreeWay);
        Assert.Same(theirsValue, takeTheirs.Value);
        Assert.Equal(MergeSources.Theirs, takeTheirs.Source);

        var identical = FieldMerger.Merge(descriptor, baseValue, oursValue, Number(0.75), MergeStrategy.ThreeWay);
        Assert.Equal(MergeSources.Ours, identical.Source);
        Assert.Null(identical.Conflict);

        var tolerant = FieldMerger.Merge(descriptor, baseValue, Number(0.5 + 1e-9), theirsValue, MergeStrategy.ThreeWay);
        Assert.Same(theirsValue, tolerant.Value);
        Assert.Equal(MergeSources.Theirs, tolerant.Source);
    }

    [Fact]
    public void Strategies_ResolveOrConflictAsDocumented()
    {
        var descriptor = new FieldDescriptor("volume", ValueUnit.LinearGain);
        var baseValue = Number(0.5);
        var oursValue = Number(0.75);
        var theirsValue = Number(0.25);

        var preferOurs = FieldMerger.Merge(descriptor, baseValue, oursValue, theirsValue, MergeStrategy.PreferOurs);
        Assert.Equal(MergeSources.Ours, preferOurs.Source);
        Assert.Equal("policy.prefer-ours", preferOurs.RuleId);

        var preferTheirs = FieldMerger.Merge(descriptor, baseValue, oursValue, theirsValue, MergeStrategy.PreferTheirs);
        Assert.Equal(MergeSources.Theirs, preferTheirs.Source);
        Assert.Equal("policy.prefer-theirs", preferTheirs.RuleId);

        var larger = FieldMerger.Merge(descriptor, baseValue, oursValue, theirsValue, MergeStrategy.PreferLarger);
        Assert.Same(oursValue, larger.Value);
        Assert.Equal("policy.prefer-larger", larger.RuleId);

        var smaller = FieldMerger.Merge(descriptor, baseValue, oursValue, theirsValue, MergeStrategy.PreferSmaller);
        Assert.Same(theirsValue, smaller.Value);
        Assert.Equal("policy.prefer-smaller", smaller.RuleId);

        var ignore = FieldMerger.Merge(descriptor, baseValue, oursValue, theirsValue, MergeStrategy.Ignore);
        Assert.Same(baseValue, ignore.Value);
        Assert.Equal(MergeSources.Base, ignore.Source);
        Assert.Equal("policy.ignore", ignore.RuleId);

        var rejected = FieldMerger.Merge(descriptor, baseValue, oursValue, theirsValue, MergeStrategy.Reject);
        Assert.NotNull(rejected.Conflict);
        Assert.Equal(ConflictKind.FieldValue, rejected.Conflict!.Kind);

        var threeWay = FieldMerger.Merge(descriptor, baseValue, oursValue, theirsValue, MergeStrategy.ThreeWay);
        Assert.NotNull(threeWay.Conflict);
        Assert.Equal(ConflictKind.FieldValue, threeWay.Conflict!.Kind);
        Assert.Same(oursValue, threeWay.Value);

        var textDescriptor = new FieldDescriptor("name");
        var nonNumeric = FieldMerger.Merge(textDescriptor, new TextFieldValue("b"), new TextFieldValue("o"), new TextFieldValue("t"), MergeStrategy.PreferLarger);
        Assert.NotNull(nonNumeric.Conflict);
    }

    [Fact]
    public void PluginHook_MapsMergedOutcomesToMergedBlobAndRule()
    {
        var baseBlob = Blob(PluginStateFixtureBuilder.Vst3Preset(("Comp", [1]), ("Info", [2])));
        var oursBlob = Blob(PluginStateFixtureBuilder.Vst3Preset(("Comp", [9]), ("Info", [2])));
        var theirsBlob = Blob(PluginStateFixtureBuilder.Vst3Preset(("Comp", [1]), ("Info", [8])));
        var hook = new PluginStateMergeService();

        var decision = FieldMerger.Merge(Request(baseBlob, oursBlob, theirsBlob, hook));

        Assert.Null(decision.Conflict);
        Assert.Equal(MergeSources.Merged, decision.Source);
        Assert.Equal("plugin.vst3.chunks", decision.RuleId);
        var mergedBlob = Assert.IsType<BlobFieldValue>(decision.Value);
        var expected = PluginStateFixtureBuilder.Vst3Preset(("Comp", [9]), ("Info", [8]));
        Assert.Equal(ContentHash.Of(expected), mergedBlob.Hash);
        Assert.Equal(expected.LongLength, mergedBlob.Length);
        Assert.Equal("hex", mergedBlob.NativeEncoding);
        Assert.Equal(expected, mergedBlob.Bytes);
        Assert.NotNull(decision.PluginResult);
        Assert.Equal(PluginStateMergeOutcome.MergedByChunks, decision.PluginResult!.Outcome);
        Assert.NotNull(decision.PluginResult.Evidence);
        Assert.True(decision.PluginResult.Evidence!.ReloadVerified);
        Assert.Equal(["Comp"], decision.PluginResult.Evidence.ChunksBaseToOurs!.ChangedChunkIds);
    }

    [Fact]
    public void PluginHook_MapsUnchangedAndIdenticalOutcomesToAuto()
    {
        // Same decoded bytes with different raw text bypass the FieldValueComparer shortcuts so the
        // real hook decides; the outcome names the side whose blob becomes the merge result.
        var baseBlob = BlobForRawText([10, 11], "0a0b");
        var oursChanged = BlobForRawText([10, 12], "0a0c");
        var theirsCaseOnly = BlobForRawText([10, 11], "0A0B");

        var ours = FieldMerger.Merge(Request(baseBlob, oursChanged, theirsCaseOnly, new PluginStateMergeService()));
        Assert.Equal("plugin.unchanged-ours", ours.RuleId);
        Assert.Same(oursChanged, ours.Value);

        var theirs = FieldMerger.Merge(Request(baseBlob, theirsCaseOnly, oursChanged, new PluginStateMergeService()));
        Assert.Equal("plugin.unchanged-theirs", theirs.RuleId);
        Assert.Same(oursChanged, theirs.Value);

        var theirsUpperCase = BlobForRawText([10, 12], "0A0C");
        var identical = FieldMerger.Merge(Request(baseBlob, oursChanged, theirsUpperCase, new PluginStateMergeService()));
        Assert.Equal("plugin.identical", identical.RuleId);
        Assert.Same(oursChanged, identical.Value);
    }

    [Fact]
    public void PluginHook_MapsRealServiceIssuesToConflictKinds()
    {
        var service = new PluginStateMergeService();

        var sameChunk = FieldMerger.Merge(Request(
            Blob(PluginStateFixtureBuilder.Vst3Preset(("Comp", [1]))),
            Blob(PluginStateFixtureBuilder.Vst3Preset(("Comp", [2]))),
            Blob(PluginStateFixtureBuilder.Vst3Preset(("Comp", [3]))),
            service));
        Assert.Equal(ConflictKind.PluginOpaqueState, sameChunk.Conflict!.Kind);
        Assert.Equal(["ours", "theirs"], sameChunk.Conflict.Options.Select(option => option.Id).ToArray());
        Assert.Contains(sameChunk.Conflict.PluginState!.Issues!, issue => issue.Code == "opaque.both-changed-same-chunk");

        var residual = FieldMerger.Merge(Request(
            Blob(PluginStateFixtureBuilder.Json("{\"gain\":0.5}")),
            Blob(PluginStateFixtureBuilder.Json("{\"gain\":0.5 }")),
            Blob(PluginStateFixtureBuilder.Json("{\"gain\":0.5  }")),
            service));
        Assert.Equal(ConflictKind.PluginResidualState, residual.Conflict!.Kind);
        Assert.Equal(["ours", "theirs"], residual.Conflict.Options.Select(option => option.Id).ToArray());
        Assert.Contains(residual.Conflict.PluginState!.Issues!, issue => issue.Code == "residual.would-be-lost");
        Assert.True(residual.Conflict.PluginState.Evidence!.ResidualChanged);

        var residualWithBlob = MergeConflictFactory.CreateFieldConflict(
            DeviceId,
            "Session:s/Track:1/Device:1",
            "plugin.state",
            null,
            null,
            null,
            ConflictKind.PluginResidualState,
            pluginEvidence: new PluginStateEvidence("probe", [7, 7]));
        Assert.Equal(
            ["ours", "theirs", "merged-blob"],
            residualWithBlob.Options.Select(option => option.Id).ToArray());

        var nonParametric = FieldMerger.Merge(Request(
            new BlobFieldValue(ContentHash.Of([0x01, 0x02]), 2, "binary", "plugin-state", null, [0x01, 0x02]),
            Blob(PluginStateFixtureBuilder.Json("{\"gain\":0.5}")),
            Blob(PluginStateFixtureBuilder.Json("{\n  \"gain\": 0.50\n}")),
            service));
        Assert.Equal(ConflictKind.PluginNonParametric, nonParametric.Conflict!.Kind);
        Assert.Equal(["ours", "theirs"], nonParametric.Conflict.Options.Select(option => option.Id).ToArray());
        Assert.Contains(nonParametric.Conflict.PluginState!.Issues!, issue => issue.Code == "nonparametric.change");
        Assert.Equal("json.leaves", nonParametric.Conflict.PluginState.Evidence!.Method);
    }

    [Fact]
    public void PluginHookAbsent_ProducesOpaqueConflict()
    {
        var decision = FieldMerger.Merge(Request(Blob([1]), Blob([2]), Blob([3]), null));

        Assert.NotNull(decision.Conflict);
        Assert.Equal(ConflictKind.PluginOpaqueState, decision.Conflict!.Kind);
        Assert.Equal(DeviceId, decision.Conflict.Entity);
        Assert.Equal("plugin.state", decision.Conflict.Field);
    }

    [Fact]
    public void ConflictOptionResolver_AppliesChosenSide()
    {
        var baseValue = Number(0.5);
        var oursValue = Number(0.75);
        var theirsValue = Number(0.25);
        var request = new FieldMergeRequest(
            DeviceId,
            "Session:s/Track:1/Device:1",
            new FieldDescriptor("volume", ValueUnit.LinearGain),
            baseValue,
            oursValue,
            theirsValue,
            MergeStrategy.ThreeWay,
            OptionResolver: _ => "theirs");

        var decision = FieldMerger.Merge(request);

        Assert.NotNull(decision.Conflict);
        Assert.Same(theirsValue, decision.Value);
        Assert.Equal(MergeSources.Theirs, decision.Source);
    }

    private static FieldMergeRequest Request(FieldValue? baseValue, FieldValue? oursValue, FieldValue? theirsValue, IPluginStateMergeHook? hook)
    {
        return new FieldMergeRequest(
            DeviceId,
            "Session:s/Track:1/Device:1",
            new FieldDescriptor("plugin.state", MediaType: "plugin-state"),
            baseValue,
            oursValue,
            theirsValue,
            MergeStrategy.ThreeWay,
            PluginStateHook: hook);
    }

    private static NumberFieldValue Number(double value)
    {
        return new NumberFieldValue(value, ValueUnit.LinearGain, value.ToString(System.Globalization.CultureInfo.InvariantCulture));
    }

    private static BlobFieldValue Blob(byte[] bytes)
    {
        return new BlobFieldValue(ContentHash.Of(bytes), bytes.LongLength, "hex", "plugin-state", Convert.ToHexStringLower(bytes));
    }

    private static BlobFieldValue BlobForRawText(byte[] decodedBytes, string rawText)
    {
        return new BlobFieldValue(ContentHash.Of(decodedBytes), decodedBytes.LongLength, "hex", "plugin-state", rawText);
    }
}
