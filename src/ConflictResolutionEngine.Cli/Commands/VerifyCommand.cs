using System.Globalization;
using System.Text.Json.Nodes;
using ConflictResolutionEngine.Cli.Output;
using ConflictResolutionEngine.Core.Config;
using ConflictResolutionEngine.Core.State;
using ConflictResolutionEngine.Engine;
using ConflictResolutionEngine.PluginState.Clap;

namespace ConflictResolutionEngine.Cli.Commands;

/// <summary>
/// <c>dawmerge verify [--state &lt;id&gt; | --latest | --path &lt;rel&gt;] [--json] [--strict] [--report]</c>:
/// re-runs the single merge path for a stored state, verifies the emitted result acoustically
/// (stems, preview renders, opt-in CLAP renders, post-bounce and collateral checks), regenerates the
/// snippets and the HTML report with the acoustic section, stores the verdict on the state and
/// prints the per-scope table. <c>--strict</c> turns a <c>Failed</c> verdict into exit code 1.
/// </summary>
public static class VerifyCommand
{
    public static CommandSpec Spec { get; } = new(
        "verify",
        "Verify a merge state acoustically and print the verdict per scope.",
        "usage: dawmerge verify [--state <id> | --latest | --path <rel>] [--json] [--strict] [--report]",
        [
            new OptionSpec("--state", TakesValue: true, Help: "merge state id"),
            new OptionSpec("--latest", TakesValue: false, Help: "select the most recent merge state"),
            new OptionSpec("--path", TakesValue: true, Help: "select the latest state for a project path"),
            new OptionSpec("--strict", TakesValue: false, Help: "exit 1 when the verdict is Failed"),
            new OptionSpec("--report", TakesValue: false, Help: "print the report path"),
        ],
        HandleAsync);

    private static Task<int> HandleAsync(CommandContext context, CancellationToken cancellationToken)
    {
        var args = context.Args;
        var config = AudioCliSupport.LoadConfig(context);
        var stateDirectory = AudioCliSupport.ResolveStateDirectory(context);
        var store = new MergeStateStore(stateDirectory);
        var resolver = new ResolverService(context.RepoRoot, stateDirectory, MergeOrchestrator.CreateDefault());
        StateId stateId;
        MergeState state;
        try
        {
            stateId = resolver.ResolveStateId(args.Value("--state"), args.Has("--latest"), args.Value("--path"));
            state = store.Load(stateId);
        }
        catch (Exception exception) when (AudioCliSupport.IsDomainException(exception))
        {
            return Task.FromResult(context.Fail(ExitCodes.ConflictsOrFailed, "state-not-found", exception.Message));
        }

        AcousticVerificationSummary summary;
        try
        {
            var inputs = store.ReadInputs(stateId);
            var run = RunMerge(state, inputs, config, cancellationToken);
            var service = new VerificationService(context.RepoRoot, stateDirectory, probeClient: CreateProbeClient(config));
            summary = service.Verify(
                new VerifyRequest(
                    stateId,
                    state,
                    run.Result,
                    inputs.Base,
                    inputs.Ours,
                    inputs.Theirs,
                    run.MergedBytes,
                    state.ProjectPath,
                    config,
                    Stems: null,
                    SaveState: true,
                    WriteReport: true,
                    NowUtc: state.CreatedAtUtc),
                cancellationToken);
        }
        catch (Exception exception) when (AudioCliSupport.IsDomainException(exception))
        {
            return Task.FromResult(context.Fail(ExitCodes.ConflictsOrFailed, "verify-failed", exception.Message));
        }

        var exitCode = args.Has("--strict") && summary.Verdict == VerificationVerdict.Failed
            ? ExitCodes.ConflictsOrFailed
            : ExitCodes.Success;
        Output(context, state.Id, summary, exitCode, args.Has("--report"));
        return Task.FromResult(exitCode);
    }

    /// <summary>Re-runs the single merge path with the stored decisions, without touching the state.</summary>
    private static MergeRunResult RunMerge(
        MergeState state,
        MergeStateInputs inputs,
        DawmergeConfig config,
        CancellationToken cancellationToken)
    {
        var orchestrator = MergeOrchestrator.CreateDefault(PluginStateMergeService.CreateWithProbe(config.PluginProbe));
        var request = new MergeRunRequest(
            state.ProjectPath,
            inputs.Base,
            inputs.Ours,
            inputs.Theirs,
            config,
            state.Decisions,
            state.Applied ? MergeRunMode.Apply : MergeRunMode.Cli,
            StateDirectory: null,
            Vcs: state.Vcs,
            VcsFile: state.VcsFile,
            AllowPluginProbe: config.Driver.AllowPluginProbe,
            RunVerification: false,
            Actor: "verify",
            NowUtc: state.CreatedAtUtc);
        return orchestrator.Run(request, cancellationToken);
    }

    private static ProcessClapProbeClient? CreateProbeClient(DawmergeConfig config)
    {
        return config.Audio.PluginRender && config.PluginProbe.Mode == PluginProbeMode.Allowlist
            ? new ProcessClapProbeClient()
            : null;
    }

    private static void Output(
        CommandContext context,
        StateId stateId,
        AcousticVerificationSummary summary,
        int exitCode,
        bool showReport)
    {
        if (context.Json)
        {
            var scopes = new JsonArray();
            foreach (var scope in summary.Scopes)
            {
                scopes.Add(new JsonObject
                {
                    ["scopeId"] = scope.Scope.ScopeId,
                    ["conflictId"] = scope.Scope.ConflictId,
                    ["kind"] = scope.Scope.Kind.ToString(),
                    ["track"] = scope.Scope.TrackLabel,
                    ["startSeconds"] = scope.Scope.StartSeconds,
                    ["endSeconds"] = scope.Scope.EndSeconds,
                    ["source"] = scope.Source,
                    ["trusted"] = scope.Trusted,
                    ["classification"] = scope.Classification.ToString(),
                    ["expected"] = scope.ExpectedSource,
                    ["findings"] = StringArray(scope.Findings),
                });
            }

            var findings = new JsonArray();
            foreach (var finding in summary.Findings)
            {
                findings.Add(new JsonObject
                {
                    ["code"] = finding.Code,
                    ["message"] = finding.Message,
                    ["severity"] = finding.Severity.ToString(),
                    ["scopeId"] = finding.ScopeId,
                    ["side"] = finding.Side,
                });
            }

            var data = new JsonObject
            {
                ["stateId"] = stateId.Value,
                ["verdict"] = summary.Verdict.ToString(),
                ["maxDifferenceDb"] = summary.MaxDifferenceDb is { } difference ? JsonValue.Create(difference) : null,
                ["reportPath"] = summary.ReportPath,
                ["scopes"] = scopes,
                ["findings"] = findings,
            };
            JsonOutput.WriteEnvelope(context.Stdout, data, exitCode);
            return;
        }

        var output = context.CreateTextOutput();
        output.WriteKeyValues(
        [
            new KeyValuePair<string, string>("state", stateId.Value),
            new KeyValuePair<string, string>("verdict", summary.Verdict.ToString()),
            new KeyValuePair<string, string>("scopes", summary.Scopes.Count.ToString(CultureInfo.InvariantCulture)),
            new KeyValuePair<string, string>(
                "max-difference-db",
                summary.MaxDifferenceDb?.ToString("0.0", CultureInfo.InvariantCulture) ?? "-"),
        ]);
        if (summary.Scopes.Count > 0)
        {
            var rows = new List<IReadOnlyList<string>>(summary.Scopes.Count);
            foreach (var scope in summary.Scopes)
            {
                rows.Add(
                [
                    scope.Scope.ScopeId,
                    scope.Scope.Kind.ToString(),
                    scope.Scope.TrackLabel,
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"{scope.Scope.StartSeconds:0.##}-{scope.Scope.EndSeconds:0.##}s"),
                    scope.Source ?? "-",
                    scope.Classification.ToString(),
                    scope.Findings.Count == 0 ? "-" : string.Join(",", scope.Findings),
                ]);
            }

            output.WriteTable(["SCOPE", "KIND", "TRACK", "WINDOW", "SOURCE", "DELTA", "FINDINGS"], rows);
        }

        foreach (var finding in summary.Findings)
        {
            output.WriteLine($"{finding.Severity.ToString().ToLowerInvariant()}: {finding.Code} - {finding.Message}");
        }

        if (showReport || summary.ReportPath is not null)
        {
            output.WriteLine("report: " + (summary.ReportPath ?? "(none)"));
        }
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
}