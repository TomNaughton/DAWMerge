using System.Globalization;
using System.Text.Json.Nodes;
using DAWMerge.Cli.Output;
using DAWMerge.Core.Config;
using DAWMerge.Vcs.Perforce;

namespace DAWMerge.Cli.Commands;

/// <summary>
/// <c>dawmerge p4</c>: Perforce Helix Core integration without a server-side driver —
/// <c>p4 resolve</c> (merge and accept pending resolves), <c>p4 status</c> (list pending resolves)
/// and <c>p4 trigger change-content &lt;change&gt;</c> (submit trigger entry point).
/// </summary>
public static class P4Command
{
    public static CommandSpec Spec { get; } = new(
        "p4",
        "Perforce integration: resolve pending conflicts, inspect status and run submit triggers.",
        "usage: dawmerge p4 <resolve|status|trigger change-content <change>> [options] [files...]",
        [
            new OptionSpec("--dry-run", TakesValue: false, Help: "resolve: merge in memory without writing files, state or running p4"),
            new OptionSpec("--actor", TakesValue: true, Help: "actor recorded on merge states"),
            new OptionSpec("--include", TakesValue: true, Repeatable: true, Help: "trigger: only validate files matching this glob"),
            new OptionSpec("--stems", TakesValue: true, Help: "trigger: reserved server-side stem directory"),
        ],
        HandleAsync);

    private static async Task<int> HandleAsync(CommandContext context, CancellationToken cancellationToken)
    {
        var positionals = context.Args.Positionals;
        if (positionals.Count == 0)
        {
            throw new CliUsageException("Expected a p4 action: resolve, status or trigger.");
        }

        var action = positionals[0];
        if (!string.Equals(action, "resolve", StringComparison.Ordinal)
            && !string.Equals(action, "status", StringComparison.Ordinal)
            && !string.Equals(action, "trigger", StringComparison.Ordinal))
        {
            throw new CliUsageException($"Unknown p4 action '{action}'. Expected resolve, status or trigger.");
        }

        var config = LoadConfig(context);
        var client = context.WorkspaceClient?.ForProject(context.RepoRoot, config.Perforce) ?? new PerforceClient(config.Perforce);
        if (!await client.IsAvailableAsync(cancellationToken).ConfigureAwait(false))
        {
            return context.Fail(
                ExitCodes.UsageError,
                "p4-not-found",
                $"p4 executable '{config.Perforce.P4Executable}' was not found or could not be started.");
        }

        try
        {
            return action switch
            {
                "resolve" => await ResolveAsync(context, client, config, positionals, cancellationToken).ConfigureAwait(false),
                "status" => await StatusAsync(context, client, cancellationToken).ConfigureAwait(false),
                _ => await TriggerAsync(context, client, config, positionals, cancellationToken).ConfigureAwait(false),
            };
        }
        catch (CliUsageException)
        {
            throw;
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or InvalidOperationException
            or ArgumentException)
        {
            return context.Fail(ExitCodes.ConflictsOrFailed, "p4-error", exception.Message);
        }
    }

    private static async Task<int> ResolveAsync(
        CommandContext context,
        PerforceClient client,
        DawmergeConfig config,
        IReadOnlyList<string> positionals,
        CancellationToken cancellationToken)
    {
        var files = positionals.Skip(1).ToList();
        var actor = context.Args.Value("--actor") ?? DefaultActor();
        var request = new P4ResolveRequest(files, config, context.Args.Has("--dry-run"), actor);
        var service = new P4ResolveService(client);
        var report = await service.ResolveAsync(request, cancellationToken).ConfigureAwait(false);
        var exitCode = report.ExitCode;
        if (context.Json)
        {
            var filesArray = new JsonArray();
            foreach (var file in report.Files)
            {
                filesArray.Add(new JsonObject
                {
                    ["file"] = file.ClientFile,
                    ["depotPath"] = file.DepotPath,
                    ["outcome"] = file.Outcome.ToString(),
                    ["stateId"] = file.StateId?.Value,
                    ["conflicts"] = file.ConflictCount,
                    ["verdict"] = file.Verdict?.ToString(),
                    ["next"] = file.Next,
                    ["message"] = file.Message,
                });
            }

            var data = new JsonObject
            {
                ["dryRun"] = report.DryRun,
                ["files"] = filesArray,
            };
            JsonOutput.WriteEnvelope(context.Stdout, data, exitCode);
        }
        else
        {
            var output = context.CreateTextOutput();
            output.WriteKeyValues(
            [
                new KeyValuePair<string, string>("dry-run", report.DryRun ? "true" : "false"),
                new KeyValuePair<string, string>("files", report.Files.Count.ToString(CultureInfo.InvariantCulture)),
            ]);
            if (report.Files.Count > 0)
            {
                var rows = new List<IReadOnlyList<string>>(report.Files.Count);
                foreach (var file in report.Files)
                {
                    rows.Add(
                    [
                        file.ClientFile,
                        file.DepotPath ?? "-",
                        file.Outcome.ToString(),
                        file.StateId?.Value ?? "-",
                        file.ConflictCount.ToString(CultureInfo.InvariantCulture),
                        file.Verdict?.ToString() ?? "-",
                        file.Message ?? "-",
                    ]);
                }

                output.WriteTable(["FILE", "DEPOT", "OUTCOME", "STATE", "CONFLICTS", "VERDICT", "MESSAGE"], rows);
            }

            foreach (var file in report.Files)
            {
                if (file.Next is not null)
                {
                    output.WriteLine("next: " + file.Next);
                }
            }
        }

        return exitCode;
    }

    private static async Task<int> StatusAsync(
        CommandContext context,
        PerforceClient client,
        CancellationToken cancellationToken)
    {
        var service = new P4ResolveService(client);
        var pending = await service.StatusAsync(cancellationToken).ConfigureAwait(false);
        if (context.Json)
        {
            var array = new JsonArray();
            foreach (var preview in pending)
            {
                array.Add(new JsonObject
                {
                    ["clientFile"] = preview.ClientFile,
                    ["depotFile"] = preview.DepotFile,
                    ["theirsDepotPath"] = preview.TheirsDepotPath,
                    ["theirsRevision"] = preview.TheirsRevision,
                    ["op"] = preview.Op,
                });
            }

            JsonOutput.WriteEnvelope(context.Stdout, new JsonObject { ["pending"] = array }, ExitCodes.Success);
        }
        else
        {
            var output = context.CreateTextOutput();
            output.WriteKeyValues(
            [
                new KeyValuePair<string, string>("pending", pending.Count.ToString(CultureInfo.InvariantCulture)),
            ]);
            if (pending.Count > 0)
            {
                var rows = new List<IReadOnlyList<string>>(pending.Count);
                foreach (var preview in pending)
                {
                    rows.Add(
                    [
                        preview.ClientFile,
                        preview.DepotFile,
                        preview.TheirsDepotPath + (preview.TheirsRevision is null ? string.Empty : "#" + preview.TheirsRevision),
                        preview.Op,
                    ]);
                }

                output.WriteTable(["CLIENT", "DEPOT", "THEIRS", "OP"], rows);
            }
        }

        return ExitCodes.Success;
    }

    private static async Task<int> TriggerAsync(
        CommandContext context,
        PerforceClient client,
        DawmergeConfig config,
        IReadOnlyList<string> positionals,
        CancellationToken cancellationToken)
    {
        if (positionals.Count < 3
            || !string.Equals(positionals[1], "change-content", StringComparison.Ordinal)
            || string.IsNullOrWhiteSpace(positionals[2]))
        {
            throw new CliUsageException("Expected: dawmerge p4 trigger change-content <change>.");
        }

        var change = positionals[2];
        var options = new P4TriggerOptions(context.Args.Values("--include"), context.Args.Value("--stems"));
        var service = new P4TriggerService(client, maxStateBytes: config.PluginProbe.MaxStateBytes);
        P4TriggerReport report;
        try
        {
            report = await service.RunChangeContentAsync(change, options, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException and not CliUsageException)
        {
            var line = "DAWMERGE: internal error: " + exception.Message;
            if (context.Json)
            {
                JsonOutput.WriteEnvelope(
                    context.Stdout,
                    new JsonObject { ["change"] = change, ["lines"] = new JsonArray(line) },
                    ExitCodes.ConflictsOrFailed);
            }
            else
            {
                context.Stdout.WriteLine(line);
            }

            return ExitCodes.ConflictsOrFailed;
        }

        if (context.Json)
        {
            var lines = new JsonArray();
            foreach (var line in report.OutputLines)
            {
                lines.Add(line);
            }

            var files = new JsonArray();
            foreach (var file in report.Files)
            {
                files.Add(new JsonObject
                {
                    ["depotPath"] = file.DepotPath,
                    ["action"] = file.Action,
                    ["ok"] = file.Ok,
                    ["code"] = file.Code,
                    ["message"] = file.Message,
                    ["previousHeadBytes"] = file.PreviousHeadBytes,
                });
            }

            JsonOutput.WriteEnvelope(
                context.Stdout,
                new JsonObject { ["change"] = change, ["lines"] = lines, ["files"] = files },
                report.ExitCode);
        }
        else
        {
            foreach (var line in report.OutputLines)
            {
                context.Stdout.WriteLine(line);
            }
        }

        return report.ExitCode;
    }

    private static DawmergeConfig LoadConfig(CommandContext context)
    {
        try
        {
            return ConfigLoader.Load(context.RepoRoot, [], ConfigLoader.ProcessEnvironment()).Config;
        }
        catch (ConfigException exception)
        {
            throw new CliUsageException(exception.Message);
        }
    }

    private static string DefaultActor()
    {
        foreach (var variable in new[] { "P4USER", "USERNAME", "USER" })
        {
            var value = Environment.GetEnvironmentVariable(variable);
            if (!string.IsNullOrWhiteSpace(value))
            {
                return value;
            }
        }

        return "dawmerge";
    }
}
