using System.Text.Json.Nodes;
using ConflictResolutionEngine.Cli.Output;
using ConflictResolutionEngine.Formats;
using ConflictResolutionEngine.Vcs.Git;

namespace ConflictResolutionEngine.Cli.Commands;

/// <summary>
/// <c>dawmerge git install|uninstall|status</c>: manages the managed <c>.gitattributes</c> block,
/// <c>merge.dawmerge.*</c> and <c>diff.dawmerge.textconv</c> configuration.
/// </summary>
public static class GitCommands
{
    public static CommandSpec Spec { get; } = new(
        "git",
        "Install, uninstall or inspect Git integration (install|uninstall|status).",
        "usage: dawmerge git <install|uninstall|status> [--global] [--opaque <glob>]...",
        [
            new OptionSpec("--global", TakesValue: false, Help: "operate on the global Git configuration"),
            new OptionSpec("--opaque", TakesValue: true, Repeatable: true, Help: "glob for opaque binary project files"),
        ],
        HandleAsync);

    private static async Task<int> HandleAsync(CommandContext context, CancellationToken cancellationToken)
    {
        var positionals = context.Args.Positionals;
        if (positionals.Count != 1)
        {
            throw new CliUsageException("Expected one git action: install, uninstall or status.");
        }

        var action = positionals[0];
        var global = context.Args.Has("--global");
        var opaqueGlobs = context.Args.Values("--opaque");
        var installer = new GitInstaller();
        try
        {
            return action switch
            {
                "install" => await InstallAsync(context, installer, global, opaqueGlobs, cancellationToken).ConfigureAwait(false),
                "uninstall" => await UninstallAsync(context, installer, global, cancellationToken).ConfigureAwait(false),
                "status" => await StatusAsync(context, installer, global, cancellationToken).ConfigureAwait(false),
                _ => throw new CliUsageException(
                    $"Unknown git action '{action}'. Expected install, uninstall or status."),
            };
        }
        catch (Exception exception) when (exception is InvalidOperationException
            or IOException
            or UnauthorizedAccessException
            or ArgumentException)
        {
            return context.Fail(ExitCodes.ConflictsOrFailed, "git-error", exception.Message);
        }
    }

    private static async Task<int> InstallAsync(
        CommandContext context,
        GitInstaller installer,
        bool global,
        IReadOnlyList<string> opaqueGlobs,
        CancellationToken cancellationToken)
    {
        var options = new GitInstallOptions(
            global ? null : context.RepoRoot,
            global,
            ResolveCliExecutablePath(),
            opaqueGlobs);
        var report = await installer.InstallAsync(options, cancellationToken).ConfigureAwait(false);
        foreach (var warning in report.Warnings)
        {
            context.Stderr.WriteLine("warning: " + warning);
        }

        if (context.Json)
        {
            var keys = new JsonArray();
            foreach (var key in report.ConfigKeysSet)
            {
                keys.Add(key);
            }

            var data = new JsonObject
            {
                ["action"] = "install",
                ["attributesPath"] = report.AttributesPath,
                ["blockAdded"] = report.BlockAdded,
                ["configKeysSet"] = keys,
            };
            JsonOutput.WriteEnvelope(context.Stdout, data, ExitCodes.Success, report.Warnings);
        }
        else
        {
            var output = context.CreateTextOutput();
            output.WriteKeyValues(
            [
                new KeyValuePair<string, string>("installed", "true"),
                new KeyValuePair<string, string>("attributes", report.AttributesPath),
                new KeyValuePair<string, string>("block-added", report.BlockAdded ? "true" : "false"),
                new KeyValuePair<string, string>("config", string.Join(", ", report.ConfigKeysSet)),
            ]);
        }

        return ExitCodes.Success;
    }

    private static async Task<int> UninstallAsync(
        CommandContext context,
        GitInstaller installer,
        bool global,
        CancellationToken cancellationToken)
    {
        var options = new GitInstallOptions(global ? null : context.RepoRoot, global);
        var report = await installer.UninstallAsync(options, cancellationToken).ConfigureAwait(false);
        if (context.Json)
        {
            var keys = new JsonArray();
            foreach (var key in report.ConfigKeysSet)
            {
                keys.Add(key);
            }

            var data = new JsonObject
            {
                ["action"] = "uninstall",
                ["attributesPath"] = report.AttributesPath,
                ["blockRemoved"] = report.BlockAdded,
                ["configKeysUnset"] = keys,
            };
            JsonOutput.WriteEnvelope(context.Stdout, data, ExitCodes.Success, report.Warnings);
        }
        else
        {
            var output = context.CreateTextOutput();
            output.WriteKeyValues(
            [
                new KeyValuePair<string, string>("uninstalled", "true"),
                new KeyValuePair<string, string>("attributes", report.AttributesPath),
                new KeyValuePair<string, string>("block-removed", report.BlockAdded ? "true" : "false"),
                new KeyValuePair<string, string>("config", string.Join(", ", report.ConfigKeysSet)),
            ]);
        }

        return ExitCodes.Success;
    }

    private static async Task<int> StatusAsync(
        CommandContext context,
        GitInstaller installer,
        bool global,
        CancellationToken cancellationToken)
    {
        var status = await installer
            .GetStatusAsync(global, global ? null : context.RepoRoot, cancellationToken)
            .ConfigureAwait(false);
        var adapters = AdapterRegistry.CreateDefault().Adapters
            .Select(static adapter => adapter.FormatId)
            .ToList();
        if (context.Json)
        {
            var adapterArray = new JsonArray();
            foreach (var adapter in adapters)
            {
                adapterArray.Add(adapter);
            }

            var data = new JsonObject
            {
                ["global"] = status.Global,
                ["repoRoot"] = status.RepoRoot,
                ["installed"] = status.Installed,
                ["attributesPath"] = status.AttributesPath,
                ["attributesBlockPresent"] = status.AttributesBlockPresent,
                ["name"] = status.Name,
                ["driver"] = status.DriverCommand,
                ["textconv"] = status.TextConvCommand,
                ["adapters"] = adapterArray,
            };
            JsonOutput.WriteEnvelope(context.Stdout, data, ExitCodes.Success, status.Warnings);
        }
        else
        {
            var output = context.CreateTextOutput();
            output.WriteKeyValues(
            [
                new KeyValuePair<string, string>("installed", status.Installed ? "true" : "false"),
                new KeyValuePair<string, string>("scope", status.Global ? "global" : "local"),
                new KeyValuePair<string, string>("attributes", status.AttributesPath),
                new KeyValuePair<string, string>("block", status.AttributesBlockPresent ? "present" : "missing"),
                new KeyValuePair<string, string>("driver", status.DriverCommand ?? "(not configured)"),
                new KeyValuePair<string, string>("textconv", status.TextConvCommand ?? "(not configured)"),
                new KeyValuePair<string, string>("adapters", string.Join(", ", adapters)),
            ]);
        }

        return ExitCodes.Success;
    }

    private static string ResolveCliExecutablePath()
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

        return processPath
            ?? throw new InvalidOperationException("Could not determine the dawmerge executable path.");
    }
}