using ConflictResolutionEngine.Core.Config;
using ConflictResolutionEngine.Core.Conflicts;
using ConflictResolutionEngine.Core.Merge;
using ConflictResolutionEngine.Core.Model;
using ConflictResolutionEngine.Core.State;
using ConflictResolutionEngine.Native.Io;

namespace ConflictResolutionEngine.Engine;

/// <summary>
/// Headless review → hear → choose → apply loop over persisted merge state: lists conflicts with
/// options, records decisions (user and audit), and re-runs the single merge path with all recorded
/// decisions to write the final project file atomically.
/// </summary>
public sealed class ResolverService
{
    private readonly MergeOrchestrator? _orchestrator;

    public ResolverService(
        string repoRoot,
        string stateDirectory,
        MergeOrchestrator? orchestrator = null)
    {
        if (string.IsNullOrWhiteSpace(repoRoot))
        {
            throw new ArgumentException("Repository root must not be empty.", nameof(repoRoot));
        }

        if (string.IsNullOrWhiteSpace(stateDirectory))
        {
            throw new ArgumentException("State directory must not be empty.", nameof(stateDirectory));
        }

        RepositoryRoot = Path.GetFullPath(repoRoot);
        StateDirectory = Path.GetFullPath(stateDirectory);
        Store = new MergeStateStore(StateDirectory);
        _orchestrator = orchestrator;
    }

    public string RepositoryRoot { get; }

    public string StateDirectory { get; }

    public MergeStateStore Store { get; }

    public StateId ResolveStateId(string? stateIdText, bool latest = false, string? projectPath = null)
    {
        if (!string.IsNullOrWhiteSpace(stateIdText))
        {
            if (!StateId.TryParse(stateIdText, out var explicitId))
            {
                throw new InvalidOperationException("Invalid merge state id.");
            }

            if (!Store.TryLoad(explicitId, out _))
            {
                throw new FileNotFoundException(
                    $"Merge state '{explicitId}' was not found under '{StateDirectory}'.",
                    Store.StatePath(explicitId));
            }

            return explicitId;
        }

        if (!string.IsNullOrWhiteSpace(projectPath))
        {
            var found = Store.FindLatest(projectPath)
                ?? throw new InvalidOperationException(
                    $"No merge state found for '{projectPath}' under '{StateDirectory}'.");
            return found.Id;
        }

        _ = latest;
        var states = Store.List();
        if (states.Count == 0)
        {
            throw new InvalidOperationException($"No merge state found under '{StateDirectory}'.");
        }

        return states[0].Id;
    }

    public ResolveListModel List(StateId stateId)
    {
        return BuildListModel(stateId);
    }

    public ResolveListModel Choose(StateId stateId, string conflictId, string optionId, string actor)
    {
        ArgumentException.ThrowIfNullOrEmpty(conflictId);
        ArgumentException.ThrowIfNullOrEmpty(optionId);
        ArgumentException.ThrowIfNullOrEmpty(actor);
        return ApplySelections(stateId, [(conflictId, optionId)], actor);
    }

    public ResolveListModel ChooseAll(StateId stateId, string optionId, string actor)
    {
        if (!string.Equals(optionId, MergeConflictFactory.OptionOurs, StringComparison.Ordinal)
            && !string.Equals(optionId, MergeConflictFactory.OptionTheirs, StringComparison.Ordinal))
        {
            throw new ArgumentException("--choose-all expects 'ours' or 'theirs'.", nameof(optionId));
        }

        ArgumentException.ThrowIfNullOrEmpty(actor);
        var state = Store.Load(stateId);
        var inputs = Store.ReadInputs(stateId);
        var config = LoadConfig();
        var current = RunMerge(state, inputs, state.Decisions, config, MergeRunMode.Cli, persist: false);
        var conflicts = current.Result?.Conflicts ?? [];
        var selections = new List<(string ConflictId, string OptionId)>();
        foreach (var conflict in conflicts)
        {
            if (conflict.FindOption(optionId) is not null)
            {
                selections.Add((conflict.Id, optionId));
            }
        }

        return ApplySelections(stateId, selections, actor, conflicts);
    }

    public ResolveListModel AcceptAuto(StateId stateId, string actor)
    {
        ArgumentException.ThrowIfNullOrEmpty(actor);
        var state = Store.Load(stateId);
        var decisions = new List<DecisionRecord>(state.Decisions);
        var log = new DecisionLog(decisions);
        var timestamp = DateTimeOffset.UtcNow;
        var changed = false;
        foreach (var auto in state.AutoResolutions)
        {
            var conflictId = "auto:" + auto.RuleId + ":" + auto.Entity + ":" + (auto.Field ?? "-");
            var latest = log.LatestFor(conflictId);
            if (latest is not null && string.Equals(latest.OptionId, "auto", StringComparison.Ordinal))
            {
                continue;
            }

            decisions.Add(new DecisionRecord(conflictId, "auto", actor, timestamp, DecisionSource.Auto));
            log = new DecisionLog(decisions);
            changed = true;
        }

        if (changed)
        {
            Store.Save(state with { Decisions = decisions });
        }

        return BuildListModel(stateId);
    }

    public ResolveApplyResult Apply(
        StateId stateId,
        string actor,
        bool p4Accept = false,
        IP4ResolveAcceptHook? p4Hook = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(actor);
        var state = Store.Load(stateId);
        var inputs = Store.ReadInputs(stateId);
        var config = LoadConfig();
        var log = new DecisionLog(state.Decisions);
        var undecided = new List<string>();
        foreach (var conflict in state.Conflicts)
        {
            var decision = log.LatestFor(conflict.Id);
            if (decision is null || string.IsNullOrEmpty(decision.OptionId))
            {
                undecided.Add(conflict.Id);
            }
        }

        if (undecided.Count > 0)
        {
            return new ResolveApplyResult(
                Applied: false,
                stateId,
                TargetPath: null,
                FinalMergedHash: null,
                state.Verification?.Verdict,
                NextCommand: null,
                undecided,
                []);
        }

        var result = RunMerge(state, inputs, state.Decisions, config, MergeRunMode.Apply, persist: true);
        var warnings = result.Warnings.ToList();
        if (result.ExitKind is MergeExitKind.SelfCheckFailed or MergeExitKind.Corrupt or MergeExitKind.Unsupported)
        {
            return new ResolveApplyResult(
                false,
                stateId,
                null,
                null,
                result.State?.Verification?.Verdict,
                null,
                [],
                warnings,
                result.ExitKind,
                result.ErrorCode,
                result.ErrorMessage);
        }

        if (result.Result?.HasUnresolvedConflicts == true)
        {
            var remaining = result.Result.Conflicts
                .Where(static conflict => !conflict.IsResolved)
                .Select(static conflict => conflict.Id)
                .ToList();
            return new ResolveApplyResult(
                false,
                stateId,
                null,
                null,
                result.State?.Verification?.Verdict,
                null,
                remaining,
                warnings,
                result.ExitKind);
        }

        var targetPath = ResolveTargetPath(state);
        var directory = Path.GetDirectoryName(targetPath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        AtomicFile.WriteAllBytes(targetPath, result.MergedBytes);
        var finalHash = ContentHash.Of(result.MergedBytes);
        var saved = (result.State ?? state) with
        {
            Applied = true,
            FinalMergedHash = finalHash,
        };
        Store.Save(saved);
        string? next;
        if (string.Equals(state.Vcs, VcsKinds.Perforce, StringComparison.Ordinal))
        {
            if (p4Accept && config.Perforce.AcceptYoursAfterApply && p4Hook is not null)
            {
                var acceptError = p4Hook.AcceptYours(targetPath);
                if (!string.IsNullOrWhiteSpace(acceptError))
                {
                    warnings.Add("p4 resolve -ay failed: " + acceptError);
                }
            }

            next = "p4 submit";
        }
        else
        {
            next = string.Equals(state.Vcs, VcsKinds.Git, StringComparison.Ordinal)
                && !string.IsNullOrWhiteSpace(state.VcsFile)
                ? "git add " + state.VcsFile
                : null;
        }
        return new ResolveApplyResult(
            Applied: true,
            stateId,
            targetPath,
            finalHash,
            saved.Verification?.Verdict,
            next,
            [],
            warnings,
            result.ExitKind);
    }

    private ResolveListModel ApplySelections(
        StateId stateId,
        IReadOnlyList<(string ConflictId, string OptionId)> selections,
        string actor,
        IReadOnlyList<Conflict>? conflicts = null)
    {
        var state = Store.Load(stateId);
        if (conflicts is null)
        {
            var inputs = Store.ReadInputs(stateId);
            var config = LoadConfig();
            var current = RunMerge(state, inputs, state.Decisions, config, MergeRunMode.Cli, persist: false);
            conflicts = current.Result?.Conflicts ?? [];
        }

        var decisions = new List<DecisionRecord>(state.Decisions);
        var log = new DecisionLog(decisions);
        var changed = false;
        var timestamp = DateTimeOffset.UtcNow;
        foreach (var selection in selections)
        {
            var conflict = FindConflict(conflicts, selection.ConflictId);
            if (conflict.FindOption(selection.OptionId) is null)
            {
                var options = string.Join(", ", conflict.Options.Select(static option => option.Id));
                throw new InvalidOperationException(
                    $"Unknown option '{selection.OptionId}' for conflict '{selection.ConflictId}'. Options: {options}.");
            }

            var latest = log.LatestFor(conflict.Id);
            if (latest is not null && string.Equals(latest.OptionId, selection.OptionId, StringComparison.Ordinal))
            {
                continue;
            }

            decisions.Add(new DecisionRecord(
                conflict.Id,
                selection.OptionId,
                actor,
                timestamp,
                DecisionSource.User));
            log = new DecisionLog(decisions);
            changed = true;
        }

        if (changed)
        {
            Store.Save(state with { Decisions = decisions });
        }

        return BuildListModel(stateId);
    }

    private ResolveListModel BuildListModel(StateId stateId)
    {
        var state = Store.Load(stateId);
        var inputs = Store.ReadInputs(stateId);
        var config = LoadConfig();
        var result = RunMerge(state, inputs, state.Decisions, config, MergeRunMode.Cli, persist: false);
        var conflicts = new List<ResolveConflictModel>();
        if (result.Result is not null)
        {
            foreach (var conflict in result.Result.Conflicts)
            {
                conflicts.Add(ToModel(conflict));
            }
        }
        else
        {
            foreach (var record in state.Conflicts)
            {
                conflicts.Add(new ResolveConflictModel(
                    record.Id,
                    record.Kind,
                    record.Entity,
                    record.Field,
                    record.Entity.ToString(),
                    string.Empty,
                    OptionsForKind(record.Kind),
                    record.ResolutionOptionId,
                    record.ResolutionAction,
                    record.ResolutionOptionId is not null));
            }
        }

        var undecided = conflicts
            .Where(static conflict => !conflict.IsResolved)
            .Select(static conflict => conflict.Id)
            .ToList();
        var reportPath = Path.Combine(Store.StateDirectoryFor(stateId), "report.html");
        return new ResolveListModel(
            state,
            conflicts,
            state.AutoResolutions,
            state.Verification,
            File.Exists(reportPath) ? reportPath : null,
            undecided);
    }

    private MergeRunResult RunMerge(
        MergeState state,
        MergeStateInputs inputs,
        IReadOnlyList<DecisionRecord> decisions,
        DawmergeConfig config,
        MergeRunMode mode,
        bool persist)
    {
        var request = new MergeRunRequest(
            state.ProjectPath,
            inputs.Base,
            inputs.Ours,
            inputs.Theirs,
            config,
            decisions,
            mode,
            persist ? StateDirectory : null,
            state.Vcs,
            state.VcsFile,
            config.Driver.AllowPluginProbe,
            config.Driver.RunVerification,
            Actor: "resolver",
            NowUtc: state.CreatedAtUtc);
        var orchestrator = _orchestrator
            ?? MergeOrchestrator.CreateDefault(PluginStateMergeService.CreateWithProbe(config.PluginProbe));
        return orchestrator.Run(request, CancellationToken.None);
    }

    private DawmergeConfig LoadConfig()
    {
        return ConfigLoader.Load(RepositoryRoot, [], ConfigLoader.ProcessEnvironment()).Config;
    }

    private string ResolveTargetPath(MergeState state)
    {
        if (string.Equals(state.Vcs, VcsKinds.Git, StringComparison.Ordinal)
            && !string.IsNullOrWhiteSpace(state.VcsFile))
        {
            return Path.GetFullPath(
                Path.Combine(RepositoryRoot, state.VcsFile.Replace('/', Path.DirectorySeparatorChar)));
        }

        return Path.IsPathRooted(state.ProjectPath)
            ? Path.GetFullPath(state.ProjectPath)
            : Path.GetFullPath(Path.Combine(RepositoryRoot, state.ProjectPath));
    }

    private static Conflict FindConflict(IReadOnlyList<Conflict> conflicts, string conflictId)
    {
        foreach (var conflict in conflicts)
        {
            if (string.Equals(conflict.Id, conflictId, StringComparison.Ordinal))
            {
                return conflict;
            }
        }

        var available = string.Join(", ", conflicts.Select(static conflict => conflict.Id));
        throw new InvalidOperationException(
            $"Unknown conflict '{conflictId}'. Available conflicts: {(available.Length == 0 ? "(none)" : available)}.");
    }

    private static ResolveConflictModel ToModel(Conflict conflict)
    {
        var options = new List<ResolveOptionModel>(conflict.Options.Count);
        foreach (var option in conflict.Options)
        {
            options.Add(new ResolveOptionModel(option.Id, option.Label, option.Action.ToString(), option.Donor));
        }

        return new ResolveConflictModel(
            conflict.Id,
            conflict.Kind.ToString(),
            conflict.Entity,
            conflict.Field,
            conflict.EntityKey,
            conflict.Explanation,
            options,
            conflict.Resolution?.OptionId,
            conflict.Resolution?.Action.ToString(),
            conflict.IsResolved);
    }

    private static List<ResolveOptionModel> OptionsForKind(string kind)
    {
        if (!Enum.TryParse<ConflictKind>(kind, ignoreCase: false, out var parsed))
        {
            return [];
        }

        var options = new List<ResolveOptionModel>();
        foreach (var option in MergeConflictFactory.OptionsFor(parsed))
        {
            options.Add(new ResolveOptionModel(option.Id, option.Label, option.Action.ToString(), option.Donor));
        }

        return options;
    }
}