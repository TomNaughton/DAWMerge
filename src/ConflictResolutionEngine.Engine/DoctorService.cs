using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;
using ConflictResolutionEngine.Audio.Stems;
using ConflictResolutionEngine.Core.Config;
using ConflictResolutionEngine.Core.State;
using ConflictResolutionEngine.Formats;
using ConflictResolutionEngine.PluginState.Clap;

namespace ConflictResolutionEngine.Engine;

/// <summary>
/// Diagnostics for <c>dawmerge doctor</c>: runtime, git, p4, adapters/state directory, config,
/// stems, plugins and stored merge states. Each check reports <see cref="DoctorStatus.Ok"/>,
/// <see cref="DoctorStatus.Warn"/> or <see cref="DoctorStatus.Fail"/> with a detail line that never
/// contains project contents, state blob bytes or environment dumps.
/// </summary>
public sealed class DoctorService
{
    private readonly AdapterRegistry _registry;
    private readonly ClapPluginCatalog _catalog;
    private readonly string _toolVersion;

    public DoctorService(AdapterRegistry? registry = null, ClapPluginCatalog? catalog = null, string? toolVersion = null)
    {
        _registry = registry ?? AdapterRegistry.CreateDefault();
        _catalog = catalog ?? ClapPluginCatalog.Default;
        _toolVersion = string.IsNullOrWhiteSpace(toolVersion) ? ResolveToolVersion() : toolVersion;
    }

    /// <summary>Convenience overload for library use: no git/p4 probes, structural state-directory fallback.</summary>
    public DoctorReport Run(string repoRoot, DawmergeConfig config)
    {
        ArgumentNullException.ThrowIfNull(repoRoot);
        ArgumentNullException.ThrowIfNull(config);
        return Run(new DoctorRequest(repoRoot, config));
    }

    public DoctorReport Run(DoctorRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(request.RepoRoot))
        {
            throw new ArgumentException("Repository root must not be empty.", nameof(request));
        }

        var repoRoot = Path.GetFullPath(request.RepoRoot);
        var stateDirectory = ResolveStateDirectory(repoRoot, request.StateDirectory);
        var checks = new List<DoctorCheck>(8)
        {
            CheckRuntime(),
            CheckGit(request, repoRoot),
            CheckP4(request),
            CheckAdapters(stateDirectory, repoRoot),
            CheckConfig(request),
            CheckStems(repoRoot),
            CheckPlugins(request),
            CheckStates(stateDirectory),
        };
        return new DoctorReport(checks);
    }

    private static string ResolveStateDirectory(string repoRoot, string? explicitDirectory)
    {
        return string.IsNullOrWhiteSpace(explicitDirectory)
            ? StateLocationResolver.Resolve(repoRoot)
            : Path.GetFullPath(explicitDirectory);
    }

    private DoctorCheck CheckRuntime()
    {
        var detail = string.Create(
            CultureInfo.InvariantCulture,
            $"dawmerge {_toolVersion}; {RuntimeInformation.FrameworkDescription}; {RuntimeInformation.OSDescription}");
        return new DoctorCheck("runtime", DoctorStatus.Ok, detail);
    }

    private static DoctorCheck CheckGit(DoctorRequest request, string repoRoot)
    {
        var info = request.Git;
        if (info is null)
        {
            return new DoctorCheck("git", DoctorStatus.Warn, "git probe was not supplied.");
        }

        if (!info.Available)
        {
            return new DoctorCheck("git", DoctorStatus.Warn, "git is not available on PATH.");
        }

        var version = string.IsNullOrWhiteSpace(info.Version) ? "git" : info.Version!;
        if (!info.InsideWorkTree)
        {
            return new DoctorCheck("git", DoctorStatus.Warn, $"{version}; '{repoRoot}' is not inside a Git work tree.");
        }

        var problems = new List<string>();
        if (!info.AttributesBlockPresent)
        {
            problems.Add(".gitattributes has no dawmerge block (run 'dawmerge git install')");
        }

        if (string.IsNullOrWhiteSpace(info.DriverCommand))
        {
            problems.Add("merge.dawmerge.driver is not configured (run 'dawmerge git install')");
        }
        else if (!string.IsNullOrWhiteSpace(request.ExecutablePath)
            && !DriverPointsAt(info.DriverCommand!, request.ExecutablePath!))
        {
            problems.Add($"merge.dawmerge.driver does not point at '{request.ExecutablePath}'");
        }

        if (problems.Count > 0)
        {
            return new DoctorCheck("git", DoctorStatus.Warn, $"{version}; " + string.Join("; ", problems));
        }

        return new DoctorCheck("git", DoctorStatus.Ok, $"{version}; .gitattributes block present; merge.dawmerge.driver configured");
    }

    private static bool DriverPointsAt(string driverCommand, string executablePath)
    {
        var normalizedDriver = driverCommand.Replace('\\', '/');
        var normalizedExecutable = executablePath.Replace('\\', '/');
        return normalizedDriver.Contains(normalizedExecutable, StringComparison.OrdinalIgnoreCase);
    }

    private static DoctorCheck CheckP4(DoctorRequest request)
    {
        var info = request.P4;
        if (info is null)
        {
            return new DoctorCheck("p4", DoctorStatus.Ok, "p4 was not probed (optional).");
        }

        if (!info.Available)
        {
            return new DoctorCheck("p4", DoctorStatus.Ok, "p4 is not available (optional).");
        }

        return new DoctorCheck(
            "p4",
            DoctorStatus.Ok,
            string.IsNullOrWhiteSpace(info.Version) ? "p4 is available." : info.Version!);
    }
    private DoctorCheck CheckAdapters(string stateDirectory, string repoRoot)
    {
        var formatIds = _registry.Adapters
            .Select(static adapter => adapter.FormatId)
            .OrderBy(static id => id, StringComparer.Ordinal)
            .ToList();
        var detail = $"adapters: {string.Join(", ", formatIds)}; state directory '{stateDirectory}'";
        string? writeError = null;
        try
        {
            Directory.CreateDirectory(stateDirectory);
            var probe = Path.Combine(
                stateDirectory,
                ".dawmerge-doctor-" + Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture) + ".tmp");
            File.WriteAllBytes(probe, []);
            File.Delete(probe);
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or NotSupportedException
            or ArgumentException)
        {
            writeError = exception.Message;
        }

        if (writeError is not null)
        {
            return new DoctorCheck("adapters", DoctorStatus.Fail, detail + " is not writable: " + writeError);
        }

        var gitDirectory = StateLocationResolver.TryFindGitDirectory(repoRoot);
        var stateInsideGitDirectory = !string.IsNullOrWhiteSpace(gitDirectory) && IsUnder(gitDirectory, stateDirectory);
        if (IsUnder(repoRoot, stateDirectory) && !stateInsideGitDirectory && !GitIgnoreCoversDawmerge(repoRoot))
        {
            return new DoctorCheck(
                "adapters",
                DoctorStatus.Warn,
                detail + " writable; .gitignore is missing the .dawmerge/ ignore rules");
        }

        return new DoctorCheck("adapters", DoctorStatus.Ok, detail + " writable");
    }

    private static bool IsUnder(string root, string path)
    {
        var relative = Path.GetRelativePath(root, path);
        return !relative.StartsWith("..", StringComparison.Ordinal) && !Path.IsPathRooted(relative);
    }

    private static bool GitIgnoreCoversDawmerge(string repoRoot)
    {
        var ignorePath = Path.Combine(repoRoot, ".gitignore");
        if (!File.Exists(ignorePath))
        {
            return false;
        }

        try
        {
            foreach (var line in File.ReadLines(ignorePath))
            {
                if (line.Trim().StartsWith(".dawmerge", StringComparison.Ordinal))
                {
                    return true;
                }
            }
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }

        return false;
    }

    private static DoctorCheck CheckConfig(DoctorRequest request)
    {
        if (!string.IsNullOrWhiteSpace(request.ConfigError))
        {
            return new DoctorCheck("config", DoctorStatus.Fail, request.ConfigError!);
        }

        var warnings = request.ConfigWarnings ?? [];
        var source = string.IsNullOrWhiteSpace(request.ConfigFilePath) ? "(defaults)" : request.ConfigFilePath!;
        var detail = string.Create(
            CultureInfo.InvariantCulture,
            $"config: {source}; plugin probe: {request.Config.PluginProbe.Mode.ToString().ToLowerInvariant()}; audio mode: {request.Config.Audio.Mode}");
        if (warnings.Count > 0)
        {
            var summary = string.Join("; ", warnings.Take(3));
            if (warnings.Count > 3)
            {
                summary += string.Create(CultureInfo.InvariantCulture, $"; +{warnings.Count - 3} more");
            }

            return new DoctorCheck("config", DoctorStatus.Warn, $"{detail}; warnings: {summary}");
        }

        return new DoctorCheck("config", DoctorStatus.Ok, detail);
    }

    private static DoctorCheck CheckStems(string repoRoot)
    {
        var store = new StemStore(repoRoot);
        if (!File.Exists(store.ManifestPath))
        {
            return new DoctorCheck("stems", DoctorStatus.Ok, "no stem manifest.");
        }

        StemManifest manifest;
        try
        {
            manifest = store.LoadManifest();
        }
        catch (InvalidOperationException exception)
        {
            return new DoctorCheck("stems", DoctorStatus.Fail, exception.Message);
        }

        var gc = store.Gc(dryRun: true);
        var detail = string.Create(
            CultureInfo.InvariantCulture,
            $"entries: {manifest.Entries.Count}; missing blobs: {gc.MissingBlobs.Count}; unreferenced blobs: {gc.DeletedBlobs.Count}");
        return gc.MissingBlobs.Count > 0 || gc.DeletedBlobs.Count > 0
            ? new DoctorCheck("stems", DoctorStatus.Warn, detail)
            : new DoctorCheck("stems", DoctorStatus.Ok, detail);
    }
    private DoctorCheck CheckPlugins(DoctorRequest request)
    {
        var config = request.Config.PluginProbe;
        if (config.Mode == PluginProbeMode.Off && config.AllowedPlugins.Count == 0 && config.Bindings.Count == 0)
        {
            return new DoctorCheck("plugins", DoctorStatus.Ok, "plugin probe is off (default); no plugins allowlisted.");
        }

        var catalog = request.PluginCatalog ?? _catalog;
        var existingRoots = 0;
        foreach (var root in catalog.Roots)
        {
            if (!string.IsNullOrWhiteSpace(root) && Directory.Exists(root))
            {
                existingRoots++;
            }
        }

        var failures = new List<string>();
        var warnings = new List<string>();
        var pathEntries = 0;
        foreach (var entry in config.AllowedPlugins)
        {
            if (string.IsNullOrWhiteSpace(entry) || !Path.IsPathFullyQualified(entry))
            {
                continue;
            }

            pathEntries++;
            CheckPluginPath(catalog, entry.Trim(), "allowlist", failures, warnings);
        }

        foreach (var binding in config.Bindings)
        {
            var binaryPath = binding.BinaryPath;
            if (string.IsNullOrWhiteSpace(binaryPath) || !Path.IsPathFullyQualified(binaryPath))
            {
                continue;
            }

            pathEntries++;
            CheckPluginPath(catalog, binaryPath.Trim(), "binding '" + binding.DeviceMatch + "'", failures, warnings);
        }

        if (config.Mode == PluginProbeMode.Allowlist && existingRoots == 0)
        {
            warnings.Add("no CLAP plugin roots exist");
        }

        var detail = string.Create(
            CultureInfo.InvariantCulture,
            $"probe: {config.Mode.ToString().ToLowerInvariant()}; roots: {existingRoots}/{catalog.Roots.Count} exist; allowlisted entries: {config.AllowedPlugins.Count}; bindings: {config.Bindings.Count}; path entries checked: {pathEntries}");
        if (failures.Count > 0)
        {
            return new DoctorCheck("plugins", DoctorStatus.Fail, detail + "; " + string.Join("; ", failures));
        }

        if (warnings.Count > 0)
        {
            return new DoctorCheck("plugins", DoctorStatus.Warn, detail + "; " + string.Join("; ", warnings));
        }

        return new DoctorCheck("plugins", DoctorStatus.Ok, detail);
    }

    private static void CheckPluginPath(
        ClapPluginCatalog catalog,
        string path,
        string label,
        List<string> failures,
        List<string> warnings)
    {
        if (!catalog.TryResolveAllowedPath(path, out _, out _))
        {
            failures.Add($"{label} path '{path}' is outside the allowed CLAP plugin roots");
            return;
        }

        if (!File.Exists(path))
        {
            warnings.Add($"{label} path '{path}' does not exist");
        }
    }

    private static DoctorCheck CheckStates(string stateDirectory)
    {
        var store = new MergeStateStore(stateDirectory);
        var states = store.List();
        if (states.Count == 0)
        {
            return new DoctorCheck("states", DoctorStatus.Ok, $"no merge states under '{stateDirectory}'.");
        }

        long inputBytes = 0;
        foreach (var state in states)
        {
            inputBytes += DirectorySize(store.StateDirectoryFor(state.Id));
        }

        var oldest = states[^1].CreatedAtUtc.ToString("O", CultureInfo.InvariantCulture);
        var detail = string.Create(
            CultureInfo.InvariantCulture,
            $"states: {states.Count}; stored bytes: {inputBytes}; oldest: {oldest}");
        return new DoctorCheck("states", DoctorStatus.Ok, detail);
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

    private static string ResolveToolVersion()
    {
        var assembly = typeof(DoctorService).Assembly;
        var informational = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (!string.IsNullOrWhiteSpace(informational))
        {
            return informational;
        }

        return assembly.GetName().Version?.ToString() ?? "0.0.0";
    }
}
