using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using DAWMerge.Native.Io;
using DAWMerge.Vcs.Git;
using DAWMerge.Vcs.Perforce;

namespace DAWMerge.Desktop;

internal static class VersionControl
{
    // Only these argument templates can cross the desktop bridge. Each input is one literal argument.
    internal static Dictionary<string, string[]> Operations { get; } = new(StringComparer.Ordinal)
    {
        ["Git · Changes"] = ["status", "--short", "--branch"],
        ["Git · History"] = ["log", "-100", "--oneline", "--decorate"],
        ["Git · Remotes"] = ["remote"],
        ["Git · Clone repository | Repository URL or local path | New folder name"] = ["clone", "--", "@", "#"],
        ["Git · Add remote | Remote name | Repository URL or local path"] = ["remote", "add", "@", "#"],
        ["Git · Change remote URL | Remote name | Repository URL or local path"] = ["remote", "set-url", "@", "#"],
        ["Git · Remove remote | Remote name"] = ["remote", "remove", "@"],
        ["Git · Inspect commit | Revision"] = ["show", "--stat", "--no-ext-diff", "@", "--"],
        ["Git · Compare revisions | First revision | Second revision"] = ["diff", "--stat", "--no-ext-diff", "@", "#", "--"],
        ["Git · Restore file from revision | Revision | Relative file"] = ["restore", "--source", "@", "--", "#"],
        ["Git · Create tag | Tag"] = ["tag", "@"],
        ["Git · Merge conflicts"] = ["diff", "--name-only", "--diff-filter=U"],
        ["Git · Keep working branch version | Relative file"] = ["checkout", "--ours", "--", "@"],
        ["Git · Keep incoming version | Relative file"] = ["checkout", "--theirs", "--", "@"],
        ["Git · Finish merge (commit)"] = ["commit", "--no-edit"],
        ["Git · Branches"] = ["branch", "--all"],
        ["Git · Tags"] = ["tag", "--list"],
        ["Git · Create repository"] = ["init"],
        ["Git · Set author name | Name for commits"] = ["config", "--local", "user.name", "@"],
        ["Git · Set author email | Email for commits"] = ["config", "--local", "user.email", "@"],
        ["Git · Create branch | Branch"] = ["switch", "-c", "@"],
        ["Git · Switch branch | Branch"] = ["switch", "@"],
        ["Git · Stage file | Relative path"] = ["add", "--", "@"],
        ["Git · Unstage file | Relative path"] = ["restore", "--staged", "--", "@"],
        ["Git · Staged changes"] = ["diff", "--cached", "--stat"],
        ["Git · Save local version (commit) | Message"] = ["commit", "-m", "@"],
        ["Git · Fetch | Remote"] = ["fetch", "@"],
        ["Git · Pull (fast-forward)"] = ["pull", "--ff-only"],
        ["Git · Merge branch | Branch"] = ["merge", "--no-edit", "@"],
        ["Git · Abort merge"] = ["merge", "--abort"],
        ["Git · Stashes"] = ["stash", "list"],
        ["Git · Stash work"] = ["stash", "push"],
        ["Git · Restore latest stash"] = ["stash", "apply"],
        ["LFS · Check installation"] = ["lfs", "version"],
        ["LFS · Set up repository"] = ["lfs", "install", "--local"],
        ["LFS · Files"] = ["lfs", "ls-files", "--size"],
        ["LFS · Transfers"] = ["lfs", "status"],
        ["LFS · Tracking rules"] = ["lfs", "track"],
        ["LFS · Effective file rules | Relative file"] = ["check-attr", "filter", "merge", "diff", "--", "@"],
        ["LFS · Preview tracking | File pattern"] = ["lfs", "track", "--dry-run", "@"],
        ["LFS · Preview untracking | File pattern"] = ["lfs", "untrack", "--preview", "@"],
        ["LFS · Local storage and candidates"] = ["storage"],
        ["LFS · Fetch revision | Remote | Branch or revision"] = ["lfs", "fetch", "@", "#"],
        ["LFS · Restore cached content | Relative file"] = ["lfs", "checkout", "@"],
        ["LFS · Preview uploads | Remote | Branch"] = ["lfs", "push", "--dry-run", "@", "#"],
        ["LFS · Check local objects"] = ["lfs", "fsck", "--objects", "--dry-run"],
        ["LFS · Preview cache cleanup"] = ["lfs", "prune", "--dry-run", "--verbose"],
        ["LFS · Remove verified redundant objects"] = ["lfs", "prune", "--verify-remote"],
        ["LFS · Remove local hooks"] = ["lfs", "uninstall", "--local"],
        ["LFS · Track | File pattern"] = ["lfs", "track", "@"],
        ["LFS · Untrack | File pattern"] = ["lfs", "untrack", "@"],
        ["LFS · Download"] = ["lfs", "pull"],
        ["Perforce · Connection"] = ["info"],
        ["Perforce · Choose server | Server (host:port or ssl:host:port) | Username"] = ["server", "@", "#"],
        ["Perforce · Trust SSL server | Server (ssl:host:port) | Administrator-confirmed fingerprint"] = ["trust", "-i", "#"],
        ["Perforce · Sign in | Password"] = ["form", "login"],
        ["Perforce · Check sign-in"] = ["login", "-s"],
        ["Perforce · Workspace template | Workspace name"] = ["client", "-o", "@"],
        ["Perforce · Create or update workspace | Workspace form"] = ["form", "client"],
        ["Perforce · Select workspace | Workspace name"] = ["workspace", "@"],
        ["Perforce · Stream template | Stream path"] = ["stream", "-o", "@"],
        ["Perforce · Create or update stream | Stream form"] = ["form", "stream"],
        ["Perforce · Switch workspace stream | Stream path | Workspace"] = ["client", "-s", "-S", "@", "#"],
        ["Perforce · Browse depot | Depot pattern"] = ["files", "-m", "200", "@"],
        ["Perforce · Preview integration | Source | Target"] = ["integrate", "-n", "@", "#"],
        ["Perforce · Integrate | Source | Target"] = ["integrate", "@", "#"],
        ["Perforce · New changelist template"] = ["change", "-o"],
        ["Perforce · Create or update changelist | Changelist form"] = ["form", "change"],
        ["Perforce · Move file into changelist | Changelist | File"] = ["reopen", "-c", "@", "#"],
        ["Perforce · Add file | File"] = ["add", "@"],
        ["Perforce · Pending resolves"] = ["resolve", "-n"],
        ["Perforce · Compare revisions | Source revision | Target revision"] = ["diff2", "-du", "@", "#"],
        ["Perforce · Retrieve revision | File with revision"] = ["sync", "@"],
        ["Perforce · Describe change | Changelist"] = ["describe", "-s", "@"],
        ["Perforce · Depots"] = ["depots"],
        ["Perforce · Workspaces"] = ["clients", "-m", "100"],
        ["Perforce · Streams"] = ["streams", "-m", "100"],
        ["Perforce · Open files"] = ["opened"],
        ["Perforce · Changelists"] = ["changes", "-m", "100"],
        ["Perforce · File history | File"] = ["filelog", "-m", "50", "@"],
        ["Perforce · Preview sync"] = ["sync", "-n"],
        ["Perforce · Sync file | File"] = ["sync", "@"],
        ["Perforce · Open for edit | File"] = ["edit", "@"],
        ["Perforce · Preview reconcile"] = ["reconcile", "-n"],
        ["Perforce · Reconcile file | File"] = ["reconcile", "@"],
        ["Perforce · Shelve | Changelist"] = ["shelve", "-c", "@"],
        ["Perforce · Unshelve | Changelist"] = ["unshelve", "-s", "@"],
    };

    internal static string Redact(string value) =>
        Regex.Replace(value, @"(https?://)[^/\s]+@", "$1[hidden]@", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
            TimeSpan.FromSeconds(1));

    internal static async Task<object> RunAsync(JsonElement message, PerforceClient client, CancellationToken token)
    {
        var name = message.GetProperty("name").GetString()!;
        var repo = message.GetProperty("repo").GetString()!;
        var value = message.GetProperty("value").GetString()!;
        if (!Path.IsPathFullyQualified(repo) || !Directory.Exists(repo) || !Operations.TryGetValue(name, out var template))
        {
            throw new InvalidOperationException("Choose a valid workspace and action.");
        }

        if (template[0] == "form")
        {
            var submitted = await client.SendFormAsync(template[1], value, repo, token).ConfigureAwait(false);
            return new { code = submitted.ExitCode, output = submitted.StdOut + submitted.StdErr };
        }

        var other = message.TryGetProperty("other", out var extra) ? extra.GetString()! : "";
        static bool Invalid(string field) => string.IsNullOrWhiteSpace(field) || field.StartsWith('-') ||
            field.Contains("::", StringComparison.Ordinal) || field.Any(char.IsControl);
        if ((template.Contains("@") && Invalid(value)) || (template.Contains("#") && Invalid(other)))
        {
            throw new InvalidOperationException("A single non-option value is required.");
        }

        var args = template.Select(v => v switch { "@" => value, "#" => other, _ => v }).ToArray();
        if (args[0] == "server")
        {
            if (!Regex.IsMatch(value, @"\A(?:ssl:)?(?:[A-Za-z0-9][A-Za-z0-9.-]*|\[[A-Fa-f0-9:]+\]):[0-9]{1,5}\z",
                RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1)) ||
                !ushort.TryParse(value.AsSpan(value.LastIndexOf(':') + 1), out var port) || port == 0 ||
                other.Any(char.IsWhiteSpace))
            {
                throw new InvalidOperationException("Enter a server such as ssl:studio.example:1666 and a Perforce username.");
            }

            client.SelectServer(repo, value, other);
            return new { code = 0, output = $"Using {value} as {other} for {repo} in this window. Check Connection, sign in and select your workspace." };
        }

        if (args[0] == "trust")
        {
            if (!value.StartsWith("ssl:", StringComparison.Ordinal) || client.SelectedServer(repo) != value ||
                !Regex.IsMatch(other, @"\A(?:[A-Fa-f0-9]{2}:){19}(?:(?:[A-Fa-f0-9]{2}:){12})?[A-Fa-f0-9]{2}\z",
                    RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1)))
            {
                throw new InvalidOperationException("Repeat the selected SSL server and enter its administrator-confirmed fingerprint.");
            }

            // Ask the client without accepting. Never replace existing trust or infer approval from server output.
            var probe = await client.RunAsync(["trust", "-n"], repo, token).ConfigureAwait(false);
            var notice = (probe.StdOut + probe.StdErr).TrimEnd();
            if (!notice.Contains("is not known.", StringComparison.Ordinal) ||
                !notice.EndsWith("That fingerprint is " + other, StringComparison.OrdinalIgnoreCase))
            {
                return new { code = 1, output = "Trust unchanged. Check Connection and verify the server and fingerprint with your administrator." };
            }
        }

        if (args[0] == "storage")
        {
            return Storage(repo, token);
        }

        if (args[0] == "workspace")
        {
            var check = await client.RunAsync(["-c", value, "-ztag", "info"], repo, token).ConfigureAwait(false);
            var info = P4Tagged.First(check.StdOut);
            if (!check.Succeeded || info?.Value("clientName") != value || info.Value("clientRoot") is not { } clientRoot ||
                !Path.IsPathFullyQualified(clientRoot) || Path.GetRelativePath(clientRoot, repo) != ".")
            {
                throw new InvalidOperationException("Choose the root folder of the selected Perforce workspace.");
            }

            client.SelectWorkspace(repo, value);
            return new { code = 0, output = $"Using {value} in this window for {repo}." };
        }

        if (args[0] == "clone")
        {
            PathSafety.EnsureUnder(repo, other);
        }

        if (args[0] is "clone" or "remote" && (Redact(value) != value || Redact(other) != other))
        {
            throw new InvalidOperationException("Use a credential manager instead of placing credentials in a URL.");
        }

        if (args[0] == "fetch" && !value.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.'))
        {
            throw new InvalidOperationException("Select a configured remote name.");
        }
        if (name.StartsWith("Perforce", StringComparison.Ordinal))
        {
            var p4 = await client.RunAsync(args, repo, token).ConfigureAwait(false);
            return new { code = p4.ExitCode, output = p4.StdOut + p4.StdErr };
        }

        var git = new GitProcess(environment: new Dictionary<string, string?>
        {
            ["GIT_TERMINAL_PROMPT"] = "0",
            ["GIT_LITERAL_PATHSPECS"] = "1",
        });
        if (args is ["lfs", "track" or "untrack", _, ..])
        {
            return await EditTrackingAsync(git, repo, args, token).ConfigureAwait(false);
        }

        if (args[0] == "status")
        {
            var status = await git.RunAsync(["status", "--porcelain=v1", "-z", "--branch", "--no-renames"], repo, token)
                .ConfigureAwait(false);
            var entries = status.StdOut.Split('\0', StringSplitOptions.RemoveEmptyEntries);
            var changes = entries.Where(s => s.Length >= 4 && !s.StartsWith("##", StringComparison.Ordinal))
                .Select(s => new
                {
                    path = s[3..],
                    status = s[..2],
                    conflict = s[..2] is "DD" or "AU" or "UD" or "UA" or "DU" or "AA" or "UU",
                    staged = s[0] is not (' ' or '?' or 'U'),
                    modified = s[1] != ' ',
                });
            return new { code = status.ExitCode, output = string.Join('\n', entries) + status.StdErr, changes };
        }

        var result = await git.RunAsync(args, repo, token).ConfigureAwait(false);
        return new { code = result.ExitCode, output = Redact(result.StdOut + result.StdErr) };
    }

    // Git LFS normally rewrites a matching pattern in place, even if the line
    // belongs to the semantic driver. Keep separate rules for filter and merge.
    private static async Task<object> EditTrackingAsync(GitProcess git, string repo, string[] args, CancellationToken token)
    {
        var root = await git.RunAsync(["rev-parse", "--show-prefix"], repo, token).ConfigureAwait(false);
        if (!root.Succeeded || root.StdOut.TrimEnd('\r', '\n').Length != 0)
        {
            throw new InvalidOperationException("Choose the repository root to manage tracking rules.");
        }

        var file = PathSafety.EnsureUnder(repo, ".gitattributes");
        if (new FileInfo(file).LinkTarget is not null)
        {
            throw new InvalidDataException("Tracking rules must be a regular file.");
        }

        var bytes = File.Exists(file) ? File.ReadAllBytes(file) : [];
        var text = new UTF8Encoding(false, true).GetString(bytes);
        var pattern = args[^1];
        var track = args[1] == "track";
        var preview = args.Length == 4;
        var rule = pattern + " filter=lfs diff=lfs merge=lfs -text";
        var begin = text.IndexOf(GitAttributesBlock.BeginMarker, StringComparison.Ordinal);
        var end = text.IndexOf(GitAttributesBlock.EndMarker, StringComparison.Ordinal);
        if (begin >= 0 && (end < begin || !GitAttributesBlock.ContainsBlock(text)))
        {
            throw new InvalidDataException("Repair the DAWMerge attributes block before editing tracking.");
        }

        var managed = begin >= 0 && text[begin..end].Split('\n').Any(line =>
            line.StartsWith(pattern + " ", StringComparison.Ordinal));
        if (!managed)
        {
            if (!track && preview)
            {
                var matching = text.Split('\n').Where(line => line.StartsWith(pattern + " ", StringComparison.Ordinal));
                return new { code = 0, output = "Matching rules (no files changed)\n" + string.Join('\n', matching) };
            }

            var result = await git.RunAsync(args, repo, token).ConfigureAwait(false);
            return new { code = result.ExitCode, output = Redact(result.StdOut + result.StdErr) };
        }

        var installed = await git.RunAsync(["lfs", "version"], repo, token).ConfigureAwait(false);
        if (!installed.Succeeded)
        {
            throw new InvalidOperationException("Install Git LFS before editing tracking rules.");
        }

        var unmanaged = GitAttributesBlock.Remove(text).Content;
        var matches = unmanaged.Split('\n').Select(line => line.TrimEnd('\r')).Where(line =>
            line.StartsWith(pattern + " ", StringComparison.Ordinal) || line.StartsWith(pattern + "\t", StringComparison.Ordinal)).ToArray();
        if (matches.Length > 1 || (matches.Length == 1 && matches[0] != rule))
        {
            throw new InvalidOperationException("Custom rules for this pattern need review. No attributes were changed.");
        }

        if (track == (matches.Length == 1))
        {
            return new { code = 0, output = "Tracking already matches the requested state." };
        }

        var newline = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var updated = track ? text.Insert(begin, rule + newline) :
            string.Join('\n', text.Split('\n').Where(line => line.TrimEnd('\r') != rule));
        if (!preview)
        {
            token.ThrowIfCancellationRequested();
            if (!File.ReadAllBytes(file).AsSpan().SequenceEqual(bytes))
            {
                throw new IOException("Tracking rules changed. Preview again.");
            }

            AtomicFile.WriteAllText(file, updated);
        }

        return new { code = 0, output = (preview ? "Preview only" : "Updated .gitattributes") +
            " · DAWMerge driver preserved\n" + (track ? "+ " : "- ") + rule };
    }

    private static object Storage(string repo, CancellationToken token)
    {
        var cache = LargeFiles.MediaDirectory(repo, token);
        var options = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint };
        long bytes = 0;
        if (Directory.Exists(cache))
        {
            foreach (var file in new DirectoryInfo(cache).EnumerateFiles("*", options))
            {
                token.ThrowIfCancellationRequested();
                bytes += file.Length;
            }
        }

        var files = new GitProcess().Run(["ls-files", "-z", "--cached", "--others", "--exclude-standard"], repo);
        if (!files.Succeeded)
        {
            throw new InvalidOperationException(files.StdErr);
        }

        var suggestions = new List<string>();
        foreach (var relative in files.StdOut.Split('\0', StringSplitOptions.RemoveEmptyEntries))
        {
            token.ThrowIfCancellationRequested();
            var info = new FileInfo(PathSafety.EnsureUnder(repo, relative));
            if (info.Exists && (info.Length >= 10 * 1024 * 1024 ||
                info.Extension.ToLowerInvariant() is ".wav" or ".aif" or ".aiff" or ".flac"))
            {
                suggestions.Add($"{info.Length:N0} bytes   {relative}");
            }
        }

        return new { code = 0, output = $"Local cache {bytes:N0} bytes · Remote usage unavailable\nCheck effective rules before tracking\n" +
            string.Join('\n', suggestions) };
    }
}
