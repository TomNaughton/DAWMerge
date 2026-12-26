using ConflictResolutionEngine.Core.Abstractions;
using ConflictResolutionEngine.Core.Model;
using ConflictResolutionEngine.Engine;
using ConflictResolutionEngine.PluginState.Clap;
using ConflictResolutionEngine.Tests.Core;
using ConflictResolutionEngine.Tests.Fixtures;
using ConflictResolutionEngine.Tests.PluginState;

namespace ConflictResolutionEngine.Tests.Verify;

public sealed class PluginRenderProbeTests
{
    [Fact]
    public void FakeClient_RendersDeterministicMonoAudio_WhoseLevelFollowsTheStateGain()
    {
        using var environment = new ClapProbeTestEnvironment();
        var target = TargetFor(environment);
        var probe = new PluginRenderProbe(environment.Client);
        var loud = ClapTestPluginState.Create(gain: 0.75);
        var quiet = ClapTestPluginState.Create(gain: 0.25);

        var first = probe.TryRenderBuffer(target, loud, TestStimulus.Effect, 0.5, 48000, CancellationToken.None);
        var second = probe.TryRenderBuffer(target, loud, TestStimulus.Effect, 0.5, 48000, CancellationToken.None);
        var quieter = probe.TryRenderBuffer(target, quiet, TestStimulus.Effect, 0.5, 48000, CancellationToken.None);

        Assert.True(first.Rendered, first.Message);
        Assert.Equal(48000, first.Buffer!.SampleRate);
        Assert.Equal(1, first.Buffer.Channels);
        Assert.Equal(24000, first.Buffer.FrameCount);
        Assert.Equal(first.Buffer.Interleaved, second.Buffer!.Interleaved);
        Assert.True(first.Buffer.RmsDbfs > -60.0, $"rendered audio should not be silent ({first.Buffer.RmsDbfs} dBFS)");
        Assert.True(quieter.Rendered);
        Assert.True(first.Buffer.RmsDbfs > quieter.Buffer!.RmsDbfs + 3.0);
        Assert.Equal(3, environment.Client.Invocations);
        Assert.All(
            environment.Client.Requests,
            request => Assert.Equal(ClapProbeProtocol.OpRender, Assert.Single(request.Operations).Op));
    }

    [Fact]
    public void UnsupportedLayout_YieldsRenderUnsupported()
    {
        using var environment = new ClapProbeTestEnvironment(new FakeClapPluginOptions { RenderUnsupported = true });
        var probe = new PluginRenderProbe(environment.Client);

        var result = probe.TryRenderBuffer(
            TargetFor(environment),
            ClapTestPluginState.Create(),
            TestStimulus.Effect,
            0.5,
            48000,
            CancellationToken.None);

        Assert.False(result.Rendered);
        Assert.Null(result.Buffer);
        Assert.Equal(PluginRenderProbe.UnsupportedReason, result.Reason);
    }

    [Theory]
    [InlineData(0.0)]
    [InlineData(-1.0)]
    public void NonPositiveDuration_IsRejectedWithoutCallingTheWorker(double seconds)
    {
        using var environment = new ClapProbeTestEnvironment();
        var probe = new PluginRenderProbe(environment.Client);

        var result = probe.TryRenderBuffer(
            TargetFor(environment),
            ClapTestPluginState.Create(),
            TestStimulus.Effect,
            seconds,
            48000,
            CancellationToken.None);

        Assert.False(result.Rendered);
        Assert.Equal(PluginRenderProbe.UnsupportedReason, result.Reason);
        Assert.Empty(environment.Client.Requests);
    }

    [Fact]
    public void TestStimulus_EffectIsSilenceThenSinePlusNoise_AndIsDeterministic()
    {
        var first = TestStimulus.BuildInput(TestStimulus.Effect, 48000, 2.0);
        var second = TestStimulus.BuildInput(TestStimulus.Effect, 48000, 2.0);

        Assert.Equal(96000, first.Length);
        Assert.Equal(first, second);
        var silenceFrames = (int)(TestStimulus.EffectSilenceSeconds * 48000);
        for (var frame = 0; frame < silenceFrames; frame++)
        {
            Assert.Equal(0.0f, first[frame]);
        }

        var peak = 0.0;
        for (var frame = silenceFrames; frame < first.Length; frame++)
        {
            peak = Math.Max(peak, Math.Abs(first[frame]));
        }

        Assert.True(peak > 0.15, $"the effect stimulus should carry the −18 dBFS sine (peak {peak}).");
        Assert.True(peak < 0.25, $"the effect stimulus must stay well inside full scale (peak {peak}).");
    }

    [Fact]
    public void TestStimulus_InstrumentIsSilenceDrivenByThreeNoteEvents()
    {
        var input = TestStimulus.BuildInput(TestStimulus.Instrument, 48000, 2.0);
        var events = TestStimulus.NoteEvents(48000, 2.0);

        Assert.Equal(96000, input.Length);
        Assert.All(input, sample => Assert.Equal(0.0f, sample));
        Assert.Equal(3, TestStimulus.InstrumentNotes.Count);
        Assert.Equal([0.1, 0.6, 1.1], TestStimulus.InstrumentNotes.Select(note => note.StartSeconds));
        Assert.Equal([0.4, 0.4, 0.4], TestStimulus.InstrumentNotes.Select(note => note.DurationSeconds));
        Assert.Equal([48, 55, 60], TestStimulus.InstrumentNotes.Select(note => note.Pitch));
        Assert.Equal(6, events.Count);
        Assert.Equal(4800, events[0].Frame);
        Assert.True(events[0].IsNoteOn);
        Assert.Equal(48, events[0].Pitch);
        Assert.Equal(24000, events[1].Frame);
        Assert.False(events[1].IsNoteOn);
        Assert.Equal(100.0 / 127.0, events[0].Velocity, 9);
        Assert.True(TestStimulus.IsKnown(TestStimulus.Effect));
        Assert.True(TestStimulus.IsKnown(TestStimulus.Instrument));
        Assert.False(TestStimulus.IsKnown("noise"));
    }

    [Fact]
    public void RealPlugin_RendersThroughTheWorker_AndRejectsTheInstrumentStimulus()
    {
        using var directory = new TestDirectory();
        var installed = SyntheticClapPluginLocator.TryInstall(directory);
        if (installed is null)
        {
            Assert.Skip(SyntheticClapPluginLocator.SkipReason);
            return;
        }

        var (allowedRoot, pluginPath) = installed.Value;
        var target = new ClapProbeTarget(pluginPath, allowedRoot, SyntheticClapPluginLocator.PluginId, 20_000);
        var probe = new PluginRenderProbe(new ProcessClapProbeClient());
        var cancellationToken = TestContext.Current.CancellationToken;

        var loud = probe.TryRenderBuffer(
            target,
            ClapTestPluginState.Create(gain: 0.5),
            TestStimulus.Effect,
            0.5,
            48000,
            cancellationToken);
        var quiet = probe.TryRenderBuffer(
            target,
            ClapTestPluginState.Create(gain: 0.25),
            TestStimulus.Effect,
            0.5,
            48000,
            cancellationToken);
        var instrument = probe.TryRenderBuffer(
            target,
            ClapTestPluginState.Create(gain: 0.5),
            TestStimulus.Instrument,
            0.5,
            48000,
            cancellationToken);

        Assert.True(loud.Rendered, loud.Message);
        Assert.Equal(24000, loud.Buffer!.FrameCount);
        Assert.Equal(1, loud.Buffer.Channels);
        Assert.True(loud.Buffer.RmsDbfs > -60.0, $"the rendered effect should not be silent ({loud.Buffer.RmsDbfs} dBFS)");
        Assert.True(quiet.Rendered, quiet.Message);
        Assert.True(loud.Buffer.RmsDbfs > quiet.Buffer!.RmsDbfs + 3.0);
        Assert.False(instrument.Rendered);
        Assert.Equal(PluginRenderProbe.UnsupportedReason, instrument.Reason);
    }

    private static ClapProbeTarget TargetFor(ClapProbeTestEnvironment environment)
    {
        var identity = environment.Identity;
        var request = new PluginStateMergeRequest(
            new EntityId(EntityKind.Device, "device:1"),
            "Drums/Test",
            identity,
            BaseBlob: null,
            OursBlob: null,
            TheirsBlob: null,
            NativeEncoding: "binary",
            ProbeAllowed: true,
            AllowResynthesis: false);
        return ClapProbePolicy.ResolveTarget(request, environment.Config, environment.Catalog)
            ?? throw new InvalidOperationException("The test environment should resolve a CLAP probe target.");
    }
}