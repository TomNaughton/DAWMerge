using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using ConflictResolutionEngine.Cli.Output;
using ConflictResolutionEngine.Core.Config;
using ConflictResolutionEngine.Core.Model;
using ConflictResolutionEngine.Core.State;
using ConflictResolutionEngine.Engine;
using ConflictResolutionEngine.Native.Io;
using ConflictResolutionEngine.Vcs.Git;

namespace ConflictResolutionEngine.Cli.Commands;

/// <summary>
/// <c>dawmerge merge</c>: runs <see cref="MergeOrchestrator"/> over base/ours/theirs files, writes
/// the merged project to <c>--out</c> and reports status, auto-resolutions, conflicts and state.
/// </summary>
public static class MergeCommand
{
    public const int ExitSuccess = ExitCodes.Success;
    public const int ExitConflicts = ExitCodes.ConflictsOrFailed;
    public const int ExitUsage = ExitCodes.UsageError;
    public const int ExitUnsupportedOrCorrupt = ExitCodes.UnsupportedOrCorrupt;

    public static CommandSpec Spec { get; } = new(
        "merge",
        "Three-way merge of native DAW project files.",
        "usage: dawmerge merge --base <file> --ours <file> --theirs <file> --out <file> [options]",
        [
            new OptionSpec("--base", TakesValue: true, Required: true, Help: "base revision file"),
            new OptionSpec("--ours", TakesValue: true, Required: true, Help: "ours revision file"),
            new OptionSpec("--theirs", TakesValue: true, Required: true, Help: "theirs revision file"),
            new OptionSpec("--out", TakesValue: true, Required: true, Help: "path to write the merged project"),
            new OptionSpec("--name", TakesValue: true, Help: "repository-relative project path"),
            new OptionSpec("--decisions", TakesValue: true, Help: "JSON file with conflict decisions"),
            new OptionSpec("--no-state", TakesValue: false, Help: "do not write merge state"),
            new OptionSpec("--allow-plugin-probe", TakesValue: false, Help: "allow CLAP plugin probing"),
        ],
        HandleAsync);

    /// <summary>Legacy in-process entry point kept for existing tests; routes through <see cref="CliHost"/>.</summary>
    public static int Run(string[] args, TextWriter stdout, TextWriter stderr)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(stdout);
        ArgumentNullException.ThrowIfNull(stderr);
        var tokens = new string[args.Length + 1];
        tokens[0] = "merge";
        Array.Copy(args, 0, tokens, 1, args.Length);
        var host = new CliHost(stdout, stderr);
        return host.RunAsync(tokens, CancellationToken.None).GetAwaiter().GetResult();
    }

    private static Task<int> HandleAsync(CommandContext context, CancellationToken cancellationToken)
    {
        var args = context.Args;
        var basePath = args.RequireValue("--base");
        var oursPath = args.RequireValue("--ours");
        var theirsPath = args.RequireValue("--theirs");
        var outPath = args.RequireValue("--out");
        var name = args.Value("--name");
        var decisionsPath = args.Value("--decisions");
        var noState = args.Has("--no-state");
        var allowPluginProbe = args.Has("--allow-plugin-probe");

        byte[] baseBytes;
        byte[] oursBytes;
        byte[] theirsBytes;
        IReadOnlyList<DecisionRecord> decisions;
        DawmergeConfig config;
        IReadOnlyList<string> configWarnings;
        string stateDirectory;
        try
        {
            baseBytes = File.ReadAllBytes(basePath);
            oursBytes = File.ReadAllBytes(oursPath);
            theirsBytes = File.ReadAllBytes(theirsPath);
            decisions = decisionsPath is null ? [] : ReadDecisions(decisionsPath);
            var loaded = ConfigLoader.Load(context.RepoRoot, [], ConfigLoader.ProcessEnvironment());
            config = loaded.Config;
            configWarnings = loaded.Warnings;
            stateDirectory = StateLocationResolver.Resolve(
                context.RepoRoot,
                context.Globals.StateDirectory ?? loaded.StateDirectory,
                GitProcess.TryGetAbsoluteGitDir);
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or JsonException
            or ConfigException
            or FormatException
            or ArgumentException)
        {
            throw new CliUsageException(exception.Message);
        }

        var projectPath = name ?? Path.GetFileName(oursPath);
        var pluginHook = PluginStateMergeService.CreateWithProbe(config.PluginProbe);
        var request = new MergeRunRequest(
            projectPath,
            baseBytes,
            oursBytes,
            theirsBytes,
            config,
            decisions,
            MergeRunMode.Cli,
            noState ? null : stateDirectory,
            VcsKinds.None,
            null,
            allowPluginProbe,
            RunVerification: false,
            Actor: "cli");
        var result = new MergeOrchestrator(pluginHook: pluginHook).Run(request, cancellationToken);
        try
        {
            var outDirectory = Path.GetDirectoryName(Path.GetFullPath(outPath));
            if (!string.IsNullOrEmpty(outDirectory))
            {
                Directory.CreateDirectory(outDirectory);
            }

            AtomicFile.WriteAllBytes(outPath, result.MergedBytes);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw new CliUsageException(exception.Message);
        }

        var warnings = new List<string>(configWarnings);
        warnings.AddRange(result.Warnings);
        var exitCode = result.ExitKind switch
        {
            MergeExitKind.Clean => ExitCodes.Success,
            MergeExitKind.Conflicted => ExitCodes.ConflictsOrFailed,
            MergeExitKind.SelfCheckFailed => ExitCodes.ConflictsOrFailed,
            MergeExitKind.Unsupported => ExitCodes.UnsupportedOrCorrupt,
            MergeExitKind.Corrupt => ExitCodes.UnsupportedOrCorrupt,
            _ => ExitCodes.ConflictsOrFailed,
        };
        foreach (var warning in warnings)
        {
            context.Stderr.WriteLine("warning: " + warning);
        }

        if (result.ErrorCode is not null)
        {
            context.Stderr.WriteLine("dawmerge: " + result.ErrorCode + " - " + result.ErrorMessage);
        }

        if (context.Json)
        {
            WriteJson(context, result, exitCode, warnings);
        }
        else
        {
            WriteText(context, result);
        }

        return Task.FromResult(exitCode);
    }

    private static void WriteText(CommandContext context, MergeRunResult result)
    {
        var output = context.CreateTextOutput();
        var pairs = new List<KeyValuePair<string, string>>
        {
            new("status", StatusText(result)),
            new("self-check", result.SelfCheckPassed ? "passed" : "failed"),
            new("merged", ContentHash.Of(result.MergedBytes).ToString()),
        };
        if (result.ErrorCode is not null)
        {
            pairs.Add(new("error", result.ErrorCode + " - " + result.ErrorMessage));
        }

        output.WriteKeyValues(pairs);

        var autoResolutions = result.Result?.AutoResolutions ?? [];
        output.WriteKeyValues(
        [
            new KeyValuePair<string, string>(
                "auto-resolutions",
                autoResolutions.Count.ToString(CultureInfo.InvariantCulture)),
        ]);
        if (autoResolutions.Count > 0)
        {
            var rows = new List<IReadOnlyList<string>>(autoResolutions.Count);
            foreach (var auto in autoResolutions)
            {
                rows.Add([auto.RuleId, auto.Entity.ToString(), auto.Field ?? "-", auto.ChosenSource]);
            }

            output.WriteTable(["RULE", "ENTITY", "FIELD", "SOURCE"], rows);
        }

        var conflicts = result.Result?.Conflicts ?? [];
        output.WriteKeyValues(
        [
            new KeyValuePair<string, string>(
                "conflicts",
                conflicts.Count.ToString(CultureInfo.InvariantCulture)),
        ]);
        output.WriteConflicts(conflicts);

        output.WriteKeyValues(
        [
            new KeyValuePair<string, string>(
                "state",
                result.State is null ? "(disabled)" : result.State.Id.Value),
        ]);
        output.WriteLine(result.ExitKind switch
        {
            MergeExitKind.Clean => "next: write the merged file or continue",
            MergeExitKind.Conflicted => "next: resolve conflicts with --decisions",
            _ => "next: fix the inputs and re-run",
        });
    }

    private static string StatusText(MergeRunResult result)
    {
        return result.ExitKind switch
        {
            MergeExitKind.Clean => result.Result?.Status.ToString() ?? "Clean",
            MergeExitKind.Conflicted => "Conflicted",
            MergeExitKind.SelfCheckFailed => "SelfCheckFailed",
            MergeExitKind.Unsupported => "Unsupported",
            MergeExitKind.Corrupt => "Corrupt",
            _ => result.ExitKind.ToString(),
        };
    }

    private static void WriteJson(
        CommandContext context,
        MergeRunResult result,
        int exitCode,
        IReadOnlyList<string> warnings)
    {
        var conflictsArray = new JsonArray();
        foreach (var conflict in result.Result?.Conflicts ?? [])
        {
            var optionsArray = new JsonArray();
            foreach (var option in conflict.Options)
            {
                optionsArray.Add(option.Id);
            }

            conflictsArray.Add(new JsonObject
            {
                ["id"] = conflict.Id,
                ["kind"] = conflict.Kind.ToString(),
                ["entity"] = conflict.Entity.ToString(),
                ["field"] = conflict.Field,
                ["entityKey"] = conflict.EntityKey,
                ["resolved"] = conflict.IsResolved,
                ["options"] = optionsArray,
            });
        }

        var autoArray = new JsonArray();
        foreach (var auto in result.Result?.AutoResolutions ?? [])
        {
            autoArray.Add(new JsonObject
            {
                ["ruleId"] = auto.RuleId,
                ["entity"] = auto.Entity.ToString(),
                ["field"] = auto.Field,
                ["source"] = auto.ChosenSource,
            });
        }

        var data = new JsonObject
        {
            ["status"] = StatusText(result),
            ["selfCheckPassed"] = result.SelfCheckPassed,
            ["mergedHash"] = ContentHash.Of(result.MergedBytes).ToString(),
            ["stateId"] = result.State?.Id.Value,
            ["conflicts"] = conflictsArray,
            ["autoResolutions"] = autoArray,
        };
        var error = result.ErrorCode is null
            ? null
            : new JsonObject
            {
                ["code"] = result.ErrorCode,
                ["message"] = result.ErrorMessage,
            };
        JsonOutput.WriteEnvelope(context.Stdout, data, exitCode, warnings, error);
    }

    private static List<DecisionRecord> ReadDecisions(string path)
    {
        using var document = JsonDocument.Parse(File.ReadAllText(path));
        if (document.RootElement.ValueKind != JsonValueKind.Array)
        {
            throw new FormatException("Decisions file must contain a JSON array.");
        }

        var decisions = new List<DecisionRecord>();
        var timestamp = DateTimeOffset.UtcNow;
        foreach (var element in document.RootElement.EnumerateArray())
        {
            if (element.ValueKind != JsonValueKind.Object
                || !element.TryGetProperty("conflictId", out var conflictId)
                || conflictId.ValueKind != JsonValueKind.String
                || !element.TryGetProperty("optionId", out var optionId)
                || optionId.ValueKind != JsonValueKind.String)
            {
                throw new FormatException("Each decision needs string 'conflictId' and 'optionId' properties.");
            }

            decisions.Add(new DecisionRecord(
                conflictId.GetString() ?? string.Empty,
                optionId.GetString() ?? string.Empty,
                "cli",
                timestamp,
                DecisionSource.User));
        }

        return decisions;
    }
}
