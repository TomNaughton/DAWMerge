using System.Globalization;
using System.Text.Json.Nodes;
using ConflictResolutionEngine.Cli.Output;
using ConflictResolutionEngine.PluginState.Clap;

namespace ConflictResolutionEngine.Cli.Commands;

/// <summary>
/// <c>dawmerge plugin list</c>: lists the CLAP plugin files found under the OS plugin roots with
/// size and modification time. Files only: descriptors and parameters require the probe worker.
/// </summary>
public static class PluginCommand
{
    public static CommandSpec Spec { get; } = new(
        "plugin",
        "List CLAP plugins in the OS plugin directories (list).",
        "usage: dawmerge plugin list [--json]",
        [],
        HandleAsync);

    private static Task<int> HandleAsync(CommandContext context, CancellationToken cancellationToken)
    {
        _ = cancellationToken;
        var positionals = context.Args.Positionals;
        if (positionals.Count != 1 || !string.Equals(positionals[0], "list", StringComparison.Ordinal))
        {
            throw new CliUsageException("Expected one plugin action: list.");
        }

        var catalog = ClapPluginCatalog.Default;
        var plugins = catalog.Enumerate();
        if (context.Json)
        {
            var roots = new JsonArray();
            foreach (var root in catalog.Roots)
            {
                roots.Add(root);
            }

            var entries = new JsonArray();
            foreach (var plugin in plugins)
            {
                entries.Add(new JsonObject
                {
                    ["path"] = plugin.Path,
                    ["sizeBytes"] = plugin.SizeBytes,
                    ["modifiedUtc"] = plugin.ModifiedUtc.ToString("O", CultureInfo.InvariantCulture),
                });
            }

            var data = new JsonObject
            {
                ["roots"] = roots,
                ["plugins"] = entries,
            };
            JsonOutput.WriteEnvelope(context.Stdout, data, ExitCodes.Success);
        }
        else
        {
            var output = context.CreateTextOutput();
            output.WriteKeyValues(
            [
                new KeyValuePair<string, string>("roots", string.Join(", ", catalog.Roots)),
                new KeyValuePair<string, string>(
                    "plugins",
                    plugins.Count.ToString(CultureInfo.InvariantCulture)),
            ]);
            if (plugins.Count > 0)
            {
                var rows = new List<IReadOnlyList<string>>(plugins.Count);
                foreach (var plugin in plugins)
                {
                    rows.Add(
                    [
                        plugin.Path,
                        plugin.SizeBytes.ToString(CultureInfo.InvariantCulture),
                        plugin.ModifiedUtc.ToString("O", CultureInfo.InvariantCulture),
                    ]);
                }

                output.WriteTable(["PATH", "SIZE", "MODIFIED"], rows);
            }
        }

        return Task.FromResult(ExitCodes.Success);
    }
}

/// <summary>
/// Hidden <c>dawmerge plugin-probe</c> worker entry point spawned by
/// <see cref="ProcessClapProbeClient"/>: runs one request document and writes the response
/// document. Not listed in help; registers only in the host's hidden command table.
/// </summary>
public static class PluginProbeCommand
{
    public static CommandSpec Spec { get; } = new(
        "plugin-probe",
        "Internal CLAP probe worker.",
        "usage: dawmerge plugin-probe --request <file> --response <file>",
        [
            new OptionSpec("--request", TakesValue: true, Required: true, Help: "probe request JSON file"),
            new OptionSpec("--response", TakesValue: true, Required: true, Help: "probe response JSON file to write"),
        ],
        HandleAsync);

    private static Task<int> HandleAsync(CommandContext context, CancellationToken cancellationToken)
    {
        _ = cancellationToken;
        var requestPath = context.Args.RequireValue("--request");
        var responsePath = context.Args.RequireValue("--response");
        return Task.FromResult(ClapProbeWorker.Run(requestPath, responsePath));
    }
}
