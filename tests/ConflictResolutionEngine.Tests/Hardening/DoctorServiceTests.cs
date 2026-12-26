using ConflictResolutionEngine.Audio.Stems;
using ConflictResolutionEngine.Cli;
using ConflictResolutionEngine.Core.Config;
using ConflictResolutionEngine.Core.Model;
using ConflictResolutionEngine.Engine;
using ConflictResolutionEngine.PluginState.Clap;
using ConflictResolutionEngine.Tests.Cli;
using ConflictResolutionEngine.Tests.Core;

namespace ConflictResolutionEngine.Tests.Hardening;

public sealed class DoctorServiceTests
{
    private static readonly string[] ExpectedCheckNames =
    [
        "runtime",
        "git",
        "p4",
        "adapters",
        "config",
        "stems",
        "plugins",
        "states",
    ];

    [Fact]
    public void DoctorCommand_OnTempRepo_ExitsZero_AndListsEveryCheck()
    {
        using var directory = new TestDirectory();

        var result = CliHarness.Run(["doctor", "--repo", directory.Root, "--json"]);

        Assert.Equal(ExitCodes.Success, result.ExitCode);
        Assert.Equal(string.Empty, result.Stderr);
        using var document = CliHarness.ParseJsonObject(result);
        var root = document.RootElement;
        Assert.True(root.GetProperty("ok").GetBoolean());
        var names = root.GetProperty("checks")
            .EnumerateArray()
            .Select(static check => check.GetProperty("name").GetString())
            .ToArray();
        Assert.Equal(ExpectedCheckNames, names);
        Assert.Equal(0, root.GetProperty("failureCount").GetInt32());
    }

    [Fact]
    public void DoctorCommand_Strict_ExitsOneWhenWarningsExist()
    {
        using var directory = new TestDirectory();

        var result = CliHarness.Run(["doctor", "--strict", "--repo", directory.Root, "--json"]);

        Assert.Equal(ExitCodes.ConflictsOrFailed, result.ExitCode);
        using var document = CliHarness.ParseJsonObject(result);
        var root = document.RootElement;
        Assert.False(root.GetProperty("ok").GetBoolean());
        Assert.Equal(1, root.GetProperty("exitCode").GetInt32());
        Assert.True(root.GetProperty("warningCount").GetInt32() > 0);
        Assert.Equal(0, root.GetProperty("warnings").GetArrayLength());
    }

    [Fact]
    public void DoctorService_CleanRequest_IsStrictlyOk()
    {
        using var directory = new TestDirectory();
        directory.WriteFile(".gitignore", ".dawmerge/\n");
        var stateDirectory = directory.PathOf(".dawmerge/state");
        var executable = Path.Combine(directory.Root, "bin", OperatingSystem.IsWindows() ? "dawmerge.exe" : "dawmerge");
        var repository = directory.Root.Replace('\\', '/');
        var executableForward = executable.Replace('\\', '/');
        var request = new DoctorRequest(
            directory.Root,
            DawmergeConfig.Default,
            StateDirectory: stateDirectory,
            ExecutablePath: executable,
            Git: new DoctorGitInfo(
                true,
                "git version 2.56.0",
                true,
                true,
                $"\"{executableForward}\" merge-driver --repo \"{repository}\" %O %A %B %L %P"),
            P4: DoctorP4Info.Unavailable,
            PluginCatalog: new ClapPluginCatalog([directory.PathOf("clap-root")]));

        var report = new DoctorService().Run(request);

        Assert.True(
            report.IsStrictOk,
            string.Join("; ", report.Checks.Select(static check => $"{check.Name}={check.Status}:{check.Detail}")));
        Assert.Equal(ExpectedCheckNames, report.Checks.Select(static check => check.Name).ToArray());
    }
    [Fact]
    public void DoctorService_ReportsStemProblems_CorruptManifest_AndUnwritableStateDirectory()
    {
        using var directory = new TestDirectory();
        var store = new StemStore(directory.Root);
        var missing = new StemEntry
        {
            Id = "st-missing",
            ProjectPath = "song.als",
            TrackKey = "Track:als:1",
            BlobFile = "missing.wav",
            BlobHash = ContentHash.OfString("missing"),
        };
        store.SaveManifest(new StemManifest { Entries = [missing] });
        Directory.CreateDirectory(store.BlobsDirectory);
        File.WriteAllBytes(Path.Combine(store.BlobsDirectory, new string('a', 64) + ".wav"), [1, 2, 3]);

        var orphanReport = new DoctorService().Run(directory.Root, DawmergeConfig.Default);
        Assert.Equal(DoctorStatus.Warn, Check(orphanReport, "stems").Status);

        File.WriteAllText(store.ManifestPath, "{not valid json");
        var corruptReport = new DoctorService().Run(directory.Root, DawmergeConfig.Default);
        Assert.Equal(DoctorStatus.Fail, Check(corruptReport, "stems").Status);

        var blocker = directory.WriteFile("state-blocker", "not a directory");
        var blocked = new DoctorService().Run(new DoctorRequest(
            directory.Root,
            DawmergeConfig.Default,
            StateDirectory: blocker));
        Assert.Equal(DoctorStatus.Fail, Check(blocked, "adapters").Status);
    }

    [Fact]
    public void DoctorService_ReportsConfigWarningAndError_AndPluginOutsideRoots()
    {
        using var directory = new TestDirectory();
        var configWarning = new DoctorService().Run(new DoctorRequest(
            directory.Root,
            DawmergeConfig.Default,
            ConfigWarnings: ["Unknown configuration property '$.x' ignored."]));
        Assert.Equal(DoctorStatus.Warn, Check(configWarning, "config").Status);

        var configError = new DoctorService().Run(new DoctorRequest(
            directory.Root,
            DawmergeConfig.Default,
            ConfigError: "Malformed JSON"));
        Assert.Equal(DoctorStatus.Fail, Check(configError, "config").Status);

        var catalog = new ClapPluginCatalog([directory.PathOf("clap-root")]);
        var pluginConfig = DawmergeConfig.Default with
        {
            PluginProbe = PluginProbeConfig.Default with
            {
                Mode = PluginProbeMode.Allowlist,
                AllowedPlugins = [directory.PathOf("repo-plugin.clap")],
            },
        };
        var plugins = new DoctorService(catalog: catalog).Run(new DoctorRequest(
            directory.Root,
            pluginConfig,
            PluginCatalog: catalog));
        Assert.Equal(DoctorStatus.Fail, Check(plugins, "plugins").Status);
    }

    private static DoctorCheck Check(DoctorReport report, string name)
    {
        return report.Checks.Single(check => string.Equals(check.Name, name, StringComparison.Ordinal));
    }
}
