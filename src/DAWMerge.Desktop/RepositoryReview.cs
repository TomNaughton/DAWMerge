using System.Text.Json;
using DAWMerge.Core.Config;
using DAWMerge.Core.Model;
using DAWMerge.Core.State;
using DAWMerge.Engine;
using DAWMerge.Native.Io;
using DAWMerge.Vcs.Git;
using DAWMerge.Vcs.Perforce;

namespace DAWMerge.Desktop;

/// <summary>Keep a driver-created review bound to the state, source revisions and working file it displayed.</summary>
internal sealed class RepositoryReview
{
    private readonly string _root;
    private readonly MergeStateStore _store;
    private readonly MergeState _state;
    private readonly MergeStateInputs _inputs;
    private readonly ContentHash _targetVersion;
    private readonly ContentHash _configVersion;
    private readonly MergeOrchestrator _engine;
    private readonly DawmergeConfig _config;
    private ContentHash _stateVersion;
    private readonly Dictionary<string, string[]> _legal = new(StringComparer.Ordinal);

    internal string Target { get; }
    internal StateId Id => _state.Id;
    internal ReviewAudio? Audio { get; private set; }
    internal string DirectoryPath => _store.StateDirectory;

    private static string Root(JsonElement message)
    {
        var root = message.GetProperty("repo").GetString()!;
        if (!Path.IsPathFullyQualified(root) || !Directory.Exists(root))
        {
            throw new InvalidOperationException("Choose the project root.");
        }

        return Path.GetFullPath(root);
    }

    private static MergeStateStore Store(string root)
    {
        var loaded = ConfigLoader.Load(root, [], ConfigLoader.ProcessEnvironment());
        return new MergeStateStore(StateLocationResolver.Resolve(root, loaded.StateDirectory, GitProcess.TryGetAbsoluteGitDir));
    }

    internal static object List(JsonElement message) => Store(Root(message)).List()
        .Where(s => s.Vcs is VcsKinds.Git or VcsKinds.Perforce && Workspace.IsStateName(s.Id.Value))
        .Select(s => new { id = s.Id.Value, s.ProjectPath, s.Vcs, s.Applied, s.CreatedAtUtc, s.Status });

    internal RepositoryReview(JsonElement message)
    {
        _root = Root(message);
        _store = Store(_root);
        var name = message.GetProperty("state").GetString()!;
        if (!Workspace.IsStateName(name))
        {
            throw new InvalidDataException("Invalid state ID.");
        }

        var id = new StateId(name);
        _stateVersion = FileHash(_store.StatePath(id));
        _state = _store.Load(id);
        if (_state.Id != id || _state.Vcs is not (VcsKinds.Git or VcsKinds.Perforce))
        {
            throw new InvalidDataException("Select a Git or Perforce merge.");
        }

        Target = PathSafety.EnsureUnder(_root, _state.Vcs == VcsKinds.Git ? _state.VcsFile! : _state.ProjectPath);
        if (!Workspace.IsProject(Target) || new FileInfo(Target).LinkTarget is not null)
        {
            throw new InvalidDataException("A regular working project is required.");
        }

        _targetVersion = FileHash(Target);
        _config = ConfigLoader.Load(_root, [], ConfigLoader.ProcessEnvironment()).Config;
        _configVersion = ContentHash.Of(JsonSerializer.SerializeToUtf8Bytes(_config));
        _engine = MergeOrchestrator.CreateDefault(PluginStateMergeService.CreateWithProbe(_config.PluginProbe),
            _config.Driver.RunVerification ? new VerificationService(_root, DirectoryPath) : null);
        _inputs = _store.ReadInputs(id);
        Check();
    }

    private static ContentHash FileHash(string file) => ContentHash.Of(File.ReadAllBytes(file));

    internal void Check()
    {
        var inputs = _store.ReadInputs(Id);
        if (FileHash(_store.StatePath(Id)) != _stateVersion || FileHash(Target) != _targetVersion ||
            ContentHash.Of(JsonSerializer.SerializeToUtf8Bytes(ConfigLoader.Load(_root, [], ConfigLoader.ProcessEnvironment()).Config)) != _configVersion ||
            _state.Sides != new SideFingerprints(ContentHash.Of(inputs.Base), ContentHash.Of(inputs.Ours), ContentHash.Of(inputs.Theirs)) ||
            !_inputs.Base.AsSpan().SequenceEqual(inputs.Base) || !_inputs.Ours.AsSpan().SequenceEqual(inputs.Ours) ||
            !_inputs.Theirs.AsSpan().SequenceEqual(inputs.Theirs))
        {
            throw new IOException("The workspace, settings or saved merge changed. Reopen the review.");
        }
    }

    private MergeRunResult Run(IReadOnlyList<DecisionRecord> choices, CancellationToken token) =>
        _engine.Run(new MergeRunRequest(_state.ProjectPath, _inputs.Base, _inputs.Ours, _inputs.Theirs, _config,
            choices, MergeRunMode.Apply, Vcs: _state.Vcs, VcsFile: _state.VcsFile,
            AllowPluginProbe: _config.Driver.AllowPluginProbe, RunVerification: _config.Driver.RunVerification,
            NowUtc: _state.CreatedAtUtc), token);

    internal object Open(CancellationToken token)
    {
        var run = Run(_state.Decisions, token);
        if (run.ExitKind is not (MergeExitKind.Conflicted or MergeExitKind.Clean))
        {
            throw new InvalidDataException(run.ErrorMessage ?? "Cannot load saved merge.");
        }

        var conflicts = run.Result?.Conflicts ?? [];
        foreach (var row in conflicts)
        {
            _legal.Add(row.Id, row.Options.Select(o => o.Id).ToArray());
        }

        return new
        {
            linked = true, repo = _root, state = Id.Value, vcs = _state.Vcs, output = Target,
            paths = new[] { Target, Target, Target },
            choices = conflicts.Where(c => c.IsResolved).ToDictionary(c => c.Id, c => c.Resolution!.OptionId),
            history = _state.Decisions, automatic = run.Result?.AutoResolutions ?? [], run.Warnings,
            conflicts = conflicts.Select(c => new
            {
                c.Id, c.EntityKey, c.Field, c.Explanation, c.BaseValue, c.OursValue, c.TheirsValue, c.PluginState,
                kind = c.Kind.ToString(), track = c.Entity.ToString(), options = c.Options.Select(o => new { o.Id, o.Label }),
            }),
        };
    }

    internal object Record(JsonElement message, PerforceClient p4, bool apply, CancellationToken token)
    {
        Check();
        var choices = message.GetProperty("choices").Deserialize<Dictionary<string, string>>()!;
        if ((apply && choices.Count != _legal.Count) ||
            choices.Any(p => !_legal.TryGetValue(p.Key, out var allowed) || !allowed.Contains(p.Value)))
        {
            throw new InvalidOperationException("Review all decisions and options before applying.");
        }

        var current = _store.Load(Id);
        var decisions = current.Decisions.ToList();
        var previous = decisions.GroupBy(d => d.ConflictId).ToDictionary(g => g.Key, g => g.Last().OptionId);
        foreach (var pair in choices)
        {
            if (previous.GetValueOrDefault(pair.Key) != pair.Value)
            {
                decisions.Add(new DecisionRecord(pair.Key, pair.Value, Environment.UserName, DateTimeOffset.UtcNow));
            }
        }

        var run = Run(decisions, token);
        if (run.ExitKind is not (MergeExitKind.Conflicted or MergeExitKind.Clean))
        {
            throw new InvalidDataException(run.ErrorMessage ?? "This merge cannot be applied.");
        }

        Check();
        token.ThrowIfCancellationRequested();
        var conflicts = (run.Result?.Conflicts ?? []).Select(c => new ConflictStateRecord(c.Id, c.Kind.ToString(),
            c.Entity, c.Field, c.Resolution?.OptionId, c.Resolution?.Action.ToString())).ToArray();
        var write = apply && run.IsClean && run.SelfCheckPassed && run.Result?.HasUnresolvedConflicts != true;
        var hash = ContentHash.Of(run.MergedBytes);
        var state = _state with
        {
            Decisions = decisions, Conflicts = conflicts, FinalMergedHash = hash,
            Verification = current.FinalMergedHash == hash && decisions.Count == current.Decisions.Count ? current.Verification : null,
            Status = run.Result?.Status ?? MergeStateStatus.Clean, Applied = false,
        };
        _store.Save(state);
        _stateVersion = FileHash(_store.StatePath(Id));
        if (apply && !write)
        {
            throw new InvalidOperationException("Saved decisions. New unresolved changes need review. Reopen this merge.");
        }

        if (write)
        {
            if (FileHash(Target) != _targetVersion || new FileInfo(Target).LinkTarget is not null)
            {
                throw new IOException("Working file changed. Reopen the saved merge.");
            }

            AtomicFile.WriteAllBytes(Target, run.MergedBytes);
            _store.Save(state with { Applied = true });
            if (_state.Vcs == VcsKinds.Perforce && message.TryGetProperty("accept", out var accept) && accept.GetBoolean())
            {
                var error = new PerforceResolveAcceptHook(p4.ForProject(_root, _config.Perforce)).AcceptYours(Target);
                if (error is not null)
                {
                    throw new InvalidOperationException("File saved. Perforce acceptance failed. " + error);
                }
            }
        }

        object? evidence = null;
        if (!apply && message.TryGetProperty("verify", out var verify) && verify.GetBoolean())
        {
            Audio = new ReviewAudio(_root, DirectoryPath, Id);
            evidence = Audio.Verify(run, token);
            _stateVersion = FileHash(_store.StatePath(Id));
        }

        return new { directory = DirectoryPath, state = Id.Value, path = Target, run.Warnings, evidence };
    }
}
