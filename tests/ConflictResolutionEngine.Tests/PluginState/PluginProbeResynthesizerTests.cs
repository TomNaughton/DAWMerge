using ConflictResolutionEngine.Core.Abstractions;
using ConflictResolutionEngine.Core.Config;
using ConflictResolutionEngine.Core.Model;
using ConflictResolutionEngine.PluginState.Clap;
using ConflictResolutionEngine.PluginState.Merge;

namespace ConflictResolutionEngine.Tests.PluginState;

public sealed class PluginProbeResynthesizerTests
{
    private static readonly CancellationToken Ct = TestContext.Current.CancellationToken;

    [Fact]
    public void ParamMerge_AutoMergesDisjointEditsAndVerifiesReload()
    {
        using var environment = new ClapProbeTestEnvironment();
        var baseBlob = ClapTestPluginState.Create(gain: 0.5, tone: 0, residue: 7);
        var oursBlob = ClapTestPluginState.Create(gain: 0.75, tone: 0, residue: 7);
        var theirsBlob = ClapTestPluginState.Create(gain: 0.5, tone: 2, residue: 7);

        var result = Merge(environment, baseBlob, oursBlob, theirsBlob);

        Assert.Equal(PluginStateMergeOutcome.MergedByProbe, result.Outcome);
        Assert.Equal("clap.probe", result.Method);
        Assert.Empty(result.Issues);
        Assert.NotNull(result.MergedBlob);
        var merged = ClapTestPluginState.Parse(result.MergedBlob!);
        Assert.Equal(0.75, merged.Gain, 9);
        Assert.Equal(2.0, merged.Tone, 9);
        Assert.Equal(0.0, merged.Hidden, 9);
        Assert.Equal(7u, merged.Residue);
        Assert.NotNull(result.Evidence);
        Assert.Equal("clap.probe", result.Evidence!.Method);
        Assert.True(result.Evidence.ReloadVerified);
        Assert.False(result.Evidence.ResidualChanged);
        Assert.Null(result.Evidence.NonParameterDonor);
        Assert.Equal(ContentHash.Of(result.MergedBlob!), result.Evidence.MergedHash);
        Assert.Contains(result.Decisions, decision => decision.ParameterId == "0" && decision.Source == "ours");
        Assert.Contains(result.Decisions, decision => decision.ParameterId == "1" && decision.Source == "theirs");
        Assert.Contains(environment.Client.Requests, request => request.Operations[0].Op == ClapProbeProtocol.OpResynthesize);
    }

    [Fact]
    public void ParamMerge_ConflictReportsParameterIds()
    {
        using var environment = new ClapProbeTestEnvironment();
        var baseBlob = ClapTestPluginState.Create(gain: 0.5);
        var oursBlob = ClapTestPluginState.Create(gain: 0.75);
        var theirsBlob = ClapTestPluginState.Create(gain: 0.9);

        var result = Merge(environment, baseBlob, oursBlob, theirsBlob);

        Assert.Equal(PluginStateMergeOutcome.Conflict, result.Outcome);
        Assert.Null(result.MergedBlob);
        Assert.Equal("clap.probe", result.Method);
        var issue = Assert.Single(result.Issues);
        Assert.Equal("parameter.conflict", issue.Code);
        Assert.Equal(["0"], issue.ParameterIds);
        Assert.NotNull(result.Evidence?.BaseToOurs);
        Assert.Equal(["0"], result.Evidence!.BaseToOurs!.ChangedParameterIds);
        Assert.DoesNotContain(environment.Client.Requests, request => request.Operations[0].Op == ClapProbeProtocol.OpResynthesize);
    }

    [Fact]
    public void Residual_OneSideChangedResidualOnly_KeepsThatSideAsDonor()
    {
        using var environment = new ClapProbeTestEnvironment();
        var baseBlob = ClapTestPluginState.Create(gain: 0.5, tone: 0, residue: 7);
        var oursBlob = ClapTestPluginState.Create(gain: 0.5, tone: 0, residue: 11);
        var theirsBlob = ClapTestPluginState.Create(gain: 0.9, tone: 0, residue: 7);

        var result = Merge(environment, baseBlob, oursBlob, theirsBlob);

        Assert.Equal(PluginStateMergeOutcome.MergedByProbe, result.Outcome);
        Assert.Empty(result.Issues);
        Assert.NotNull(result.MergedBlob);
        var merged = ClapTestPluginState.Parse(result.MergedBlob!);
        Assert.Equal(0.9, merged.Gain, 9);
        Assert.Equal(11u, merged.Residue);
        Assert.True(result.Evidence!.ReloadVerified);
        Assert.True(result.Evidence.ResidualChanged);
        Assert.Equal(DonorSide.Ours, result.Evidence.NonParameterDonor);
        var resynthesize = Assert.Single(environment.Client.Requests, request => request.Operations[0].Op == ClapProbeProtocol.OpResynthesize);
        Assert.Equal(oursBlob, resynthesize.Operations[0].BaseState);
    }

    [Fact]
    public void Residual_OnBothSides_ConflictsWithResidualWouldBeLost()
    {
        using var environment = new ClapProbeTestEnvironment();
        var baseBlob = ClapTestPluginState.Create(gain: 0.5, residue: 7);
        var oursBlob = ClapTestPluginState.Create(gain: 0.5, residue: 11);
        var theirsBlob = ClapTestPluginState.Create(gain: 0.5, residue: 12);

        var result = Merge(environment, baseBlob, oursBlob, theirsBlob);

        Assert.Equal(PluginStateMergeOutcome.Conflict, result.Outcome);
        Assert.Null(result.MergedBlob);
        Assert.Equal("clap.probe", result.Method);
        var issue = Assert.Single(result.Issues);
        Assert.Equal("residual.would-be-lost", issue.Code);
        Assert.True(result.Evidence!.ResidualChanged);
        Assert.DoesNotContain(environment.Client.Requests, request => request.Operations[0].Op == ClapProbeProtocol.OpResynthesize);
    }

    [Fact]
    public void ReloadMismatch_ReportsApplyFailed()
    {
        using var environment = new ClapProbeTestEnvironment(
            new FakeClapPluginOptions { QuantizeGainOnSave = true });
        var baseBlob = ClapTestPluginState.Create(gain: 0.5, tone: 0);
        var oursBlob = ClapTestPluginState.Create(gain: 0.75, tone: 0);
        var theirsBlob = ClapTestPluginState.Create(gain: 0.5, tone: 2);

        var result = Merge(environment, baseBlob, oursBlob, theirsBlob);

        Assert.Equal(PluginStateMergeOutcome.Conflict, result.Outcome);
        Assert.Null(result.MergedBlob);
        Assert.Contains(result.Issues, issue => issue.Code == ClapProbeProtocol.ApplyFailed);
        Assert.False(result.Evidence!.ReloadVerified);
        Assert.Contains(result.Evidence.Notes!, note => note.Contains('0'));
    }

    [Fact]
    public void LoadFailed_ReturnsOpaqueUninspectable()
    {
        using var environment = new ClapProbeTestEnvironment(
            new FakeClapPluginOptions { LoadFailure = "rejected by plugin" });
        var baseBlob = ClapTestPluginState.Create(gain: 0.5);
        var oursBlob = ClapTestPluginState.Create(gain: 0.75);
        var theirsBlob = ClapTestPluginState.Create(gain: 0.9);

        var result = Merge(environment, baseBlob, oursBlob, theirsBlob);

        Assert.Equal(PluginStateMergeOutcome.Conflict, result.Outcome);
        Assert.Null(result.MergedBlob);
        Assert.Equal("clap.probe", result.Method);
        var issue = Assert.Single(result.Issues);
        Assert.Equal("opaque.uninspectable", issue.Code);
        Assert.Contains("load-failed", issue.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void NoEditShortcut_ReturnsSideBlobWithoutRoundTrip()
    {
        using var environment = new ClapProbeTestEnvironment();
        var baseBlob = ClapTestPluginState.Create(gain: 0.5, tone: 0);
        var oursBlob = ClapTestPluginState.Create(gain: 0.8, tone: 0);
        var theirsBlob = ClapTestPluginState.Create(gain: 0.8, tone: 2);

        var result = Merge(environment, baseBlob, oursBlob, theirsBlob);

        Assert.Equal(PluginStateMergeOutcome.MergedByProbe, result.Outcome);
        Assert.Equal(theirsBlob, result.MergedBlob);
        Assert.True(result.Evidence!.ReloadVerified);
        Assert.Equal(DonorSide.Theirs, result.Evidence.NonParameterDonor);
        Assert.Equal(3, environment.Client.Invocations);
        Assert.DoesNotContain(environment.Client.Requests, request => request.Operations[0].Op == ClapProbeProtocol.OpResynthesize);
    }

    [Fact]
    public void ResynthesisDisabled_WithResidual_ConflictsWithoutCallingResynthesize()
    {
        using var environment = new ClapProbeTestEnvironment();
        var baseBlob = ClapTestPluginState.Create(gain: 0.5, residue: 7);
        var oursBlob = ClapTestPluginState.Create(gain: 0.5, residue: 11);
        var theirsBlob = ClapTestPluginState.Create(gain: 0.9, residue: 7);

        var result = Merge(environment, baseBlob, oursBlob, theirsBlob, allowResynthesis: false);

        Assert.Equal(PluginStateMergeOutcome.Conflict, result.Outcome);
        var issue = Assert.Single(result.Issues);
        Assert.Equal("residual.would-be-lost", issue.Code);
        Assert.Contains("allowResynthesis", issue.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(environment.Client.Requests, request => request.Operations[0].Op == ClapProbeProtocol.OpResynthesize);
    }

    [Fact]
    public void NonParametric_SameParametersDifferentResidue_Conflicts()
    {
        using var environment = new ClapProbeTestEnvironment();
        var baseBlob = ClapTestPluginState.Create(gain: 0.5, residue: 7);
        var oursBlob = ClapTestPluginState.Create(gain: 0.9, residue: 7);
        var theirsBlob = ClapTestPluginState.Create(gain: 0.9, residue: 12);

        var result = Merge(environment, baseBlob, oursBlob, theirsBlob);

        Assert.Equal(PluginStateMergeOutcome.Conflict, result.Outcome);
        Assert.Null(result.MergedBlob);
        Assert.Contains(result.Issues, issue => issue.Code == "nonparametric.change");
        Assert.True(result.Evidence!.ResidualChanged);
    }

    [Fact]
    public void ProbeNotAllowedOrNotAllowlisted_ReturnsNull()
    {
        using var environment = new ClapProbeTestEnvironment();
        var baseBlob = ClapTestPluginState.Create(gain: 0.5);
        var oursBlob = ClapTestPluginState.Create(gain: 0.75);
        var theirsBlob = ClapTestPluginState.Create(gain: 0.9);

        Assert.Null(environment.Resynthesizer.Resynthesize(
            Request(environment, baseBlob, oursBlob, theirsBlob, probeAllowed: false),
            Ct));

        var disabled = new PluginProbeResynthesizer(
            environment.Client,
            environment.Config with { Mode = PluginProbeMode.Off },
            environment.Catalog);
        Assert.Null(disabled.Resynthesize(Request(environment, baseBlob, oursBlob, theirsBlob), Ct));
        Assert.Equal(0, environment.Client.Invocations);
    }

    private static PluginStateMergeResult Merge(
        ClapProbeTestEnvironment environment,
        byte[] baseBlob,
        byte[] oursBlob,
        byte[] theirsBlob,
        bool probeAllowed = true,
        bool allowResynthesis = true)
    {
        var result = environment.Resynthesizer.Resynthesize(
            Request(environment, baseBlob, oursBlob, theirsBlob, probeAllowed, allowResynthesis),
            Ct);
        Assert.NotNull(result);
        return result!;
    }

    private static PluginStateMergeRequest Request(
        ClapProbeTestEnvironment environment,
        byte[] baseBlob,
        byte[] oursBlob,
        byte[] theirsBlob,
        bool probeAllowed = true,
        bool allowResynthesis = true)
    {
        return new PluginStateMergeRequest(
            new EntityId(EntityKind.Device, "device:1"),
            "Session:1/Track:1/Device:1",
            environment.Identity,
            baseBlob,
            oursBlob,
            theirsBlob,
            "binary",
            probeAllowed,
            allowResynthesis);
    }
}
