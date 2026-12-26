using System.Globalization;
using System.Text.Json.Nodes;
using ConflictResolutionEngine.Cli.Output;
using ConflictResolutionEngine.Core.Config;
using ConflictResolutionEngine.Core.State;
using ConflictResolutionEngine.Engine;
using ConflictResolutionEngine.Vcs.Git;
using ConflictResolutionEngine.Vcs.Perforce;

namespace ConflictResolutionEngine.Cli.Commands;

/// <summary>
/// <c>dawmerge resolve</c>: lists conflicts for a stored merge state, records decisions
/// (<c>--choose</c>, <c>--choose-all</c>, <c>--accept-auto</c>) and applies them with
/// <c>--apply</c>.
/// </summary>
public static class ResolveCommand
{
    public static CommandSpec Spec { get; } = new(
        "resolve",
        "Review and apply conflict decisions for a stored merge state.",
        "usage: dawmerge resolve [--state <id> | --latest | --path <rel>] [--list] [--choose <cid>=<opt>]... [--choose-all <ours|theirs>] [--accept-auto] [--apply]",
        [
            new OptionSpec("--state", TakesValue: true, Help: "merge state id"),
            new OptionSpec("--latest", TakesValue: false, Help: "select the most recent merge state"),
            new OptionSpec("--path", TakesValue: true, Help: "select the latest state for a project path"),
            new OptionSpec("--list", TakesValue: false, Help: "list conflicts, options and decisions"),
            new OptionSpec("--choose", TakesValue: true, Repeatable: true, Help: "record a decision as <conflictId>=<optionId>"),
            new OptionSpec("--choose-all", TakesValue: true, Help: "choose ours or theirs for every conflict where the option exists"),
            new OptionSpec("--accept-auto", TakesValue: false, Help: "record audit decisions for auto-resolutions"),
            new OptionSpec("--apply", TakesValue: false, Help: "re-run the merge with recorded decisions and write the final file"),
            new OptionSpec("--p4-accept", TakesValue: false, Help: "apply: after writing a Perforce state's final file, run p4 resolve -ay"),
            new OptionSpec("--actor", TakesValue: true, Help: "actor name recorded with decisions"),
            new OptionSpec("--report", TakesValue: false, Help: "show the report path for the state"),
            new OptionSpec("--open", TakesValue: false, Help: "print the report path to open in a browser"),
        ],
        HandleAsync);

    private static Task<int> HandleAsync(CommandContext context, CancellationToken cancellationToken)
    {
        var args = context.Args;
        var stateIdText = args.Value("--state");
        var latest = args.Has("--latest");
        var projectPath = args.Value("--path");
        var actor = args.Value("--actor") ?? DefaultActor();
        string? configStateDirectory;
        try
        {
            configStateDirectory = ConfigLoader
                .Load(context.RepoRoot, [], ConfigLoader.ProcessEnvironment())
                .StateDirectory;
        }
        catch (ConfigException exception)
        {
            throw new CliUsageException(exception.Message);
        }

        var stateDirectory = StateLocationResolver.Resolve(
            context.RepoRoot,
            context.Globals.StateDirectory ?? configStateDirectory,
            GitProcess.TryGetAbsoluteGitDir);
        var config = AudioCliSupport.LoadConfig(context);
        var orchestrator = MergeOrchestrator.CreateDefault(
            PluginStateMergeService.CreateWithProbe(config.PluginProbe),
            config.Driver.RunVerification ? new VerificationService(context.RepoRoot, stateDirectory) : null);
        var service = new ResolverService(context.RepoRoot, stateDirectory, orchestrator);
        StateId stateId;
        try
        {
            stateId = service.ResolveStateId(stateIdText, latest, projectPath);
        }
        catch (Exception exception) when (exception is FileNotFoundException
            or InvalidOperationException
            or ArgumentException)
        {
            return Task.FromResult(context.Fail(ExitCodes.ConflictsOrFailed, "state-not-found", exception.Message));
        }

        try
        {
            foreach (var selection in args.Values("--choose"))
            {
                var equals = selection.IndexOf('=', StringComparison.Ordinal);
                if (equals <= 0 || equals == selection.Length - 1)
                {
                    throw new CliUsageException("--choose expects <conflictId>=<optionId>.");
                }

                service.Choose(stateId, selection[..equals], selection[(equals + 1)..], actor);
            }

            var chooseAll = args.Value("--choose-all");
            if (chooseAll is not null)
            {
                if (!string.Equals(chooseAll, "ours", StringComparison.Ordinal)
                    && !string.Equals(chooseAll, "theirs", StringComparison.Ordinal))
                {
                    throw new CliUsageException("--choose-all expects 'ours' or 'theirs'.");
                }

                service.ChooseAll(stateId, chooseAll, actor);
            }

            if (args.Has("--accept-auto"))
            {
                service.AcceptAuto(stateId, actor);
            }

            if (args.Has("--apply"))
            {
                var p4Accept = args.Has("--p4-accept");
                if (p4Accept && !string.Equals(service.Store.Load(stateId).Vcs, VcsKinds.Perforce, StringComparison.Ordinal))
                {
                    throw new CliUsageException("--p4-accept requires a Perforce merge state.");
                }

                IP4ResolveAcceptHook? p4Hook = null;
                if (p4Accept && config.Perforce.AcceptYoursAfterApply)
                {
                    p4Hook = new PerforceResolveAcceptHook(new PerforceClient(config.Perforce));
                }

                var apply = service.Apply(stateId, actor, p4Accept, p4Hook);
                var exitCode = apply.Applied && apply.Verdict != VerificationVerdict.Failed
                    ? ExitCodes.Success
                    : ExitCodes.ConflictsOrFailed;
                OutputApply(context, apply, exitCode);
                return Task.FromResult(exitCode);
            }

            var model = service.List(stateId);
            OutputList(context, model, args.Has("--report") || args.Has("--open"), args.Has("--open"));
            return Task.FromResult(ExitCodes.Success);
        }
        catch (CliUsageException)
        {
            throw;
        }
        catch (FileNotFoundException exception)
        {
            return Task.FromResult(context.Fail(ExitCodes.ConflictsOrFailed, "inputs-missing", exception.Message));
        }
        catch (InvalidOperationException exception)
        {
            return Task.FromResult(context.Fail(ExitCodes.ConflictsOrFailed, "resolve-failed", exception.Message));
        }
        catch (IOException exception)
        {
            return Task.FromResult(context.Fail(ExitCodes.ConflictsOrFailed, "io-error", exception.Message));
        }
        catch (UnauthorizedAccessException exception)
        {
            return Task.FromResult(context.Fail(ExitCodes.ConflictsOrFailed, "io-error", exception.Message));
        }
    }

    private static void OutputList(CommandContext context, ResolveListModel model, bool showReport, bool openReport)
    {
        var state = model.State;
        if (context.Json)
        {
            var conflictsArray = new JsonArray();
            foreach (var conflict in model.Conflicts)
            {
                var optionsArray = new JsonArray();
                foreach (var option in conflict.Options)
                {
                    optionsArray.Add(new JsonObject
                    {
                        ["id"] = option.Id,
                        ["label"] = option.Label,
                        ["action"] = option.Action,
                        ["donor"] = option.Donor is { } donor ? donor.ToString() : null,
                    });
                }

                conflictsArray.Add(new JsonObject
                {
                    ["id"] = conflict.Id,
                    ["kind"] = conflict.Kind,
                    ["entity"] = conflict.Entity.ToString(),
                    ["field"] = conflict.Field,
                    ["entityKey"] = conflict.EntityKey,
                    ["explanation"] = conflict.Explanation,
                    ["options"] = optionsArray,
                    ["resolvedOptionId"] = conflict.ResolvedOptionId,
                    ["resolvedAction"] = conflict.ResolvedAction,
                    ["resolved"] = conflict.IsResolved,
                });
            }

            var undecidedArray = new JsonArray();
            foreach (var id in model.UndecidedConflictIds)
            {
                undecidedArray.Add(id);
            }

            var autoArray = new JsonArray();
            foreach (var auto in model.AutoResolutions)
            {
                autoArray.Add(new JsonObject
                {
                    ["ruleId"] = auto.RuleId,
                    ["entity"] = auto.Entity.ToString(),
                    ["field"] = auto.Field,
                    ["source"] = auto.ChosenSource,
                    ["detail"] = auto.Detail,
                });
            }

            var data = new JsonObject
            {
                ["stateId"] = state.Id.Value,
                ["projectPath"] = state.ProjectPath,
                ["formatId"] = state.FormatId,
                ["status"] = state.Status.ToString(),
                ["vcs"] = state.Vcs,
                ["vcsFile"] = state.VcsFile,
                ["applied"] = state.Applied,
                ["conflicts"] = conflictsArray,
                ["undecidedConflictIds"] = undecidedArray,
                ["autoResolutions"] = autoArray,
                ["verification"] = VerificationNode(model.Verification),
                ["reportPath"] = model.ReportPath,
            };
            JsonOutput.WriteEnvelope(context.Stdout, data, ExitCodes.Success);
        }
        else
        {
            var output = context.CreateTextOutput();
            output.WriteKeyValues(
            [
                new KeyValuePair<string, string>("state", state.Id.Value),
                new KeyValuePair<string, string>("project", state.ProjectPath),
                new KeyValuePair<string, string>("format", state.FormatId),
                new KeyValuePair<string, string>("status", state.Status.ToString()),
                new KeyValuePair<string, string>("vcs", state.Vcs),
                new KeyValuePair<string, string>("vcs-file", state.VcsFile ?? "-"),
                new KeyValuePair<string, string>("applied", state.Applied ? "true" : "false"),
                new KeyValuePair<string, string>("conflicts", model.Conflicts.Count.ToString(CultureInfo.InvariantCulture)),
                new KeyValuePair<string, string>("undecided", model.UndecidedConflictIds.Count.ToString(CultureInfo.InvariantCulture)),
                new KeyValuePair<string, string>("auto-resolutions", model.AutoResolutions.Count.ToString(CultureInfo.InvariantCulture)),
                new KeyValuePair<string, string>("report", model.ReportPath ?? "(none)"),
            ]);
            if (model.Verification is { } verification)
            {
                output.WriteKeyValues(
                [
                    new KeyValuePair<string, string>("verification", verification.Verdict.ToString()),
                ]);
            }

            if (model.Conflicts.Count > 0)
            {
                var rows = new List<IReadOnlyList<string>>(model.Conflicts.Count);
                foreach (var conflict in model.Conflicts)
                {
                    rows.Add(
                    [
                        conflict.Id,
                        conflict.Kind,
                        conflict.EntityKey,
                        conflict.Field ?? "-",
                        string.Join(",", conflict.Options.Select(static option => option.Id)),
                        conflict.ResolvedOptionId ?? "-",
                    ]);
                }

                output.WriteTable(["ID", "KIND", "PATH", "FIELD", "OPTIONS", "RESOLVED"], rows);
            }

            if (model.UndecidedConflictIds.Count > 0)
            {
                output.WriteLine("next: dawmerge resolve --state " + state.Id.Value + " --choose <id>=<option> --apply");
            }
        }

        if (showReport || openReport)
        {
            if (model.ReportPath is null)
            {
                context.Stderr.WriteLine($"dawmerge: no report available for state {state.Id.Value}.");
            }
            else if (openReport)
            {
                context.Stdout.WriteLine("open " + model.ReportPath + " in a browser.");
            }
        }
    }

    private static void OutputApply(CommandContext context, ResolveApplyResult apply, int exitCode)
    {
        foreach (var warning in apply.Warnings)
        {
            context.Stderr.WriteLine("warning: " + warning);
        }

        var errorMessage = apply.Applied ? null : BuildApplyErrorMessage(apply);
        var errorCode = apply.Applied ? null : apply.ErrorCode ?? "undecided-conflicts";
        if (context.Json)
        {
            var undecided = new JsonArray();
            foreach (var id in apply.UndecidedConflictIds)
            {
                undecided.Add(id);
            }

            var data = new JsonObject
            {
                ["stateId"] = apply.StateId.Value,
                ["applied"] = apply.Applied,
                ["path"] = apply.TargetPath,
                ["finalMergedHash"] = apply.FinalMergedHash?.ToString(),
                ["verdict"] = apply.Verdict?.ToString(),
                ["next"] = apply.NextCommand,
                ["undecidedConflictIds"] = undecided,
            };
            var error = errorCode is null || errorMessage is null
                ? null
                : JsonOutput.Error(errorCode, errorMessage);
            JsonOutput.WriteEnvelope(context.Stdout, data, exitCode, apply.Warnings, error);
        }
        else
        {
            var output = context.CreateTextOutput();
            output.WriteKeyValues(
            [
                new KeyValuePair<string, string>("status", apply.Applied ? "Applied" : "NotApplied"),
                new KeyValuePair<string, string>("state", apply.StateId.Value),
                new KeyValuePair<string, string>("path", apply.TargetPath ?? "-"),
                new KeyValuePair<string, string>("final-merged", apply.FinalMergedHash?.ToString() ?? "-"),
                new KeyValuePair<string, string>("verdict", apply.Verdict?.ToString() ?? "-"),
            ]);
            if (apply.NextCommand is not null)
            {
                output.WriteLine("next: " + apply.NextCommand);
            }

            if (apply.UndecidedConflictIds.Count > 0)
            {
                output.WriteLine("undecided: " + string.Join(", ", apply.UndecidedConflictIds));
            }

            if (errorCode is not null && errorMessage is not null)
            {
                output.WriteLine("error: " + errorCode + " - " + errorMessage);
            }
        }
    }

    private static string BuildApplyErrorMessage(ResolveApplyResult apply)
    {
        if (apply.UndecidedConflictIds.Count > 0)
        {
            return "Undecided conflicts: " + string.Join(", ", apply.UndecidedConflictIds);
        }

        if (!string.IsNullOrEmpty(apply.ErrorMessage))
        {
            return apply.ErrorMessage;
        }

        return apply.ExitKind?.ToString() ?? "resolve apply did not complete.";
    }

    private static JsonObject? VerificationNode(VerificationSummary? summary)
    {
        if (summary is null)
        {
            return null;
        }

        return new JsonObject
        {
            ["verdict"] = summary.Verdict.ToString(),
            ["maxDifferenceDb"] = summary.MaxDifferenceDb is { } difference ? JsonValue.Create(difference) : null,
            ["notes"] = summary.Notes,
        };
    }

    private static string DefaultActor()
    {
        foreach (var variable in new[] { "USERNAME", "USER" })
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