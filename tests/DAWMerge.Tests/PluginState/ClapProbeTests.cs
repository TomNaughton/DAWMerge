using System.Diagnostics;
using DAWMerge.PluginState.Clap;
using DAWMerge.PluginState.Text;
using DAWMerge.Tests.Core;
using DAWMerge.Tests.Fixtures;

namespace DAWMerge.Tests.PluginState;

/// <summary>
/// Real-plugin tests: drive the synthetic native CLAP test plugin through the ABI session and the
/// process-isolated worker. Every test skips with a clear reason when the plugin binary is absent.
/// </summary>
public sealed class ClapProbeTests
{
    private const int TimeoutMs = 20_000;

    [Theory]
    [InlineData("dawmerge", true)]
    [InlineData("dawmerge.exe", true)]
    [InlineData("DAWMerge.Desktop", true)]
    [InlineData("DAWMerge.Desktop.exe", true)]
    [InlineData("DAWMerge.Tests", false)]
    [InlineData("DAWMerge.Tests.exe", false)]
    [InlineData("dawmerge.other", false)]
    public void WorkerHost_MatchesOnlyExecutableNames(string name, bool expected)
    {
        Assert.Equal(expected, ProcessClapProbeClient.IsWorkerHost(name));
    }

    [Fact]
    public void Inspect_ThroughWorker_ReturnsThreeParametersWithDisplayStrings()
    {
        using var directory = new TestDirectory();
        var installed = SyntheticClapPluginLocator.TryInstall(directory);
        if (installed is null)
        {
            Assert.Skip(SyntheticClapPluginLocator.SkipReason);
            return;
        }

        var (allowedRoot, pluginPath) = installed.Value;
        var client = new ProcessClapProbeClient();
        var target = new ClapProbeTarget(pluginPath, allowedRoot, SyntheticClapPluginLocator.PluginId, TimeoutMs);

        var result = ClapProbeIntrospector.Inspect(
            client,
            target,
            ClapTestPluginState.Create(gain: 0.5, tone: 2, hidden: 1.0),
            TestContext.Current.CancellationToken);

        Assert.True(result.Ok, result.ErrorCode + ": " + result.ErrorMessage);
        Assert.Equal(3, result.Parameters.Count);
        Assert.Equal("0", result.Parameters[0].Id);
        Assert.Equal("gain", result.Parameters[0].Name);
        Assert.Equal(0.5, result.Parameters[0].Normalized);
        Assert.Equal("0.50", result.Parameters[0].Display);
        Assert.Equal(ParameterFlags.None, result.Parameters[0].Flags);
        Assert.Equal("tone", result.Parameters[1].Name);
        Assert.Equal("Saw", result.Parameters[1].Display);
        Assert.Equal(ParameterFlags.Stepped, result.Parameters[1].Flags);
        Assert.Equal("hidden", result.Parameters[2].Name);
        Assert.Equal("on", result.Parameters[2].Display);
        Assert.Equal(ParameterFlags.Hidden, result.Parameters[2].Flags);
    }

    [Fact]
    public void Session_ApplyEditsAndSave_ReloadsThroughFreshInstance()
    {
        using var directory = new TestDirectory();
        var installed = SyntheticClapPluginLocator.TryInstall(directory);
        if (installed is null)
        {
            Assert.Skip(SyntheticClapPluginLocator.SkipReason);
            return;
        }

        var (allowedRoot, pluginPath) = installed.Value;
        byte[] saved;
        using (var session = ClapProbeSession.Create(pluginPath, allowedRoot, SyntheticClapPluginLocator.PluginId))
        {
            Assert.True(session.StateSupported);
            Assert.True(session.ParametersSupported);
            session.LoadState(ClapTestPluginState.Create(gain: 0.5, tone: 1, residue: 0x1234));
            var reread = session.ApplyParameterEdits(
            [
                new ParameterEdit("0", 0.75),
                new ParameterEdit("1", 2.0),
            ]);
            Assert.Equal(0.75, reread.Single(parameter => parameter.Id == "0").Normalized);
            Assert.Equal(2.0, reread.Single(parameter => parameter.Id == "1").Normalized);
            saved = session.SaveState();
        }

        var parsed = ClapTestPluginState.Parse(saved);
        Assert.Equal(0.75, parsed.Gain, 9);
        Assert.Equal(2.0, parsed.Tone, 9);
        Assert.Equal(0x1234u, parsed.Residue);

        using var reload = ClapProbeSession.Create(pluginPath, allowedRoot, SyntheticClapPluginLocator.PluginId);
        reload.LoadState(saved);
        var parameters = reload.ReadParameters();
        Assert.Equal("0.75", parameters.Single(parameter => parameter.Id == "0").Display);
        Assert.Equal("Saw", parameters.Single(parameter => parameter.Id == "1").Display);
    }

    [Fact]
    public void Resynthesize_ThroughWorker_AppliesEditsAndReadsBackSavedState()
    {
        using var directory = new TestDirectory();
        var installed = SyntheticClapPluginLocator.TryInstall(directory);
        if (installed is null)
        {
            Assert.Skip(SyntheticClapPluginLocator.SkipReason);
            return;
        }

        var (allowedRoot, pluginPath) = installed.Value;
        var client = new ProcessClapProbeClient();
        var baseState = ClapTestPluginState.Create(gain: 0.5, tone: 1, residue: 0xBEEF);
        var response = client.Invoke(
            new ClapProbeRequest(
                pluginPath,
                allowedRoot,
                SyntheticClapPluginLocator.PluginId,
                TimeoutMs,
                [ClapProbeOperation.Resynthesize(baseState, [new ClapProbeParameterEdit("0", 0.75)])]),
            TestContext.Current.CancellationToken);

        Assert.True(response.Ok, response.Error?.Code + ": " + response.Error?.Message);
        var result = Assert.Single(response.Results);
        Assert.Equal(ClapProbeProtocol.OpResynthesize, result.Op);
        Assert.NotNull(result.OutputState);
        Assert.NotNull(result.ReloadParams);
        var saved = ClapTestPluginState.Parse(result.OutputState!);
        Assert.Equal(0.75, saved.Gain, 9);
        Assert.Equal(1.0, saved.Tone, 9);
        Assert.Equal(0xBEEFu, saved.Residue);
        var gain = result.ReloadParams!.Single(parameter => parameter.Id == "0");
        Assert.Equal(0.75, gain.Value, 9);
        Assert.Equal("0.75", gain.Display);
    }

    [Fact]
    public void ResidualChange_IsDetectedAsNonParameterChanged()
    {
        using var directory = new TestDirectory();
        var installed = SyntheticClapPluginLocator.TryInstall(directory);
        if (installed is null)
        {
            Assert.Skip(SyntheticClapPluginLocator.SkipReason);
            return;
        }

        var (allowedRoot, pluginPath) = installed.Value;
        var client = new ProcessClapProbeClient();
        var target = new ClapProbeTarget(pluginPath, allowedRoot, SyntheticClapPluginLocator.PluginId, TimeoutMs);
        var baseState = ClapTestPluginState.Create(gain: 0.5, tone: 1, residue: 7);
        var residualState = ClapTestPluginState.Create(gain: 0.5, tone: 1, residue: 11);

        var diff = ClapProbeIntrospector.Diff(
            client,
            target,
            baseState,
            residualState,
            TestContext.Current.CancellationToken);

        Assert.True(diff.BlobChanged);
        Assert.True(diff.NonParameterChanged);
        Assert.Empty(diff.Parameters);
        Assert.Equal("clap.probe", diff.Method);
        Assert.False(diff.IsFullyExplained);
    }

    [Fact]
    public void Worker_RejectsPluginOutsideAllowedRoot()
    {
        using var directory = new TestDirectory();
        var installed = SyntheticClapPluginLocator.TryInstall(directory, "clap-root");
        if (installed is null)
        {
            Assert.Skip(SyntheticClapPluginLocator.SkipReason);
            return;
        }

        var (_, pluginPath) = installed.Value;
        var otherRoot = directory.PathOf("other-root");
        Directory.CreateDirectory(otherRoot);
        var client = new ProcessClapProbeClient();

        var response = client.Invoke(
            new ClapProbeRequest(
                pluginPath,
                otherRoot,
                SyntheticClapPluginLocator.PluginId,
                TimeoutMs,
                [ClapProbeOperation.Inspect(ClapTestPluginState.Create())]),
            TestContext.Current.CancellationToken);

        Assert.False(response.Ok);
        Assert.NotNull(response.Error);
        Assert.Equal(ClapProbeProtocol.ProbeDenied, response.Error!.Code);
    }

    [Fact]
    public void WorkerTimeout_KillsTheProcessAndReportsPluginCrashed()
    {
        using var directory = new TestDirectory();
        var installed = SyntheticClapPluginLocator.TryInstall(directory);
        if (installed is null)
        {
            Assert.Skip(SyntheticClapPluginLocator.SkipReason);
            return;
        }

        var (allowedRoot, pluginPath) = installed.Value;
        var client = new ProcessClapProbeClient();
        Environment.SetEnvironmentVariable(ClapProbeWorker.TestSleepEnvironmentVariable, "15000");
        try
        {
            var stopwatch = Stopwatch.StartNew();
            var response = client.Invoke(
                new ClapProbeRequest(
                    pluginPath,
                    allowedRoot,
                    SyntheticClapPluginLocator.PluginId,
                    TimeoutMs: 750,
                    [ClapProbeOperation.Inspect(ClapTestPluginState.Create())]),
                TestContext.Current.CancellationToken);
            stopwatch.Stop();

            Assert.False(response.Ok);
            Assert.NotNull(response.Error);
            Assert.Equal(ClapProbeProtocol.PluginCrashed, response.Error!.Code);
            Assert.Contains("timed out", response.Error.Message, StringComparison.OrdinalIgnoreCase);
            Assert.True(
                stopwatch.ElapsedMilliseconds < 10_000,
                $"The worker was not killed promptly ({stopwatch.ElapsedMilliseconds} ms).");
        }
        finally
        {
            Environment.SetEnvironmentVariable(ClapProbeWorker.TestSleepEnvironmentVariable, null);
        }
    }
}
