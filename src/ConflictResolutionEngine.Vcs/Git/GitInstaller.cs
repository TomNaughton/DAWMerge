using ConflictResolutionEngine.Native.Io;

namespace ConflictResolutionEngine.Vcs.Git;

/// <summary>
/// Installs, removes and inspects the Git integration: a managed <c>.gitattributes</c> block plus
/// <c>merge.dawmerge.{name,driver}</c> and <c>diff.dawmerge.textconv</c>. Local installs target one
/// repository; <c>--global</c> targets <c>core.attributesFile</c> (default
/// <c>~/.config/git/attributes</c>) and the global Git configuration.
/// </summary>
public sealed class GitInstaller
{
    public const string NameConfigKey = "merge.dawmerge.name";
    public const string DriverConfigKey = "merge.dawmerge.driver";
    public const string TextConvConfigKey = "diff.dawmerge.textconv";
    public const string MergeDriverDisplayName = "dawmerge semantic three-way merge";

    private readonly GitProcess _git;

    public GitInstaller(GitProcess? git = null)
    {
        _git = git ?? new GitProcess();
    }

    public async Task<GitInstallReport> InstallAsync(
        GitInstallOptions options,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        var repoRoot = await ValidateScopeAsync(options, cancellationToken).ConfigureAwait(false);
        var executable = ResolveExecutablePath(options.DawmergeExecutablePath);
        var attributesPath = await ResolveAttributesPathAsync(options, repoRoot, cancellationToken).ConfigureAwait(false);
        WriteAttributes(attributesPath, options.OpaqueGlobs, out var blockAdded, out var warnings);

        var driverCommand = BuildDriverCommand(executable, repoRoot);
        var textConvCommand = BuildTextConvCommand(executable);
        var keys = new List<string>(3);
        var name = MergeDriverDisplayName;
        await SetConfigAsync(options.Global, repoRoot, NameConfigKey, name, cancellationToken).ConfigureAwait(false);
        keys.Add(NameConfigKey);
        await SetConfigAsync(options.Global, repoRoot, DriverConfigKey, driverCommand, cancellationToken).ConfigureAwait(false);
        keys.Add(DriverConfigKey);
        await SetConfigAsync(options.Global, repoRoot, TextConvConfigKey, textConvCommand, cancellationToken).ConfigureAwait(false);
        keys.Add(TextConvConfigKey);
        return new GitInstallReport(attributesPath, blockAdded, keys, warnings);
    }

    public async Task<GitInstallReport> UninstallAsync(
        GitInstallOptions options,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        var repoRoot = await ValidateScopeAsync(options, cancellationToken).ConfigureAwait(false);
        var attributesPath = await ResolveAttributesPathAsync(options, repoRoot, cancellationToken).ConfigureAwait(false);
        var blockRemoved = false;
        if (File.Exists(attributesPath))
        {
            var existing = File.ReadAllText(attributesPath);
            var edit = GitAttributesBlock.Remove(existing);
            blockRemoved = edit.Changed;
            if (edit.Changed)
            {
                AtomicFile.WriteAllText(attributesPath, edit.Content);
            }
        }

        var keys = new List<string>(3);
        foreach (var key in new[] { NameConfigKey, DriverConfigKey, TextConvConfigKey })
        {
            var arguments = new List<string>
            {
                "config",
                options.Global ? "--global" : "--local",
                "--unset-all",
                key,
            };
            _ = await _git.RunAsync(arguments, options.Global ? null : repoRoot, cancellationToken).ConfigureAwait(false);
            keys.Add(key);
        }

        return new GitInstallReport(attributesPath, blockRemoved, keys, []);
    }

    public async Task<GitInstallStatus> GetStatusAsync(
        bool global,
        string? repoRoot,
        CancellationToken cancellationToken = default)
    {
        var options = new GitInstallOptions(repoRoot, global, null, null);
        var resolvedRoot = await ValidateScopeAsync(options, cancellationToken).ConfigureAwait(false);
        var attributesPath = await ResolveAttributesPathAsync(options, resolvedRoot, cancellationToken).ConfigureAwait(false);
        var existing = File.Exists(attributesPath) ? File.ReadAllText(attributesPath) : null;
        var name = await GetConfigAsync(global, resolvedRoot, NameConfigKey, cancellationToken).ConfigureAwait(false);
        var driver = await GetConfigAsync(global, resolvedRoot, DriverConfigKey, cancellationToken).ConfigureAwait(false);
        var textConv = await GetConfigAsync(global, resolvedRoot, TextConvConfigKey, cancellationToken).ConfigureAwait(false);
        return new GitInstallStatus(
            global,
            resolvedRoot,
            attributesPath,
            GitAttributesBlock.ContainsBlock(existing),
            name,
            driver,
            textConv,
            []);
    }

    private async Task<string?> ValidateScopeAsync(GitInstallOptions options, CancellationToken cancellationToken)
    {
        string? repoRoot = null;
        if (!options.Global)
        {
            if (string.IsNullOrWhiteSpace(options.RepoRoot))
            {
                throw new InvalidOperationException("A repository root is required for a local Git integration.");
            }

            repoRoot = Path.GetFullPath(options.RepoRoot);
            var probe = await _git
                .RunAsync(["rev-parse", "--is-inside-work-tree"], repoRoot, cancellationToken)
                .ConfigureAwait(false);
            if (!probe.Succeeded || !string.Equals(probe.StdOut.Trim(), "true", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException($"'{repoRoot}' is not a Git worktree: {probe.StdErr.Trim()}");
            }
        }
        else if (!string.IsNullOrWhiteSpace(options.RepoRoot))
        {
            repoRoot = Path.GetFullPath(options.RepoRoot);
        }

        return repoRoot;
    }

    private static string ResolveExecutablePath(string? explicitPath)
    {
        var path = explicitPath ?? Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(path))
        {
            throw new InvalidOperationException("Could not determine the dawmerge executable path.");
        }

        return ToForwardSlashes(Path.GetFullPath(path));
    }

    private static string BuildDriverCommand(string executable, string? repoRoot)
    {
        var repoPart = string.IsNullOrWhiteSpace(repoRoot)
            ? string.Empty
            : $" --repo \"{ToForwardSlashes(repoRoot)}\"";
        return $"\"{executable}\" merge-driver{repoPart} %O %A %B %L %P";
    }

    private static string BuildTextConvCommand(string executable)
    {
        return $"\"{executable}\" textconv";
    }

    private static void WriteAttributes(
        string path,
        IReadOnlyList<string>? opaqueGlobs,
        out bool blockAdded,
        out IReadOnlyList<string> warnings)
    {
        var existing = File.Exists(path) ? File.ReadAllText(path) : string.Empty;
        var edit = GitAttributesBlock.Upsert(existing, GitAttributesBlock.DefaultPatterns, opaqueGlobs);
        blockAdded = edit.Changed;
        warnings = edit.Warnings;
        if (!edit.Changed && File.Exists(path))
        {
            return;
        }

        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        AtomicFile.WriteAllText(path, edit.Content);
    }

    private async Task SetConfigAsync(
        bool global,
        string? repoRoot,
        string key,
        string value,
        CancellationToken cancellationToken)
    {
        var arguments = new List<string>
        {
            "config",
            global ? "--global" : "--local",
            "--replace-all",
            key,
            value,
        };
        var result = await _git
            .RunAsync(arguments, global ? null : repoRoot, cancellationToken)
            .ConfigureAwait(false);
        if (!result.Succeeded)
        {
            throw new InvalidOperationException($"git config failed for '{key}': {result.StdErr.Trim()}");
        }
    }

    private async Task<string?> GetConfigAsync(
        bool global,
        string? repoRoot,
        string key,
        CancellationToken cancellationToken)
    {
        var arguments = new List<string>
        {
            "config",
            global ? "--global" : "--local",
            "--get",
            key,
        };
        var result = await _git
            .RunAsync(arguments, global ? null : repoRoot, cancellationToken)
            .ConfigureAwait(false);
        if (!result.Succeeded)
        {
            return null;
        }

        var value = result.StdOut.Trim();
        return value.Length == 0 ? null : value;
    }

    private async Task<string> ResolveAttributesPathAsync(
        GitInstallOptions options,
        string? repoRoot,
        CancellationToken cancellationToken)
    {
        if (!options.Global)
        {
            if (string.IsNullOrWhiteSpace(repoRoot))
            {
                throw new InvalidOperationException("A repository root is required for a local Git integration.");
            }

            return Path.Combine(repoRoot, ".gitattributes");
        }

        var configured = await GetConfigAsync(true, null, "core.attributesFile", cancellationToken).ConfigureAwait(false);
        if (!string.IsNullOrWhiteSpace(configured))
        {
            return Path.GetFullPath(ExpandHome(configured, _git.HomeDirectory));
        }

        var home = _git.HomeDirectory;
        if (string.IsNullOrWhiteSpace(home))
        {
            throw new InvalidOperationException("Could not determine the home directory for the global Git attributes file.");
        }

        return Path.GetFullPath(Path.Combine(home, ".config", "git", "attributes"));
    }

    private static string ExpandHome(string value, string? home)
    {
        if (string.IsNullOrWhiteSpace(home))
        {
            return value;
        }

        if (string.Equals(value, "~", StringComparison.Ordinal))
        {
            return home;
        }

        if (value.StartsWith("~/", StringComparison.Ordinal) || value.StartsWith("~\\", StringComparison.Ordinal))
        {
            return Path.Combine(home, value[2..]);
        }

        return value;
    }

    private static string ToForwardSlashes(string path)
    {
        return path.Replace('\\', '/');
    }
}