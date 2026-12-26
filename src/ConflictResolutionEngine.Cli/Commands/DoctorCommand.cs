using System.Globalization;
using System.Reflection;
using System.Text.Json.Nodes;
using ConflictResolutionEngine.Cli.Output;
using ConflictResolutionEngine.Core.Config;
using ConflictResolutionEngine.Core.State;
using ConflictResolutionEngine.Engine;
using ConflictResolutionEngine.PluginState.Clap;
using ConflictResolutionEngine.Vcs.Git;
using ConflictResolutionEngine.Vcs.Perforce;

namespace ConflictResolutionEngine.Cli.Commands;

/// <summary>
/// <c>dawmerge doctor [--strict]</c>: runtime, git, p4, adapter/state-directory, config, stem,
/// plugin-catalog and merge-state diagnostics. Exit 0 when no check fails (and, with
/// <c>--strict</c>, no check warns); exit 1 otherwise.
/// </summary>
public static class DoctorCommand
{
    public static CommandSpec Spec { get; } = new(
        "doctor",
        "Check the runtime, Git/Perforce integration, config, stems, plugins and merge states.",
        "usage: dawmerge doctor [--strict]",
        [
            new OptionSpec("--strict", TakesValue: false, Help: "exit 1 when any check reports a warning"),
        ],
        HandleAsync);

    private static async Task<int> HandleAsync(CommandContext context, CancellationToken cancellationToken)
    {
        var config = DawmergeConfig.Default;
        string? configFilePath = null;
        string? configError = null;
        IReadOnlyList<string> configWarnings = [];
        string? configuredStateDirectory = null;
        try
        {
            var loaded = ConfigLoader.Load(context.RepoRoot, [], ConfigLoader.ProcessEnvironment());
            config = loaded.Config;
            configFilePath = loaded.ConfigFilePath;
            configWarnings = loaded.Warnings;
            configuredStateDirectory = loaded.StateDirectory;
        }
        catch (ConfigException exception)
        {
            configError = $"{exception.Message} ({exception.JsonPath})";
        }

        var stateDirectory = StateLocationResolver.Resolve(
            context.RepoRoot,
            context.Globals.StateDirectory ?? configuredStateDirectory,
            GitProcess.TryGetAbsoluteGitDir);
        var git = await CollectGitAsync(context.RepoRoot, cancellationToken).ConfigureAwait(false);
        var p4 = await CollectP4Async(config, cancellationToken).ConfigureAwait(false);
        var request = new DoctorRequest(
            context.RepoRoot,
            config,
            configFilePath,
            configWarnings,
            configError,
            stateDirectory,
            ResolveExecutablePath(),
            ResolveToolVersion(),
            git,
            p4,
            ClapPluginCatalog.Default);
        var report = new DoctorService().Run(request);
        var strict = context.Args.Has("--strict");
        var exitCode = report.FailureCount > 0 || (strict && report.WarningCount > 0)
            ? ExitCodes.ConflictsOrFailed
            : ExitCodes.Success;
        Output(context, report, strict, exitCode);
        return exitCode;
    }

    private static async Task<DoctorGitInfo> CollectGitAsync(string repoRoot, CancellationToken cancellationToken)
    {
        var git = new GitProcess();
        var versionResult = await git.RunAsync(["--version"], repoRoot, cancellationToken).ConfigureAwait(false);
        if (!versionResult.Succeeded)
        {
            return DoctorGitInfo.Unavailable;
        }

        var version = versionResult.StdOut.Trim();
        var insideResult = await git.RunAsync(["rev-parse", "--is-inside-work-tree"], repoRoot, cancellationToken)
            .ConfigureAwait(false);
        var inside = insideResult.Succeeded
            && string.Equals(insideResult.StdOut.Trim(), "true", StringComparison.OrdinalIgnoreCase);
        if (!inside)
        {
            return new DoctorGitInfo(true, version, false, false, null);
        }

        var attributesPath = Path.Combine(repoRoot, ".gitattributes");
        var attributesBlock = File.Exists(attributesPath)
            && GitAttributesBlock.ContainsBlock(File.ReadAllText(attributesPath));
        var driverResult = await git.RunAsync(
                ["config", "--get", GitInstaller.DriverConfigKey],
                repoRoot,
                cancellationToken)
            .ConfigureAwait(false);
        var driver = driverResult.Succeeded ? driverResult.StdOut.Trim() : null;
        return new DoctorGitInfo(true, version, true, attributesBlock, string.IsNullOrEmpty(driver) ? null : driver);
    }

    private static async Task<DoctorP4Info> CollectP4Async(DawmergeConfig config, CancellationToken cancellationToken)
    {
        var client = new PerforceClient(config.Perforce);
        var versionResult = await client.RunAsync(["-V"], cancellationToken: cancellationToken).ConfigureAwait(false);
        if (versionResult.NotFound)
        {
            return DoctorP4Info.Unavailable;
        }

        var version = FirstLine(versionResult.StdOut);
        return new DoctorP4Info(true, version);
    }

    private static string? FirstLine(string text)
    {
        foreach (var line in text.Split('\n'))
        {
            var trimmed = line.Trim();
            if (trimmed.Length > 0)
            {
                return trimmed;
            }
        }

        return null;
    }
    private static void Output(CommandContext context, DoctorReport report, bool strict, int exitCode)
    {
        if (context.Json)
        {
            var checks = new JsonArray();
            foreach (var check in report.Checks)
            {
                checks.Add(new JsonObject
                {
                    ["name"] = check.Name,
                    ["status"] = check.Status.ToString(),
                    ["detail"] = check.Detail,
                });
            }

            var data = new JsonObject
            {
                ["strict"] = strict,
                ["failureCount"] = report.FailureCount,
                ["warningCount"] = report.WarningCount,
                ["checks"] = checks,
            };
            JsonOutput.WriteEnvelope(context.Stdout, data, exitCode);
            return;
        }

        var output = context.CreateTextOutput();
        output.WriteKeyValues(
        [
            new KeyValuePair<string, string>("checks", report.Checks.Count.ToString(CultureInfo.InvariantCulture)),
            new KeyValuePair<string, string>("failures", report.FailureCount.ToString(CultureInfo.InvariantCulture)),
            new KeyValuePair<string, string>("warnings", report.WarningCount.ToString(CultureInfo.InvariantCulture)),
        ]);
        var rows = new List<IReadOnlyList<string>>(report.Checks.Count);
        foreach (var check in report.Checks)
        {
            rows.Add([check.Name, check.Status.ToString(), check.Detail]);
        }

        output.WriteTable(["CHECK", "STATUS", "DETAIL"], rows);
    }

    private static string ResolveToolVersion()
    {
        var assembly = typeof(CliHost).Assembly;
        var informational = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        return string.IsNullOrWhiteSpace(informational)
            ? assembly.GetName().Version?.ToString() ?? "0.0.0"
            : informational;
    }

    private static string ResolveExecutablePath()
    {
        var processPath = Environment.ProcessPath;
        if (!string.IsNullOrWhiteSpace(processPath))
        {
            var name = Path.GetFileNameWithoutExtension(processPath);
            if (string.Equals(name, "dawmerge", StringComparison.OrdinalIgnoreCase))
            {
                return processPath;
            }
        }

        var exeName = OperatingSystem.IsWindows() ? "dawmerge.exe" : "dawmerge";
        var candidate = Path.Combine(AppContext.BaseDirectory, exeName);
        if (File.Exists(candidate))
        {
            return candidate;
        }

        return processPath ?? candidate;
    }
}
