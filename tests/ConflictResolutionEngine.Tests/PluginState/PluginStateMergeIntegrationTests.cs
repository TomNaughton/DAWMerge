using ConflictResolutionEngine.Core.Model;
using ConflictResolutionEngine.Engine;
using ConflictResolutionEngine.Tests.Fixtures;
using ConflictResolutionEngine.Tests.Merge;

namespace ConflictResolutionEngine.Tests.PluginState;

/// <summary>
/// End-to-end proof that the orchestrator's default hook (<see cref="PluginStateMergeService"/>)
/// auto-merges documented VST3 preset containers inside real adapter fixtures.
/// </summary>
public sealed class PluginStateMergeIntegrationTests
{
    [Fact]
    public void AlsFixture_Vst3PresetChunks_AutoMergeThroughOrchestrator()
    {
        var fixture = new AlsMergeFixture();
        var basePreset = PluginStateFixtureBuilder.Vst3Preset(("Comp", [1]), ("Info", [2]));
        var oursPreset = PluginStateFixtureBuilder.Vst3Preset(("Comp", [9]), ("Info", [2]));
        var theirsPreset = PluginStateFixtureBuilder.Vst3Preset(("Comp", [1]), ("Info", [8]));
        var baseBytes = fixture.ChangePluginState(fixture.Base, fixture.PluginDevice, basePreset);
        var ours = fixture.ChangePluginState(baseBytes, fixture.PluginDevice, oursPreset);
        var theirs = fixture.ChangePluginState(baseBytes, fixture.PluginDevice, theirsPreset);

        var result = MergeHarness.Run(fixture, baseBytes, ours, theirs);

        Assert.True(result.SelfCheckPassed, result.ErrorMessage ?? "self-check failed");
        Assert.Equal(MergeExitKind.Clean, result.ExitKind);
        var expected = PluginStateFixtureBuilder.Vst3Preset(("Comp", [9]), ("Info", [8]));
        var merged = fixture.Lift(result.MergedBytes);
        Assert.Equal(
            ContentHash.Of(expected),
            MergeHarness.BlobField(merged, fixture.PluginDevice, "plugin.state").Hash);
        Assert.Contains(result.Result!.AutoResolutions, auto => auto.RuleId == "plugin.vst3.chunks");
    }

    [Fact]
    public void DawProjectFixture_Vst3PresetChunks_AutoMergeThroughOrchestrator()
    {
        var fixture = new DawProjectMergeFixture();
        const string ClassId = "FixtureComponentClassIdPadded32\0";
        var baseComponentState = DawProjectFixtureBuilder.CreateStateBytes("p1");
        var oursPreset = PluginStateFixtureBuilder.Vst3Preset(
            ClassId,
            ("Comp", baseComponentState),
            ("Cont", [1]),
            ("Prog", [2]),
            ("Info", [0x66]));
        var theirsPreset = PluginStateFixtureBuilder.Vst3Preset(
            ClassId,
            ("Comp", [9, 9]),
            ("Cont", [1]),
            ("Prog", [2]),
            ("Info", [0x66]));
        var ours = fixture.ChangePluginState(fixture.Base, fixture.PluginDevice, oursPreset);
        var theirs = fixture.ChangePluginState(fixture.Base, fixture.PluginDevice, theirsPreset);

        var result = MergeHarness.Run(fixture, fixture.Base, ours, theirs);

        Assert.True(result.SelfCheckPassed, result.ErrorMessage ?? "self-check failed");
        Assert.Equal(MergeExitKind.Clean, result.ExitKind);
        var expected = PluginStateFixtureBuilder.Vst3Preset(
            ClassId,
            ("Comp", [9, 9]),
            ("Cont", [1]),
            ("Prog", [2]),
            ("Info", [0x66]));
        var merged = fixture.Lift(result.MergedBytes);
        Assert.Equal(
            ContentHash.Of(expected),
            MergeHarness.BlobField(merged, fixture.PluginDevice, "plugin.state").Hash);
        Assert.Contains(result.Result!.AutoResolutions, auto => auto.RuleId == "plugin.vst3.chunks");
    }
}
