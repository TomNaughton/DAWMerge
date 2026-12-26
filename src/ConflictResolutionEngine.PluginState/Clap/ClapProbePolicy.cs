using ConflictResolutionEngine.Core.Abstractions;
using ConflictResolutionEngine.Core.Config;

namespace ConflictResolutionEngine.PluginState.Clap;

/// <summary>
/// Allowlist policy for the CLAP probe: off by default; allowlisting requires
/// <see cref="PluginProbeMode.Allowlist"/>, a CLAP identity or a matching binding, and an
/// <c>allowedPlugins</c> entry that matches the plugin id or the binary path. Every binary must
/// resolve inside an OS plugin root and outside any Git work tree. Bindings map devices whose
/// lifted identity lacks a binary path (for example a DAWproject <c>ClapPlugin</c>) to an
/// allowlistable binary. <c>DAWMERGE_PLUGIN_PROBE=1</c> only flips the mode; it never widens the
/// allowlist.
/// </summary>
public static class ClapProbePolicy
{
    /// <summary>True when <paramref name="identity"/> names an allowlisted CLAP plugin (no filesystem check).</summary>
    public static bool IsAllowed(PluginIdentity? identity, PluginProbeConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        if (config.Mode != PluginProbeMode.Allowlist)
        {
            return false;
        }

        if (identity is null || identity.Format != PluginFormat.Clap)
        {
            return false;
        }

        return IsAllowedCore(identity.Id, DerivePluginId(identity.Id), ExtractBinaryPath(identity.Id), config);
    }

    /// <summary>
    /// Same as <see cref="IsAllowed(PluginIdentity?, PluginProbeConfig)"/> plus: when the identity
    /// carries a binary path it must resolve inside <paramref name="catalog"/>.
    /// </summary>
    public static bool IsAllowed(PluginIdentity? identity, PluginProbeConfig config, ClapPluginCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(catalog);
        if (!IsAllowed(identity, config))
        {
            return false;
        }

        var binaryPath = identity is null ? null : ExtractBinaryPath(identity.Id);
        return binaryPath is null || catalog.IsInAllowedRoot(binaryPath);
    }

    /// <summary>
    /// Resolves the probe target for one plugin-state merge request: a matching binding or a CLAP
    /// identity with a binary path, an allowlist match and an allowed root. Returns <c>null</c>
    /// whenever the probe is off, not allowed or has no usable binary.
    /// </summary>
    public static ClapProbeTarget? ResolveTarget(
        PluginStateMergeRequest request,
        PluginProbeConfig config,
        ClapPluginCatalog? catalog = null)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(config);
        if (config.Mode != PluginProbeMode.Allowlist || !request.ProbeAllowed)
        {
            return null;
        }

        catalog ??= ClapPluginCatalog.Default;
        var identity = request.Identity;
        var binding = FindBinding(request.DisplayPath, config.Bindings);
        if (binding is null && (identity is null || identity.Format != PluginFormat.Clap))
        {
            return null;
        }

        var binaryPath = binding?.BinaryPath ?? ExtractBinaryPath(identity?.Id);
        if (string.IsNullOrWhiteSpace(binaryPath))
        {
            return null;
        }

        var pluginId = string.IsNullOrWhiteSpace(binding?.PluginId) ? null : binding!.PluginId;
        var candidateId = pluginId ?? identity?.Id;
        var candidateName = pluginId ?? DerivePluginId(identity?.Id);
        if (!catalog.TryResolveAllowedPath(binaryPath, out var resolvedPath, out var allowedRoot))
        {
            return null;
        }

        if (!IsAllowedCore(candidateId, candidateName, resolvedPath, config))
        {
            return null;
        }

        var timeoutMs = config.TimeoutSeconds > int.MaxValue / 1000
            ? int.MaxValue
            : config.TimeoutSeconds * 1000;
        return new ClapProbeTarget(resolvedPath, allowedRoot, pluginId, timeoutMs);
    }

    /// <summary>True when <paramref name="path"/> or any of its ancestors is a Git work tree (contains <c>.git</c>).</summary>
    public static bool IsInsideGitWorkTree(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(path);
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return true;
        }

        var directory = File.Exists(fullPath) || !Directory.Exists(fullPath)
            ? Path.GetDirectoryName(fullPath)
            : fullPath;
        while (!string.IsNullOrEmpty(directory))
        {
            var marker = Path.Combine(directory, ".git");
            if (File.Exists(marker) || Directory.Exists(marker))
            {
                return true;
            }

            directory = Path.GetDirectoryName(directory);
        }

        return false;
    }

    private static bool IsAllowedCore(string? fullId, string? pluginId, string? binaryPath, PluginProbeConfig config)
    {
        foreach (var entry in config.AllowedPlugins)
        {
            if (string.IsNullOrWhiteSpace(entry))
            {
                continue;
            }

            var candidate = entry.Trim();
            if (!string.IsNullOrEmpty(fullId)
                && string.Equals(candidate, fullId, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            if (!string.IsNullOrEmpty(pluginId)
                && string.Equals(candidate, pluginId, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            if (!string.IsNullOrEmpty(binaryPath) && PathEquals(candidate, binaryPath))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Extracts the binary path from a lifted CLAP identity: REAPER lifts
    /// <c>plugin.id = "CLAP: Name|C:\\Plugins\\x.clap"</c>; only rooted paths are accepted.
    /// </summary>
    public static string? ExtractBinaryPath(string? pluginId)
    {
        if (string.IsNullOrEmpty(pluginId))
        {
            return null;
        }

        var separator = pluginId.LastIndexOf('|');
        if (separator < 0 || separator == pluginId.Length - 1)
        {
            return null;
        }

        var candidate = pluginId[(separator + 1)..].Trim();
        return candidate.Length > 0 && Path.IsPathFullyQualified(candidate) ? candidate : null;
    }

    private static string? DerivePluginId(string? fullId)
    {
        if (string.IsNullOrEmpty(fullId))
        {
            return null;
        }

        var separator = fullId.IndexOf('|', StringComparison.Ordinal);
        var name = separator < 0 ? fullId : fullId[..separator];
        return name.Trim().Length == 0 ? null : name.Trim();
    }

    private static PluginProbeBindingConfig? FindBinding(
        string? displayPath,
        IReadOnlyList<PluginProbeBindingConfig> bindings)
    {
        if (string.IsNullOrEmpty(displayPath))
        {
            return null;
        }

        foreach (var binding in bindings)
        {
            if (!string.IsNullOrWhiteSpace(binding.DeviceMatch)
                && WildcardMatch(binding.DeviceMatch, displayPath))
            {
                return binding;
            }
        }

        return null;
    }

    private static bool WildcardMatch(string pattern, string text)
    {
        var patternIndex = 0;
        var textIndex = 0;
        var starIndex = -1;
        var markIndex = 0;
        while (textIndex < text.Length)
        {
            if (patternIndex < pattern.Length
                && (pattern[patternIndex] == '?'
                    || char.ToUpperInvariant(pattern[patternIndex]) == char.ToUpperInvariant(text[textIndex])))
            {
                patternIndex++;
                textIndex++;
            }
            else if (patternIndex < pattern.Length && pattern[patternIndex] == '*')
            {
                starIndex = patternIndex++;
                markIndex = textIndex;
            }
            else if (starIndex >= 0)
            {
                patternIndex = starIndex + 1;
                textIndex = ++markIndex;
            }
            else
            {
                return false;
            }
        }

        while (patternIndex < pattern.Length && pattern[patternIndex] == '*')
        {
            patternIndex++;
        }

        return patternIndex == pattern.Length;
    }

    private static bool PathEquals(string candidate, string path)
    {
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (string.Equals(candidate, path, comparison))
        {
            return true;
        }

        if (!Path.IsPathFullyQualified(candidate))
        {
            return false;
        }

        try
        {
            var left = Path.TrimEndingDirectorySeparator(Path.GetFullPath(candidate));
            var right = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
            return string.Equals(left, right, comparison);
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }
}
