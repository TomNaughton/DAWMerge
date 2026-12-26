using System.Globalization;
using System.Text.Json.Nodes;
using ConflictResolutionEngine.Cli.Output;
using ConflictResolutionEngine.Core.Config;
using ConflictResolutionEngine.Core.State;

namespace ConflictResolutionEngine.Cli.Commands;

/// <summary>
/// <c>dawmerge state &lt;list|show|prune&gt;</c>: inspects stored merge states and removes state
/// directories (including stored input copies) with <c>prune [--older-than 30d] [--applied-only]
/// [--dry-run]</c>.
/// </summary>
public static class StateCommand
{
    public static CommandSpec Spec { get; } = new(
        "state",
        "List, show or prune stored merge states and their stored inputs.",
        "usage: dawmerge state <list|show|prune> [--older-than <time>] [--applied-only] [--dry-run]",
        [
            new OptionSpec("--older-than", TakesValue: true, Help: "prune: only states older than <n>[s|m|h|d] (for example 30d)"),
            new OptionSpec("--applied-only", TakesValue: false, Help: "prune: only states that were applied"),
            new OptionSpec("--dry-run", TakesValue: false, Help: "prune: list matching states without deleting them"),
        ],
        HandleAsync);

    private static Task<int> HandleAsync(CommandContext context, CancellationToken cancellationToken)
    {
        _ = cancellationToken;
        var positionals = context.Args.Positionals;
        if (positionals.Count == 0)
        {
            throw new CliUsageException("Expected a state action: list, show or prune.");
        }

        var action = positionals[0];
        var stateDirectory = AudioCliSupport.ResolveStateDirectory(context);
        var store = new MergeStateStore(stateDirectory);
        return action switch
        {
            "list" => Task.FromResult(List(context, store)),
            "show" => Task.FromResult(Show(context, store, positionals)),
            "prune" => Task.FromResult(Prune(context, store)),
            _ => throw new CliUsageException(
                $"Unknown state action '{action}'. Expected list, show or prune."),
        };
    }

    private static int List(CommandContext context, MergeStateStore store)
    {
        var states = store.List();
        if (context.Json)
        {
            var array = new JsonArray();
            foreach (var state in states)
            {
                array.Add(StateSummaryNode(store, state));
            }

            var data = new JsonObject
            {
                ["stateDirectory"] = store.StateDirectory,
                ["count"] = states.Count,
                ["states"] = array,
            };
            JsonOutput.WriteEnvelope(context.Stdout, data, ExitCodes.Success);
        }
        else
        {
            var output = context.CreateTextOutput();
            output.WriteKeyValues(
            [
                new KeyValuePair<string, string>("state-directory", store.StateDirectory),
                new KeyValuePair<string, string>("states", states.Count.ToString(CultureInfo.InvariantCulture)),
            ]);
            if (states.Count > 0)
            {
                var rows = new List<IReadOnlyList<string>>(states.Count);
                foreach (var state in states)
                {
                    rows.Add(
                    [
                        state.Id.Value,
                        state.ProjectPath,
                        state.FormatId,
                        state.Status.ToString(),
                        state.CreatedAtUtc.ToString("O", CultureInfo.InvariantCulture),
                        state.Applied ? "true" : "false",
                        state.Conflicts.Count.ToString(CultureInfo.InvariantCulture),
                        state.Vcs,
                    ]);
                }

                output.WriteTable(["ID", "PROJECT", "FORMAT", "STATUS", "CREATED", "APPLIED", "CONFLICTS", "VCS"], rows);
            }
        }

        return ExitCodes.Success;
    }
    private static int Show(CommandContext context, MergeStateStore store, IReadOnlyList<string> positionals)
    {
        if (positionals.Count != 2 || string.IsNullOrWhiteSpace(positionals[1]))
        {
            throw new CliUsageException("Expected: dawmerge state show <id>.");
        }

        var idText = positionals[1];
        if (!StateId.TryParse(idText, out var id) || !store.TryLoad(id, out var state) || state is null)
        {
            return context.Fail(
                ExitCodes.ConflictsOrFailed,
                DawmergeErrorCodes.StateNotFound,
                $"Merge state '{idText}' was not found under '{store.StateDirectory}'.");
        }

        if (context.Json)
        {
            var data = new JsonObject { ["state"] = StateNode(state) };
            JsonOutput.WriteEnvelope(context.Stdout, data, ExitCodes.Success);
            return ExitCodes.Success;
        }

        var output = context.CreateTextOutput();
        var pairs = new List<KeyValuePair<string, string>>
        {
            new("state", state.Id.Value),
            new("project", state.ProjectPath),
            new("format", state.FormatId),
            new("status", state.Status.ToString()),
            new("created", state.CreatedAtUtc.ToString("O", CultureInfo.InvariantCulture)),
            new("applied", state.Applied ? "true" : "false"),
            new("vcs", state.Vcs),
            new("vcs-file", state.VcsFile ?? "-"),
            new("tool-version", state.ToolVersion),
            new("conflicts", state.Conflicts.Count.ToString(CultureInfo.InvariantCulture)),
            new("auto-resolutions", state.AutoResolutions.Count.ToString(CultureInfo.InvariantCulture)),
            new("verification", state.Verification?.Verdict.ToString() ?? "-"),
        };
        if (state.ErrorCode is not null)
        {
            pairs.Add(new KeyValuePair<string, string>("error", state.ErrorCode + " - " + state.ErrorMessage));
        }

        output.WriteKeyValues(pairs);
        if (state.Conflicts.Count > 0)
        {
            var rows = new List<IReadOnlyList<string>>(state.Conflicts.Count);
            foreach (var conflict in state.Conflicts)
            {
                rows.Add(
                [
                    conflict.Id,
                    conflict.Kind,
                    conflict.Entity.ToString(),
                    conflict.Field ?? "-",
                    conflict.ResolutionOptionId ?? "-",
                ]);
            }

            output.WriteTable(["ID", "KIND", "ENTITY", "FIELD", "RESOLVED"], rows);
        }

        foreach (var warning in state.Warnings)
        {
            output.WriteLine("warning: " + warning);
        }

        return ExitCodes.Success;
    }
    private static int Prune(CommandContext context, MergeStateStore store)
    {
        var olderThan = ParseOlderThan(context.Args.Value("--older-than"));
        var appliedOnly = context.Args.Has("--applied-only");
        var dryRun = context.Args.Has("--dry-run");
        var now = DateTimeOffset.UtcNow;
        var cutoff = olderThan is { } span ? now - span : (DateTimeOffset?)null;
        var states = store.List();
        var selected = new List<(MergeState State, long Bytes)>();
        foreach (var state in states)
        {
            if (cutoff is { } threshold && state.CreatedAtUtc >= threshold)
            {
                continue;
            }

            if (appliedOnly && !state.Applied)
            {
                continue;
            }

            selected.Add((state, DirectorySize(store.StateDirectoryFor(state.Id))));
        }

        long freedBytes = 0;
        try
        {
            foreach (var item in selected)
            {
                freedBytes += item.Bytes;
                if (!dryRun)
                {
                    store.Delete(item.State.Id);
                }
            }
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or NotSupportedException)
        {
            return context.Fail(ExitCodes.ConflictsOrFailed, DawmergeErrorCodes.Io, exception.Message);
        }

        var olderThanText = context.Args.Value("--older-than") ?? "all";
        if (context.Json)
        {
            var pruned = new JsonArray();
            foreach (var item in selected)
            {
                pruned.Add(new JsonObject
                {
                    ["id"] = item.State.Id.Value,
                    ["createdAtUtc"] = item.State.CreatedAtUtc.ToString("O", CultureInfo.InvariantCulture),
                    ["applied"] = item.State.Applied,
                    ["bytes"] = item.Bytes,
                });
            }

            var data = new JsonObject
            {
                ["stateDirectory"] = store.StateDirectory,
                ["dryRun"] = dryRun,
                ["olderThan"] = olderThanText,
                ["appliedOnly"] = appliedOnly,
                ["pruned"] = pruned,
                ["freedBytes"] = freedBytes,
            };
            JsonOutput.WriteEnvelope(context.Stdout, data, ExitCodes.Success);
        }
        else
        {
            var output = context.CreateTextOutput();
            output.WriteKeyValues(
            [
                new KeyValuePair<string, string>("state-directory", store.StateDirectory),
                new KeyValuePair<string, string>("mode", dryRun ? "dry-run" : "delete"),
                new KeyValuePair<string, string>("older-than", olderThanText),
                new KeyValuePair<string, string>("applied-only", appliedOnly ? "true" : "false"),
                new KeyValuePair<string, string>("pruned", selected.Count.ToString(CultureInfo.InvariantCulture)),
                new KeyValuePair<string, string>("freed-bytes", freedBytes.ToString(CultureInfo.InvariantCulture)),
            ]);
            foreach (var item in selected)
            {
                output.WriteLine(
                    (dryRun ? "would-prune " : "pruned ")
                    + item.State.Id.Value
                    + " "
                    + item.Bytes.ToString(CultureInfo.InvariantCulture));
            }
        }

        return ExitCodes.Success;
    }
    private static JsonObject StateSummaryNode(MergeStateStore store, MergeState state)
    {
        var reportPath = Path.Combine(store.StateDirectoryFor(state.Id), "report.html");
        return new JsonObject
        {
            ["id"] = state.Id.Value,
            ["projectPath"] = state.ProjectPath,
            ["formatId"] = state.FormatId,
            ["status"] = state.Status.ToString(),
            ["createdAtUtc"] = state.CreatedAtUtc.ToString("O", CultureInfo.InvariantCulture),
            ["applied"] = state.Applied,
            ["conflicts"] = state.Conflicts.Count,
            ["autoResolutions"] = state.AutoResolutions.Count,
            ["vcs"] = state.Vcs,
            ["vcsFile"] = state.VcsFile,
            ["verification"] = state.Verification?.Verdict.ToString(),
            ["storedBytes"] = DirectorySize(store.StateDirectoryFor(state.Id)),
            ["reportPath"] = File.Exists(reportPath) ? reportPath : null,
        };
    }

    private static JsonObject StateNode(MergeState state)
    {
        var conflicts = new JsonArray();
        foreach (var conflict in state.Conflicts)
        {
            conflicts.Add(new JsonObject
            {
                ["id"] = conflict.Id,
                ["kind"] = conflict.Kind,
                ["entity"] = conflict.Entity.ToString(),
                ["field"] = conflict.Field,
                ["resolutionOptionId"] = conflict.ResolutionOptionId,
                ["resolutionAction"] = conflict.ResolutionAction,
            });
        }

        var autoResolutions = new JsonArray();
        foreach (var auto in state.AutoResolutions)
        {
            autoResolutions.Add(new JsonObject
            {
                ["ruleId"] = auto.RuleId,
                ["entity"] = auto.Entity.ToString(),
                ["field"] = auto.Field,
                ["chosenSource"] = auto.ChosenSource,
                ["detail"] = auto.Detail,
                ["origin"] = auto.Origin.ToString(),
                ["evidenceRefs"] = StringArray(auto.EvidenceRefs),
            });
        }

        var verification = state.Verification is null
            ? null
            : new JsonObject
            {
                ["verdict"] = state.Verification.Verdict.ToString(),
                ["maxDifferenceDb"] = state.Verification.MaxDifferenceDb is { } difference
                    ? JsonValue.Create(difference)
                    : null,
                ["notes"] = state.Verification.Notes,
            };
        return new JsonObject
        {
            ["id"] = state.Id.Value,
            ["projectPath"] = state.ProjectPath,
            ["formatId"] = state.FormatId,
            ["status"] = state.Status.ToString(),
            ["createdAtUtc"] = state.CreatedAtUtc.ToString("O", CultureInfo.InvariantCulture),
            ["applied"] = state.Applied,
            ["vcs"] = state.Vcs,
            ["vcsFile"] = state.VcsFile,
            ["toolVersion"] = state.ToolVersion,
            ["errorCode"] = state.ErrorCode,
            ["errorMessage"] = state.ErrorMessage,
            ["verification"] = verification,
            ["conflicts"] = conflicts,
            ["autoResolutions"] = autoResolutions,
            ["warnings"] = StringArray(state.Warnings),
        };
    }

    private static JsonArray StringArray(IReadOnlyList<string> values)
    {
        var array = new JsonArray();
        foreach (var value in values)
        {
            array.Add(value);
        }

        return array;
    }

    private static TimeSpan? ParseOlderThan(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var trimmed = text.Trim();
        if (trimmed.Length < 2)
        {
            throw new CliUsageException(
                $"Invalid --older-than '{text}'. Expected <number>[s|m|h|d], for example 30d.");
        }

        var unit = trimmed[^1];
        var digits = trimmed[..^1];
        if (!long.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out var amount) || amount < 0)
        {
            throw new CliUsageException(
                $"Invalid --older-than '{text}'. Expected <number>[s|m|h|d], for example 30d.");
        }

        return unit switch
        {
            's' => TimeSpan.FromSeconds(amount),
            'm' => TimeSpan.FromMinutes(amount),
            'h' => TimeSpan.FromHours(amount),
            'd' => TimeSpan.FromDays(amount),
            _ => throw new CliUsageException(
                $"Invalid --older-than '{text}'. Expected <number>[s|m|h|d], for example 30d."),
        };
    }

    private static long DirectorySize(string directory)
    {
        if (!Directory.Exists(directory))
        {
            return 0;
        }

        long total = 0;
        try
        {
            foreach (var file in Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories))
            {
                total += new FileInfo(file).Length;
            }
        }
        catch (IOException)
        {
            return total;
        }
        catch (UnauthorizedAccessException)
        {
            return total;
        }

        return total;
    }
}
