using System.Globalization;
using System.Text.Json;
using DAWMerge.Cli;
using DAWMerge.Core.Abstractions;
using DAWMerge.Core.Config;
using DAWMerge.Core.Conflicts;
using DAWMerge.Core.Model;
using DAWMerge.Core.State;
using DAWMerge.Engine;
using DAWMerge.Formats;
using DAWMerge.Native.Io;
using DAWMerge.Vcs.Git;
using DAWMerge.Vcs.Perforce;

namespace DAWMerge.Desktop;

public sealed class Workspace
{
    private readonly string _archive;
    private readonly Sharing _sharing;
    private readonly PerforceClient _p4;
    private Session? _session;
    private RepositoryReview? _linked;
    private ReviewAudio? _audio;
    private sealed record Replacement(string Path, ContentHash Hash, DateTime Modified, string Key);
    private Replacement? _replacement;
    private sealed record Session(string[] Paths, MergeRunRequest Request, Dictionary<string, Conflict> Open,
        MergeOrchestrator Engine, IReadOnlyList<DecisionRecord> History);
    private sealed record Snapshot(string[] Paths, string State, string Output);

    public Workspace(string? archive = null, PerforceClient? perforce = null)
    {
        _archive = archive ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "DAWMerge", "Reviews");
        _p4 = perforce ?? new PerforceClient();
        _sharing = new Sharing(_archive, _p4);
    }

    public async Task<object> HandleAsync(JsonElement message, CancellationToken cancellationToken)
    {
        var action = message.GetProperty("action").GetString();
        switch (action)
        {
            case "clients":
                var git = new GitProcess();
                var version = await git.RunAsync(["--version"], AppContext.BaseDirectory, 10000, cancellationToken).ConfigureAwait(false);
                var lfs = version.Succeeded && (await git.RunAsync(["lfs", "version"], AppContext.BaseDirectory,
                    10000, cancellationToken).ConfigureAwait(false)).Succeeded;
                var p4 = await _p4.RunAsync(["-V"], AppContext.BaseDirectory, cancellationToken).ConfigureAwait(false);
                return new { git = version.Succeeded, lfs, perforce = p4.Succeeded };
            case "start":
                return new
                {
                    home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                    version = CliHost.VersionLine,
                    tools = CliHost.DefaultCommands
                        .Where(c => c.Name is not ("merge-driver" or "merge"))
                        .Select(c => new { c.Name, c.Summary, c.Options }),
                    operations = VersionControl.Operations.Keys,
                };
            case "browse":
                var path = message.GetProperty("path").GetString();
                if (string.IsNullOrEmpty(path))
                {
                    return new { entries = Directory.GetLogicalDrives().Select(d => new { path = d, name = d, folder = true }) };
                }

                var directory = new DirectoryInfo(path);
                var audio = message.TryGetProperty("audio", out var type) && type.GetBoolean();
                return new
                {
                    path = directory.FullName,
                    parent = directory.Parent?.FullName,
                    entries = directory.EnumerateFileSystemInfos()
                        .Where(f => f is DirectoryInfo || (audio
                            ? f.Extension.Equals(".wav", StringComparison.OrdinalIgnoreCase) : IsProject(f.FullName)))
                        .OrderByDescending(f => f is DirectoryInfo).ThenBy(f => f.Name)
                        .Select(f => new { path = f.FullName, f.Name, folder = f is DirectoryInfo }),
                };
            case "review":
                return Review(message.GetProperty("paths").Deserialize<string[]>()!, cancellationToken,
                    probe: message.TryGetProperty("probe", out var probe) && probe.GetBoolean());
            case "driverStates":
                return RepositoryReview.List(message);
            case "driverReview":
                var linked = new RepositoryReview(message);
                var review = linked.Open(cancellationToken);
                _linked = linked;
                _audio = null;
                _session = null;
                return review;
            case "driverApply":
                return (_linked ?? throw new InvalidOperationException("Open a saved merge."))
                    .Record(message, _p4, true, cancellationToken);
            case "reviews":
                return Reviews();
            case "resume":
                return Resume(message.GetProperty("key").GetString()!, cancellationToken);
            case "checkpoint":
                if (_linked is not null)
                {
                    return _linked.Record(message, _p4, false, cancellationToken);
                }

                return Checkpoint(message.GetProperty("output").GetString()!,
                    message.GetProperty("choices").Deserialize<Dictionary<string, string>>()!,
                    message.TryGetProperty("verify", out var verify) && verify.GetBoolean(), cancellationToken);
            case "clip":
                return (_linked?.Audio ?? _audio ?? throw new InvalidOperationException("Verify this review first.")).Clip(message);
            case "check":
                if (_linked is not null)
                {
                    _linked.Check();
                }
                else
                {
                    CheckInputs(cancellationToken);
                }

                return true;
            case "destination":
                return PreviewDestination(message.GetProperty("output").GetString()!, cancellationToken);
            case "export":
                var exportPath = message.GetProperty("path").GetString()!;
                var entries = message.GetProperty("data").EnumerateArray().Select(entry => new
                {
                    conflictId = entry.GetProperty("conflictId").GetString(),
                    optionId = entry.GetProperty("optionId").GetString(),
                }).ToArray();
                if (!Path.IsPathFullyQualified(exportPath) ||
                    !Path.GetExtension(exportPath).Equals(".json", StringComparison.OrdinalIgnoreCase) ||
                    entries.Length == 0 || entries.Any(e => string.IsNullOrEmpty(e.conflictId) || string.IsNullOrEmpty(e.optionId)))
                {
                    throw new InvalidDataException("Provide decisions and an absolute path for a new JSON file.");
                }

                AtomicFile.WriteNewBytes(exportPath, JsonSerializer.SerializeToUtf8Bytes(entries));
                return true;
            case "save":
                return Save(message.GetProperty("output").GetString()!,
                    message.GetProperty("choices").Deserialize<Dictionary<string, string>>()!,
                    message.TryGetProperty("replace", out var replace) ? replace.GetString() : null, cancellationToken);
            case "tool":
                return await RunToolAsync(message, cancellationToken).ConfigureAwait(false);
            case "policy":
                return SharingPolicy.Read(message.GetProperty("repo").GetString()!,
                    message.TryGetProperty("update", out var update) ? update.GetString() : null);
            case "configuration":
                return Inspection.Configuration(message);
            case "measure":
                return Inspection.Measure(message);
            case "previewShare":
            case "publish":
                return await _sharing.HandleAsync(message, cancellationToken).ConfigureAwait(false);
            case "vcs":
                return await VersionControl.RunAsync(message, _p4, cancellationToken).ConfigureAwait(false);
            default:
                throw new InvalidOperationException("Unknown desktop operation.");
        }
    }

    internal static bool IsProject(string path) =>
        Path.GetExtension(path).ToLowerInvariant() is ".rpp" or ".als" or ".dawproject";

    private async Task<object> RunToolAsync(JsonElement message, CancellationToken token)
    {
        var args = message.GetProperty("args").Deserialize<string[]>()!;
        if (args.Length == 0 || !CliHost.DefaultCommands.Any(c => c.Name == args[0])
            || args[0] is "merge" or "merge-driver")
        {
            throw new InvalidOperationException("Use the project review for merging.");
        }

        using var stdout = new StringWriter(CultureInfo.InvariantCulture);
        using var stderr = new StringWriter(CultureInfo.InvariantCulture);
        var spec = CliHost.DefaultCommands.Single(c => c.Name == args[0]);
        var parsed = ArgReader.Parse(args.Skip(1).ToArray(), [.. spec.Options, .. GlobalOptions.Specs]);
        if (args[0] == "p4" && parsed.Positionals.Count > 0 && parsed.Positionals[0] == "resolve" &&
            !parsed.Positionals.Skip(1).Any(p => !string.IsNullOrWhiteSpace(p)) &&
            !(message.TryGetProperty("allPending", out var confirmAll) && confirmAll.GetBoolean()))
        {
            throw new InvalidOperationException("Select a file or explicitly choose all pending files.");
        }

        if (parsed.Value("--state") is { } state && !IsStateName(state))
        {
            throw new InvalidOperationException("Invalid saved review ID.");
        }

        var host = new CliHost(stdout, stderr) { WorkspaceClient = _p4 };
        var code = await host.RunAsync(args, token).ConfigureAwait(false);
        return new { code, output = stdout.ToString() + stderr };
    }

    private static EntityId Track(ProjectGraph project, EntityId id)
    {
        var current = id;
        while (project.Entities.TryGetValue(current, out var entity))
        {
            if (current.Kind == EntityKind.Track)
            {
                return current;
            }

            if (entity.Parent is not { } parent)
            {
                break;
            }

            current = parent;
        }

        return id;
    }

    private List<object> Reviews()
    {
        var items = new List<object>();
        if (Directory.Exists(_archive))
        {
            foreach (var entry in new DirectoryInfo(_archive).EnumerateDirectories().OrderByDescending(d => d.CreationTimeUtc))
            {
                var file = Path.Combine(entry.FullName, "review.json");
                if (Guid.TryParseExact(entry.Name, "N", out _) && File.Exists(file))
                {
                    var metadata = JsonSerializer.Deserialize<Snapshot>(File.ReadAllBytes(file));
                    items.Add(new { key = entry.Name, date = entry.CreationTimeUtc, directory = entry.FullName,
                        name = Path.GetFileName(metadata?.Paths.ElementAtOrDefault(1)) });
                }
            }
        }

        return items;
    }

    private object Checkpoint(string output, Dictionary<string, string> choices, bool verify, CancellationToken token)
    {
        var session = CheckInputs(token);
        var decisions = Decisions(session, choices);
        var directory = Path.Combine(_archive, Guid.NewGuid().ToString("N"));
        var request = session.Request with { StateDirectory = directory, Decisions = decisions };
        var run = session.Engine.Run(request, token);
        if (run.State is null || run.ExitKind is not (MergeExitKind.Clean or MergeExitKind.Conflicted))
        {
            throw new InvalidDataException(run.ErrorMessage ?? "Unable to snapshot the review.");
        }

        var marker = new Snapshot(session.Paths, run.State.Id.Value, output);
        AtomicFile.WriteNewBytes(Path.Combine(directory, "review.json"), JsonSerializer.SerializeToUtf8Bytes(marker));
        _audio = verify ? new ReviewAudio(Path.GetDirectoryName(session.Paths[1])!, directory, run.State.Id) : null;
        return new { directory, state = marker.State, evidence = _audio?.Verify(run, token) };
    }

    internal static bool IsStateName(string state) =>
        state.StartsWith("s-", StringComparison.Ordinal) && state.Length == 14 && state.Skip(2).All(char.IsAsciiHexDigit);

    private object Resume(string key, CancellationToken token)
    {
        if (!Guid.TryParseExact(key, "N", out _))
        {
            throw new InvalidDataException("Invalid checkpoint.");
        }

        var directory = Path.Combine(_archive, key);
        var snapshot = JsonSerializer.Deserialize<Snapshot>(File.ReadAllBytes(Path.Combine(directory, "review.json")));
        if (snapshot is null || !IsStateName(snapshot.State) || !StateId.TryParse(snapshot.State, out var id))
        {
            throw new InvalidDataException("Invalid checkpoint state.");
        }

        var state = new MergeStateStore(directory).Load(id);
        return Review(snapshot.Paths, token, state, snapshot.Output);
    }

    private object Review(string[] paths, CancellationToken token, MergeState? saved = null, string? destination = null, bool probe = false)
    {
        if (paths.Length != 3 || paths.Any(p => !Path.IsPathFullyQualified(p) || !IsProject(p))
            || paths.Select(Path.GetExtension).Distinct(StringComparer.OrdinalIgnoreCase).Count() != 1)
        {
            throw new InvalidOperationException("Select three absolute project paths of the same supported format.");
        }

        var inputs = paths.Select(path => LargeFiles.Materialize(Path.GetDirectoryName(path)!,
            File.ReadAllBytes(path), token)).ToArray();
        if (saved is not null && saved.Sides != new SideFingerprints(
            ContentHash.Of(inputs[0]), ContentHash.Of(inputs[1]), ContentHash.Of(inputs[2])))
        {
            throw new InvalidOperationException("The source files changed. Start a new review.");
        }
        var registry = AdapterRegistry.CreateDefault();
        // The orchestrator's identity shortcut intentionally skips decoding.
        for (var i = 0; i < paths.Length; ++i)
        {
            var adapter = registry.Resolve(inputs[i], paths[i])
                ?? throw new InvalidDataException($"Unsupported input: {paths[i]}");
            adapter.Lift(adapter.Codec.Decode(inputs[i], paths[i]), LiftOptions.Default, token);
        }

        var settings = ConfigLoader.Load(Path.GetDirectoryName(paths[1])!, [], ConfigLoader.ProcessEnvironment());
        var engine = MergeOrchestrator.CreateDefault(PluginStateMergeService.CreateWithProbe(settings.Config.PluginProbe));
        var request = new MergeRunRequest(Path.GetFileName(paths[1]), inputs[0], inputs[1], inputs[2], settings.Config,
            AllowPluginProbe: probe && settings.Config.PluginProbe.Mode == PluginProbeMode.Allowlist);
        var result = engine.Run(request, token);
        if (result.ExitKind is not (MergeExitKind.Clean or MergeExitKind.Conflicted))
        {
            throw new InvalidDataException(result.ErrorMessage ?? result.ExitKind.ToString());
        }

        var open = (result.Result?.Conflicts ?? []).Where(c => !c.IsResolved).ToDictionary(c => c.Id);
        var session = new Session(paths, request, open, engine, saved?.Decisions ?? []);
        var choices = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var entry in saved?.Decisions ?? [])
        {
            choices[entry.ConflictId] = entry.OptionId;
        }

        _ = Decisions(session, choices);
        _session = session;
        _linked = null;
        _audio = null;
        _replacement = null;
        return new
        {
            paths,
            choices,
            output = destination ?? SuggestPath(paths[1]),
            history = saved?.Decisions ?? [],
            conflicts = open.Values.Select(c => new
            {
                c.Id, c.EntityKey, c.Field, c.Explanation, c.BaseValue, c.OursValue, c.TheirsValue,
                kind = c.Kind.ToString(),
                track = Track(result.Result!.Ours, c.Entity).ToString(),
                trackName = result.Result.Ours.Entities.TryGetValue(Track(result.Result.Ours, c.Entity), out var track)
                    && track.Fields.TryGetValue("name", out var name) && name is TextFieldValue text ? text.Value : null,
                options = c.Options.Select(o => new { o.Id, o.Label }),
                c.PluginState,
            }),
            automatic = result.Result?.AutoResolutions ?? [],
            warnings = settings.Warnings.Concat(result.Warnings).ToArray(),
        };
    }

    private static string SuggestPath(string source)
    {
        var stem = Path.Combine(Path.GetDirectoryName(source)!, Path.GetFileNameWithoutExtension(source) + " merged");
        var path = stem + Path.GetExtension(source);
        for (var number = 2; Path.Exists(path); number++)
        {
            path = stem + " " + number.ToString(CultureInfo.InvariantCulture) + Path.GetExtension(source);
        }

        return path;
    }

    private Session CheckInputs(CancellationToken token)
    {
        var session = _session ?? throw new InvalidOperationException("Review the inputs first.");
        var r = session.Request;
        var config = ConfigLoader.Load(Path.GetDirectoryName(session.Paths[1])!, [], ConfigLoader.ProcessEnvironment()).Config;
        if (!JsonSerializer.SerializeToUtf8Bytes(config).AsSpan().SequenceEqual(JsonSerializer.SerializeToUtf8Bytes(r.Config)))
        {
            throw new InvalidOperationException("Merge settings changed. Review the project again.");
        }

        byte[][] originals = [r.BaseBytes, r.OursBytes, r.TheirsBytes];
        for (var i = 0; i < originals.Length; ++i)
        {
            var path = session.Paths[i];
            token.ThrowIfCancellationRequested();
            if (!LargeFiles.Materialize(Path.GetDirectoryName(path)!, File.ReadAllBytes(path), token)
                .AsSpan().SequenceEqual(originals[i]))
            {
                throw new InvalidOperationException("A source changed. Review the project again.");
            }
        }

        return session;
    }

    private static DecisionRecord[] Decisions(Session session, Dictionary<string, string> choices)
    {
        if (choices.Any(pair => !session.Open.TryGetValue(pair.Key, out var row) || row.FindOption(pair.Value) is null))
        {
            throw new InvalidOperationException("Unknown conflict or invalid choice.");
        }

        var prior = session.History.GroupBy(d => d.ConflictId).ToDictionary(g => g.Key, g => g.Last().OptionId);
        var added = choices.Where(p => prior.GetValueOrDefault(p.Key) != p.Value)
            .Select(p => new DecisionRecord(p.Key, p.Value, Environment.UserName, DateTimeOffset.UtcNow));
        return session.History.Concat(added).ToArray();
    }

    private object PreviewDestination(string path, CancellationToken token)
    {
        _replacement = null;
        var session = CheckInputs(token);
        if (!Path.IsPathFullyQualified(path) || !string.Equals(Path.GetExtension(path),
            Path.GetExtension(session.Paths[1]), StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Choose a full output path with the original extension.");
        }

        var info = new FileInfo(path);
        if (info.LinkTarget is not null || session.Paths.Any(p => string.Equals(
            Path.GetFullPath(p), info.FullName, StringComparison.OrdinalIgnoreCase)))
        {
            throw new IOException("Choose a separate file. Source paths and symbolic links cannot be replaced.");
        }

        if (info.Exists)
        {
            for (var parent = info.Directory; parent is not null; parent = parent.Parent)
            {
                if (parent.LinkTarget is not null)
                {
                    throw new IOException("Choose a destination without linked directories.");
                }
            }

            _replacement = new Replacement(info.FullName, ContentHash.Of(File.ReadAllBytes(path)),
                info.LastWriteTimeUtc, Guid.NewGuid().ToString("N"));
        }

        return new { path = info.FullName, replace = _replacement?.Key, alternate = SuggestPath(session.Paths[1]) };
    }

    private object Save(string path, Dictionary<string, string> choices, string? replace, CancellationToken token)
    {
        var approved = _replacement;
        _replacement = null;
        var session = CheckInputs(token);
        if (!Path.IsPathFullyQualified(path) || !string.Equals(Path.GetExtension(path),
            Path.GetExtension(session.Paths[1]), StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Choose a full output path with the original extension.");
        }

        if (choices.Count != session.Open.Count)
        {
            throw new InvalidOperationException("Review all choices before saving.");
        }

        var decisions = Decisions(session, choices);
        var result = session.Engine.Run(session.Request with { Decisions = decisions }, token);
        if (!result.IsClean || !result.SelfCheckPassed || result.Result?.HasUnresolvedConflicts == true)
        {
            throw new InvalidOperationException(result.ErrorMessage ?? "The merge still needs review. No copy was written.");
        }

        CheckInputs(token);
        token.ThrowIfCancellationRequested();
        if (replace is null)
        {
            AtomicFile.WriteNewBytes(path, result.MergedBytes);
        }
        else
        {
            var info = new FileInfo(path);
            if (approved is null || approved.Key != replace || approved.Path != info.FullName ||
                !info.Exists || info.LinkTarget is not null || approved.Modified != info.LastWriteTimeUtc ||
                approved.Hash != ContentHash.Of(File.ReadAllBytes(path)))
            {
                throw new IOException("The destination changed. Review the file again or choose a new name.");
            }

            AtomicFile.WriteAllBytes(path, result.MergedBytes);
        }
        return new { path, result.Warnings };
    }
}
