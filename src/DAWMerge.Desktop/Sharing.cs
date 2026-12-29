using System.Text.Json;
using DAWMerge.Core.Config;
using DAWMerge.Core.Model;
using DAWMerge.Core.State;
using DAWMerge.Engine;
using DAWMerge.Native.Io;
using DAWMerge.Vcs.Git;
using DAWMerge.Vcs.Perforce;

namespace DAWMerge.Desktop;

public static class SharingPolicy
{
    public static string Evaluate(string policy, VerificationVerdict verdict) => (policy, verdict) switch
    {
        ("Standard" or "Require evidence" or "Strict", VerificationVerdict.Verified) => "Allow",
        ("Standard" or "Require evidence", VerificationVerdict.VerifiedWithWarnings) => "Confirm",
        ("Standard", VerificationVerdict.PendingNoAudio) => "Confirm",
        ("Standard", VerificationVerdict.Failed) => "Review",
        _ => "Block",
    };

    internal static string Read(string root, string? update = null)
    {
        var path = Path.Combine(root, ".dawmerge-sharing.json");
        if (!Path.IsPathFullyQualified(root) || !Directory.Exists(root) || new FileInfo(path).LinkTarget is not null)
        {
            throw new InvalidOperationException("Select a project root with a regular policy file.");
        }

        var policy = update ?? (File.Exists(path)
            ? JsonSerializer.Deserialize<string>(File.ReadAllBytes(path)) : "Standard");
        if (policy is not ("Standard" or "Strict" or "Require evidence"))
        {
            throw new InvalidDataException("Unknown project sharing policy. Review the project settings.");
        }

        if (update is not null)
        {
            AtomicFile.WriteAllText(path, JsonSerializer.Serialize(policy) + "\n");
        }

        return policy;
    }
}

// A preview is single-use, scoped to one native connection. Never trust a verdict from the UI.
internal sealed class Sharing(string archive, PerforceClient p4)
{
    private sealed record Target(string Repo, string Provider, string Destination, string Branch);
    private sealed record Change(string Path, string Version, string? Hash, string Action);
    private sealed record Outgoing(string Destination, string Identity, string Revision, List<Change> Files);
    private sealed record Item(Change File, string Verdict, string Reason, string Rule);
    private sealed record Preview(string Destination, string Policy, List<Item> Items, bool Blocked, bool NeedsConfirmation);
    private sealed record Ticket(string Id, Target Target, string Fingerprint);
    private readonly GitProcess _git = new(environment: new Dictionary<string, string?>
    {
        ["GIT_TERMINAL_PROMPT"] = "0",
        ["GIT_NO_REPLACE_OBJECTS"] = "1",
    });
    private Ticket? _pending;

    internal async Task<object> HandleAsync(JsonElement message, CancellationToken token)
    {
        var prior = _pending;
        _pending = null;
        var execute = message.GetProperty("action").GetString() == "publish";
        if (execute && (prior is null || prior.Id != message.GetProperty("ticket").GetString()))
        {
            throw new InvalidOperationException("Preview this operation again before sharing.");
        }

        var target = execute ? prior!.Target : new Target(message.GetProperty("repo").GetString()!,
            message.GetProperty("provider").GetString()!, message.GetProperty("destination").GetString()!,
            message.GetProperty("branch").GetString()!);
        if (!Path.IsPathFullyQualified(target.Repo) || !Directory.Exists(target.Repo))
        {
            throw new InvalidOperationException("Choose the workspace root.");
        }

        var policy = SharingPolicy.Read(target.Repo);
        var outgoing = target.Provider switch
        {
            "Git" => await InspectGitAsync(target, token).ConfigureAwait(false),
            "Perforce" => await InspectPerforceAsync(target, token).ConfigureAwait(false),
            _ => throw new InvalidOperationException("Choose Git or Perforce."),
        };
        var items = InspectEvidence(target.Repo, outgoing.Files, policy, token);
        var preview = new Preview(outgoing.Destination, policy, items,
            items.Exists(i => i.Rule is "Block" or "Review"), items.Exists(i => i.Rule == "Confirm"));
        var fingerprint = ContentHash.Of(JsonSerializer.SerializeToUtf8Bytes(new { outgoing, preview })).ToString();
        if (!execute)
        {
            var ticket = Guid.NewGuid().ToString("N");
            if (!preview.Blocked)
            {
                _pending = new Ticket(ticket, target, fingerprint);
            }

            return new { ticket, preview };
        }

        if (preview.Blocked || prior!.Fingerprint != fingerprint || SharingPolicy.Read(target.Repo) != policy ||
            (preview.NeedsConfirmation && !message.GetProperty("acknowledge").GetBoolean()))
        {
            throw new InvalidOperationException("Sharing stopped. Review the current files, policy and evidence again.");
        }

        token.ThrowIfCancellationRequested();
        if (target.Provider == "Git")
        {
            var result = await _git.RunAsync(["-c", "push.followTags=false", "push", "--porcelain",
                "--recurse-submodules=no", "--", target.Destination, outgoing.Revision + ":refs/heads/" + target.Branch],
                target.Repo, token).ConfigureAwait(false);
            return new { code = result.ExitCode, output = result.Succeeded ? "Pushed " + outgoing.Destination :
                "Push incomplete. Check the remote branch and LFS transfers before retrying. " + VersionControl.Redact(result.StdErr) };
        }

        var submit = await p4.RunAsync(["submit", "-c", target.Destination], target.Repo, token).ConfigureAwait(false);
        return new { code = submit.ExitCode, output = submit.StdOut + submit.StdErr };
    }

    private async Task<string> GitAsync(string root, CancellationToken token, params string[] args)
    {
        var result = await _git.RunAsync(args, root, token).ConfigureAwait(false);
        return result.Succeeded ? result.StdOut.TrimEnd('\r', '\n')
            : throw new InvalidOperationException(VersionControl.Redact(result.StdErr));
    }

    private async Task<Outgoing> InspectGitAsync(Target target, CancellationToken token)
    {
        var (root, _, remote, branch) = target;
        var reference = "refs/heads/" + branch;
        if (string.IsNullOrWhiteSpace(remote) || remote.StartsWith('-') || remote.Any(char.IsControl)
            || string.IsNullOrWhiteSpace(branch) || branch.StartsWith('-') ||
            (await GitAsync(root, token, "rev-parse", "--show-prefix").ConfigureAwait(false)).Length != 0 ||
            !(await GitAsync(root, token, "remote").ConfigureAwait(false)).Split('\n').Contains(remote))
        {
            throw new InvalidOperationException("Choose the repository root, a configured remote and a branch.");
        }

        await GitAsync(root, token, "check-ref-format", reference).ConfigureAwait(false);
        var url = await GitAsync(root, token, "remote", "get-url", "--push", "--all", remote).ConfigureAwait(false);
        if (url.Length == 0 || url.Any(char.IsControl) || url.StartsWith('-') || url.Contains("::", StringComparison.Ordinal))
        {
            throw new InvalidOperationException("Only a single push destination can be reviewed.");
        }

        var mirror = await _git.RunAsync(["config", "--bool", "--get", $"remote.{remote}.mirror"], root, token).ConfigureAwait(false);
        if (mirror.ExitCode != 1 && mirror.StdOut.Trim() != "false")
        {
            throw new InvalidOperationException("Mirror remotes cannot be used for a single branch push.");
        }

        var head = await GitAsync(root, token, "rev-parse", "--verify", "HEAD").ConfigureAwait(false);
        var advertised = await GitAsync(root, token, "ls-remote", "--refs", "--", url, reference).ConfigureAwait(false);
        var old = advertised.Split('\t')[0];
        if (head == old)
        {
            throw new InvalidOperationException("Already shared. The destination points to this commit.");
        }

        if (old.Length != 0)
        {
            var check = await _git.RunAsync(["merge-base", "--is-ancestor", old, head], root, token).ConfigureAwait(false);
            if (!check.Succeeded)
            {
                throw new InvalidOperationException("Fetch and integrate the remote branch before sharing.");
            }
        }

        var range = old.Length == 0 ? head : old + ".." + head;
        var commits = await GitAsync(root, token, "rev-list", range).ConfigureAwait(false);
        var files = new List<Change>();
        var hashes = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var revision in commits.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var diff = await GitAsync(root, token, "diff-tree", "--root", "-m", "--no-commit-id",
                "--no-renames", "-r", "--raw", "--no-abbrev", "-z", revision.Trim()).ConfigureAwait(false);
            var fields = diff.Split('\0');
            for (var i = 0; i < fields.Length - 1; i += 2)
            {
                var metadata = fields[i].Split(' ');
                var path = fields[i + 1];
                if (metadata.Length != 5 || path.Length == 0 || path.Contains('\uFFFD'))
                {
                    throw new InvalidDataException("Unable to read the complete outgoing file list.");
                }

                var blob = metadata[3];
                string? hash = null;
                if (metadata[4] != "D" && Workspace.IsProject(path))
                {
                    if (!hashes.TryGetValue(blob, out hash))
                    {
                        var bytes = await _git.RunBytesAsync(["cat-file", "blob", blob], root, 60000, token).ConfigureAwait(false);
                        if (!bytes.Succeeded)
                        {
                            throw new InvalidDataException("Unable to read " + path);
                        }

                        hash = ProjectHash(bytes.StdOut);
                        hashes.Add(blob, hash);
                    }
                }

                files.Add(new Change(path, revision.Trim(), hash, metadata[4]));
            }
        }

        return new Outgoing($"{remote} / {branch} · {VersionControl.Redact(url)} · {head}", url + advertised,
            head, files.Distinct().ToList());
    }

    private static string ProjectHash(byte[] bytes)
    {
        return LargeFiles.IsPointer(bytes) ? LargeFiles.Parse(bytes).Hash : ContentHash.Of(bytes).ToString();
    }

    private async Task<string> PerforceAsync(string root, CancellationToken token, params string[] args)
    {
        var result = await p4.RunAsync(args, root, token).ConfigureAwait(false);
        return result.Succeeded ? result.StdOut : throw new InvalidOperationException(result.StdErr);
    }

    private async Task<Outgoing> InspectPerforceAsync(Target target, CancellationToken token)
    {
        var root = target.Repo;
        var change = target.Destination;
        if (change.Length == 0 || !change.All(char.IsAsciiDigit))
        {
            throw new InvalidOperationException("Select a numbered pending changelist.");
        }

        var info = P4Tagged.First(await PerforceAsync(root, token, "-ztag", "info").ConfigureAwait(false));
        var workspace = info?.Value("clientRoot");
        var client = info?.Value("clientName");
        var server = info?.Value("serverAddress");
        if (workspace is null || client is null || server is null || Path.GetRelativePath(workspace, root) != ".")
        {
            throw new InvalidOperationException("Select the root of the active Perforce workspace.");
        }

        var text = await PerforceAsync(root, token, "-ztag", "opened", "-c", change).ConfigureAwait(false);
        var records = P4Tagged.Parse(text);
        if (records.Count == 0 || records.Count != text.Split('\n').Count(l => l.StartsWith("... depotFile ", StringComparison.Ordinal)))
        {
            throw new InvalidOperationException("No complete file list. Check the pending changelist before retrying.");
        }

        var files = new List<Change>();
        foreach (var file in records)
        {
            var depot = file.Value("depotFile") ?? throw new InvalidDataException("Missing depot path.");
            var action = file.Value("action") ?? throw new InvalidDataException("Missing action.");
            var mapped = P4Tagged.Parse(await PerforceAsync(root, token, "-ztag", "where", depot).ConfigureAwait(false));
            var local = mapped.Single().Value("path") ?? throw new InvalidDataException("Missing workspace path.");
            if (file.Value("change") != change || !Path.IsPathFullyQualified(local))
            {
                throw new InvalidOperationException("Changelist membership or workspace mapping changed.");
            }

            local = PathSafety.EnsureUnder(root, local);
            var hash = action.EndsWith("delete", StringComparison.Ordinal) ? null :
                ContentHash.Of(await File.ReadAllBytesAsync(local, token).ConfigureAwait(false)).ToString();
            files.Add(new Change(local, depot, hash, action));
        }

        return new Outgoing($"{server} / {client} · changelist {change}", info!.Value("userName") + text, change, files);
    }

    private List<Item> InspectEvidence(string root, List<Change> files, string policy, CancellationToken token)
    {
        var items = new List<Item>();
        var evidence = new Dictionary<string, VerificationSummary>(StringComparer.Ordinal);
        foreach (var file in files)
        {
            token.ThrowIfCancellationRequested();
            if (file.Hash is null || (!Workspace.IsProject(file.Path) && !Workspace.IsProject(file.Version)))
            {
                items.Add(new Item(file, "—", "No outgoing DAW project content", "Allow"));
                continue;
            }

            if (!evidence.TryGetValue(file.Hash, out var summary))
            {
                summary = CheckAudio(root, file.Hash, token);
                evidence.Add(file.Hash, summary);
            }

            items.Add(new Item(file, summary.Verdict.ToString(), summary.Notes ?? "",
                SharingPolicy.Evaluate(policy, summary.Verdict)));
        }

        return items;
    }

    private VerificationSummary CheckAudio(string root, string hash, CancellationToken token)
    {
        var config = ConfigLoader.Load(root, [], ConfigLoader.ProcessEnvironment());
        var directories = new List<string> { StateLocationResolver.Resolve(root, config.StateDirectory) };
        if (Directory.Exists(archive))
        {
            directories.AddRange(Directory.EnumerateDirectories(archive).Where(d => File.Exists(Path.Combine(d, "review.json"))));
        }

        var candidates = directories.SelectMany(d => new MergeStateStore(d).List().Select(s => (Directory: d, State: s)))
            .Where(pair => pair.State.FinalMergedHash?.ToString() == hash && pair.State.Verification is not null)
            .OrderByDescending(pair => pair.State.CreatedAtUtc);
        foreach (var (directory, state) in candidates)
        {
            if (!Workspace.IsStateName(state.Id.Value) || state.Status is MergeStateStatus.Conflicted or MergeStateStatus.Failed)
            {
                continue;
            }

            var inputs = new MergeStateStore(directory).ReadInputs(state.Id);
            if (state.Sides != new SideFingerprints(ContentHash.Of(inputs.Base), ContentHash.Of(inputs.Ours), ContentHash.Of(inputs.Theirs)))
            {
                continue;
            }

            var settings = config.Config with { Audio = config.Config.Audio with { GenerateSnippets = false, PluginRender = false } };
            var run = MergeOrchestrator.CreateDefault().Run(new MergeRunRequest(state.ProjectPath, inputs.Base, inputs.Ours,
                inputs.Theirs, settings, state.Decisions), token);
            if (!run.IsClean || !run.SelfCheckPassed || ContentHash.Of(run.MergedBytes).ToString() != hash)
            {
                continue;
            }

            var result = new VerificationService(root, directory).Verify(new VerifyRequest(state.Id, state, run.Result,
                inputs.Base, inputs.Ours, inputs.Theirs, run.MergedBytes, state.ProjectPath, settings, SaveState: false,
                WriteReport: false, NowUtc: state.CreatedAtUtc), token);
            return result.ToSummary();
        }

        return new VerificationSummary(VerificationVerdict.PendingNoAudio, Notes: "No current verification for these exact bytes.");
    }
}
