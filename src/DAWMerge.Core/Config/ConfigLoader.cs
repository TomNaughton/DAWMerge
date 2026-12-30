using System.Globalization;
using System.Text.Json;
using DAWMerge.Core.Model;

namespace DAWMerge.Core.Config;

/// <summary>Result of loading configuration: the effective config plus warnings and resolved paths.</summary>
public sealed record ConfigLoadResult(
    DawmergeConfig Config,
    IReadOnlyList<string> Warnings,
    string? StateDirectory,
    string? ConfigFilePath);

/// <summary>
/// Loads configuration with precedence: defaults → <c>&lt;repoRoot&gt;/.dawmerge/config.json</c> → environment
/// (<c>DAWMERGE_CONFIG</c>, <c>DAWMERGE_STATE_DIR</c>, <c>DAWMERGE_PLUGIN_PROBE=1</c>) → CLI flags.
/// Unknown JSON properties produce warnings; bad types or values throw <see cref="ConfigException"/>.
/// </summary>
public static class ConfigLoader
{
    public const string ConfigEnvironmentVariable = "DAWMERGE_CONFIG";
    public const string StateDirectoryEnvironmentVariable = "DAWMERGE_STATE_DIR";
    public const string PluginProbeEnvironmentVariable = "DAWMERGE_PLUGIN_PROBE";

    private static readonly IReadOnlyDictionary<string, string?> EmptyEnvironment =
        new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);

    public static ConfigLoadResult Load(
        string repoRoot,
        IReadOnlyList<string>? cliArgs = null,
        IReadOnlyDictionary<string, string?>? environment = null)
    {
        ArgumentNullException.ThrowIfNull(repoRoot);
        cliArgs ??= [];
        environment ??= EmptyEnvironment;

        var warnings = new List<string>();
        var config = DawmergeConfig.Default;
        string? configFilePath = null;
        string? stateDirectory = null;

        var repoConfigPath = Path.GetFullPath(Path.Combine(repoRoot, ".dawmerge", "config.json"));
        if (File.Exists(repoConfigPath))
        {
            config = ApplyConfigFile(config, repoConfigPath, warnings);
            configFilePath = repoConfigPath;
        }

        if (TryGetEnvironment(environment, ConfigEnvironmentVariable, out var configuredPath))
        {
            var resolved = ResolveConfigPath(repoRoot, configuredPath, "env:" + ConfigEnvironmentVariable);
            config = ApplyConfigFile(config, resolved, warnings);
            configFilePath = resolved;
        }

        if (TryGetEnvironment(environment, StateDirectoryEnvironmentVariable, out var envStateDirectory))
        {
            stateDirectory = envStateDirectory;
        }

        if (TryGetEnvironment(environment, PluginProbeEnvironmentVariable, out var probeValue))
        {
            var mode = ParseProbeValue(probeValue, "env:" + PluginProbeEnvironmentVariable);
            config = config with { PluginProbe = config.PluginProbe with { Mode = mode } };
        }

        config = ApplyCliArguments(config, repoRoot, cliArgs, warnings, ref stateDirectory, ref configFilePath);

        return new ConfigLoadResult(config, warnings.ToArray(), stateDirectory, configFilePath);
    }

    /// <summary>Snapshot of the current process environment as an ordinal-ignore-case dictionary.</summary>
    public static IReadOnlyDictionary<string, string?> ProcessEnvironment()
    {
        var result = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        foreach (System.Collections.DictionaryEntry entry in Environment.GetEnvironmentVariables())
        {
            if (entry.Key is string key)
            {
                result[key] = entry.Value as string;
            }
        }

        return result;
    }
    private static DawmergeConfig ApplyCliArguments(
        DawmergeConfig config,
        string repoRoot,
        IReadOnlyList<string> cliArgs,
        List<string> warnings,
        ref string? stateDirectory,
        ref string? configFilePath)
    {
        for (var index = 0; index < cliArgs.Count; index++)
        {
            var argument = cliArgs[index];

            if (TryReadOption(argument, "--state-dir", cliArgs, ref index, out var stateDirValue))
            {
                stateDirectory = stateDirValue;
                continue;
            }

            if (TryReadOption(argument, "--config", cliArgs, ref index, out var configValue))
            {
                var resolved = ResolveConfigPath(repoRoot, configValue, "cli:--config");
                config = ApplyConfigFile(config, resolved, warnings);
                configFilePath = resolved;
                continue;
            }

            if (string.Equals(argument, "--plugin-probe", StringComparison.Ordinal))
            {
                var next = index + 1 < cliArgs.Count && !cliArgs[index + 1].StartsWith("--", StringComparison.Ordinal)
                    ? cliArgs[++index]
                    : "allowlist";
                var mode = ParseProbeValue(next, "cli:--plugin-probe");
                config = config with { PluginProbe = config.PluginProbe with { Mode = mode } };
                continue;
            }

            if (argument.StartsWith("--plugin-probe=", StringComparison.Ordinal))
            {
                var value = argument["--plugin-probe=".Length..];
                var mode = ParseProbeValue(value.Length == 0 ? "allowlist" : value, "cli:--plugin-probe");
                config = config with { PluginProbe = config.PluginProbe with { Mode = mode } };
                continue;
            }

            if (TryReadOption(argument, "--plugin-allow", cliArgs, ref index, out var allowedPlugin))
            {
                var allowed = config.PluginProbe.AllowedPlugins.ToList();
                if (!allowed.Contains(allowedPlugin, StringComparer.Ordinal))
                {
                    allowed.Add(allowedPlugin);
                }

                config = config with { PluginProbe = config.PluginProbe with { AllowedPlugins = allowed } };
                continue;
            }

            if (TryReadOption(argument, "--plugin-timeout", cliArgs, ref index, out var timeoutValue))
            {
                var timeout = ParsePositiveInt(timeoutValue, "cli:--plugin-timeout");
                config = config with { PluginProbe = config.PluginProbe with { TimeoutSeconds = timeout } };
                continue;
            }

            if (string.Equals(argument, "--allow-resynthesis", StringComparison.Ordinal))
            {
                config = config with { PluginProbe = config.PluginProbe with { AllowResynthesis = true } };
                continue;
            }

            if (TryReadOption(argument, "--fallback", cliArgs, ref index, out var fallbackValue))
            {
                var fallback = ParseDriverFallback(fallbackValue, "cli:--fallback");
                config = config with { Driver = config.Driver with { Fallback = fallback } };
                continue;
            }

            if (string.Equals(argument, "--verify", StringComparison.Ordinal))
            {
                config = config with { Driver = config.Driver with { RunVerification = true } };
                continue;
            }

            if (string.Equals(argument, "--no-verify", StringComparison.Ordinal))
            {
                config = config with { Driver = config.Driver with { RunVerification = false } };
            }
        }

        return config;
    }

    private static bool TryReadOption(
        string argument,
        string name,
        IReadOnlyList<string> cliArgs,
        ref int index,
        out string value)
    {
        if (string.Equals(argument, name, StringComparison.Ordinal))
        {
            value = RequireValue(cliArgs, ref index, name);
            return true;
        }

        var prefix = name + "=";
        if (argument.StartsWith(prefix, StringComparison.Ordinal))
        {
            value = argument[prefix.Length..];
            return true;
        }

        value = string.Empty;
        return false;
    }

    private static string RequireValue(IReadOnlyList<string> cliArgs, ref int index, string flag)
    {
        if (index + 1 >= cliArgs.Count)
        {
            throw new ConfigException("config", "cli:" + flag, $"Missing value for {flag}.");
        }

        index++;
        return cliArgs[index];
    }

    private static string ResolveConfigPath(string repoRoot, string value, string jsonPath)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new ConfigException("config", jsonPath, "Configuration path must not be empty.");
        }

        var candidate = Path.IsPathRooted(value) ? value : Path.Combine(repoRoot, value);
        var fullPath = Path.GetFullPath(candidate);
        if (!File.Exists(fullPath))
        {
            throw new ConfigException("config", jsonPath, $"Configuration file '{fullPath}' does not exist.");
        }

        return fullPath;
    }

    private static bool TryGetEnvironment(IReadOnlyDictionary<string, string?> environment, string name, out string value)
    {
        if (environment.TryGetValue(name, out var raw) && !string.IsNullOrWhiteSpace(raw))
        {
            value = raw.Trim();
            return true;
        }

        value = string.Empty;
        return false;
    }
    private static DawmergeConfig ApplyConfigFile(DawmergeConfig config, string path, List<string> warnings)
    {
        string text;
        try
        {
            text = File.ReadAllText(path);
        }
        catch (IOException exception)
        {
            throw new ConfigException("config", path, $"Could not read configuration file '{path}': {exception.Message}", exception);
        }

        return ApplyJson(config, path, warnings, text);
    }

    /// <summary>Validate a proposed project configuration before it is published.</summary>
    public static void ValidateJson(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        _ = ApplyJson(DawmergeConfig.Default, "project configuration", [], text);
    }

    private static DawmergeConfig ApplyJson(DawmergeConfig config, string path, List<string> warnings, string text)
    {
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(text);
        }
        catch (JsonException exception)
        {
            throw new ConfigException("config", "$", $"Malformed JSON in '{path}': {exception.Message}", exception);
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                throw new ConfigException("config", "$", "Configuration root must be a JSON object.");
            }

            foreach (var property in root.EnumerateObject())
            {
                var sectionPath = "$." + property.Name;
                switch (property.Name)
                {
                    case "$schema":
                        // Written by `dawmerge config init` for editor completion; never a warning.
                        break;
                    case "adapters":
                        config = config with { Adapters = ParseAdapters(config.Adapters, property.Value, sectionPath, warnings) };
                        break;
                    case "mergePolicy":
                        config = config with { MergePolicy = ParseMergePolicy(config.MergePolicy, property.Value, sectionPath, warnings) };
                        break;
                    case "pluginProbe":
                        config = config with { PluginProbe = ParsePluginProbe(config.PluginProbe, property.Value, sectionPath, warnings) };
                        break;
                    case "audio":
                        config = config with { Audio = ParseAudio(config.Audio, property.Value, sectionPath, warnings) };
                        break;
                    case "driver":
                        config = config with { Driver = ParseDriver(config.Driver, property.Value, sectionPath, warnings) };
                        break;
                    case "perforce":
                        config = config with { Perforce = ParsePerforce(config.Perforce, property.Value, sectionPath, warnings) };
                        break;
                    case "report":
                        config = config with { Report = ParseReport(config.Report, property.Value, sectionPath, warnings) };
                        break;
                    default:
                        warnings.Add($"Unknown configuration property '{sectionPath}' ignored.");
                        break;
                }
            }
        }

        return config;
    }

    private static AdaptersConfig ParseAdapters(
        AdaptersConfig current,
        JsonElement element,
        string path,
        List<string> warnings)
    {
        RequireObject(element, path);
        foreach (var property in element.EnumerateObject())
        {
            var propertyPath = path + "." + property.Name;
            switch (property.Name)
            {
                case "disabledFormats":
                    current = current with { DisabledFormats = ReadStringArray(property.Value, propertyPath) };
                    break;
                case "opaqueGlobs":
                    current = current with { OpaqueGlobs = ReadStringArray(property.Value, propertyPath) };
                    break;
                default:
                    warnings.Add($"Unknown configuration property '{propertyPath}' ignored.");
                    break;
            }
        }

        return current;
    }

    private static MergePolicyConfig ParseMergePolicy(
        MergePolicyConfig current,
        JsonElement element,
        string path,
        List<string> warnings)
    {
        RequireObject(element, path);
        foreach (var property in element.EnumerateObject())
        {
            var propertyPath = path + "." + property.Name;
            switch (property.Name)
            {
                case "rules":
                    current = current with { Rules = ReadRules(property.Value, propertyPath, warnings) };
                    break;
                case "allowSequenceMerge":
                    current = current with { AllowSequenceMerge = ReadBool(property.Value, propertyPath) };
                    break;
                case "allowAudioEquivalence":
                    current = current with { AllowAudioEquivalence = ReadBool(property.Value, propertyPath) };
                    break;
                default:
                    warnings.Add($"Unknown configuration property '{propertyPath}' ignored.");
                    break;
            }
        }

        return current;
    }
    private static MergePolicyRuleConfig[] ReadRules(
        JsonElement element,
        string path,
        List<string> warnings)
    {
        if (element.ValueKind != JsonValueKind.Array)
        {
            throw Error(path, $"Expected an array but found {element.ValueKind}.");
        }

        var rules = new List<MergePolicyRuleConfig>();
        var index = 0;
        foreach (var item in element.EnumerateArray())
        {
            var itemPath = string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{path}[{index}]");
            RequireObject(item, itemPath);
            string? match = null;
            MergeStrategy? strategy = null;
            var priority = 0;
            foreach (var property in item.EnumerateObject())
            {
                var propertyPath = itemPath + "." + property.Name;
                switch (property.Name)
                {
                    case "match":
                        match = ReadString(property.Value, propertyPath);
                        break;
                    case "strategy":
                        strategy = ParseMergeStrategy(ReadString(property.Value, propertyPath), propertyPath);
                        break;
                    case "priority":
                        priority = ReadInt(property.Value, propertyPath);
                        break;
                    default:
                        warnings.Add($"Unknown configuration property '{propertyPath}' ignored.");
                        break;
                }
            }

            if (string.IsNullOrWhiteSpace(match))
            {
                throw Error(itemPath + ".match", "Rule match pattern is required.");
            }

            if (strategy is null)
            {
                throw Error(itemPath + ".strategy", "Rule strategy is required.");
            }

            rules.Add(new MergePolicyRuleConfig(match, strategy.Value, priority));
            index++;
        }

        return rules.ToArray();
    }

    private static PluginProbeConfig ParsePluginProbe(
        PluginProbeConfig current,
        JsonElement element,
        string path,
        List<string> warnings)
    {
        RequireObject(element, path);
        foreach (var property in element.EnumerateObject())
        {
            var propertyPath = path + "." + property.Name;
            switch (property.Name)
            {
                case "mode":
                    current = current with { Mode = ParseProbeValue(ReadString(property.Value, propertyPath), propertyPath) };
                    break;
                case "allowedPlugins":
                    current = current with { AllowedPlugins = ReadStringArray(property.Value, propertyPath) };
                    break;
                case "timeoutSeconds":
                    current = current with { TimeoutSeconds = ReadPositiveInt(property.Value, propertyPath) };
                    break;
                case "maxStateBytes":
                    current = current with { MaxStateBytes = ReadPositiveLong(property.Value, propertyPath) };
                    break;
                case "allowResynthesis":
                    current = current with { AllowResynthesis = ReadBool(property.Value, propertyPath) };
                    break;
                case "bindings":
                    current = current with { Bindings = ParseProbeBindings(property.Value, propertyPath, warnings) };
                    break;
                default:
                    warnings.Add($"Unknown configuration property '{propertyPath}' ignored.");
                    break;
            }
        }

        return current;
    }

    private static PluginProbeBindingConfig[] ParseProbeBindings(
        JsonElement element,
        string path,
        List<string> warnings)
    {
        if (element.ValueKind != JsonValueKind.Array)
        {
            throw Error(path, $"Expected an array but found {element.ValueKind}.");
        }

        var bindings = new List<PluginProbeBindingConfig>();
        var index = 0;
        foreach (var item in element.EnumerateArray())
        {
            var itemPath = string.Create(CultureInfo.InvariantCulture, $"{path}[{index}]");
            RequireObject(item, itemPath);
            string? deviceMatch = null;
            string? pluginId = null;
            string? binaryPath = null;
            foreach (var property in item.EnumerateObject())
            {
                var propertyPath = itemPath + "." + property.Name;
                switch (property.Name)
                {
                    case "deviceMatch":
                        deviceMatch = ReadString(property.Value, propertyPath);
                        break;
                    case "pluginId":
                        pluginId = ReadNullableString(property.Value, propertyPath);
                        break;
                    case "binaryPath":
                        binaryPath = ReadNullableString(property.Value, propertyPath);
                        break;
                    default:
                        warnings.Add($"Unknown configuration property '{propertyPath}' ignored.");
                        break;
                }
            }

            if (string.IsNullOrWhiteSpace(deviceMatch))
            {
                throw Error(itemPath, "A plugin probe binding requires a non-empty 'deviceMatch' glob.");
            }

            bindings.Add(new PluginProbeBindingConfig
            {
                DeviceMatch = deviceMatch,
                PluginId = string.IsNullOrWhiteSpace(pluginId) ? null : pluginId,
                BinaryPath = string.IsNullOrWhiteSpace(binaryPath) ? null : binaryPath,
            });
            index++;
        }

        return [.. bindings];
    }
    private static AudioConfig ParseAudio(
        AudioConfig current,
        JsonElement element,
        string path,
        List<string> warnings)
    {
        RequireObject(element, path);
        foreach (var property in element.EnumerateObject())
        {
            var propertyPath = path + "." + property.Name;
            switch (property.Name)
            {
                case "sampleRate":
                    current = current with { SampleRate = ReadPositiveInt(property.Value, propertyPath) };
                    break;
                case "bitDepth":
                    current = current with { BitDepth = ReadPositiveInt(property.Value, propertyPath) };
                    break;
                case "nullTestThresholdDb":
                    current = current with { NullTestThresholdDb = ReadDouble(property.Value, propertyPath) };
                    break;
                case "generateSnippets":
                    current = current with { GenerateSnippets = ReadBool(property.Value, propertyPath) };
                    break;
                case "snippetSeconds":
                    current = current with { SnippetSeconds = ReadPositiveDouble(property.Value, propertyPath) };
                    break;
                case "maxSnippets":
                    current = current with { MaxSnippets = ReadPositiveInt(property.Value, propertyPath) };
                    break;
                case "mode":
                    var mode = ReadString(property.Value, propertyPath);
                    if (!AudioModes.TryParse(mode, out var parsedMode))
                    {
                        throw Error(propertyPath, $"Invalid audio mode '{mode}'. Expected 'stems' or 'stems+preview'.");
                    }

                    current = current with { Mode = parsedMode };
                    break;
                case "enablePreviewInvariants":
                    current = current with { EnablePreviewInvariants = ReadBool(property.Value, propertyPath) };
                    break;
                case "autoResolveAudioEquivalent":
                    current = current with { AutoResolveAudioEquivalent = ReadBool(property.Value, propertyPath) };
                    break;
                case "maxScopes":
                    current = current with { MaxScopes = ReadPositiveInt(property.Value, propertyPath) };
                    break;
                case "scopePaddingSeconds":
                    current = current with { ScopePaddingSeconds = ReadNonNegativeDouble(property.Value, propertyPath) };
                    break;
                case "pluginRender":
                    current = current with { PluginRender = ReadBool(property.Value, propertyPath) };
                    break;
                case "pluginRenderSeconds":
                    current = current with { PluginRenderSeconds = ReadPositiveDouble(property.Value, propertyPath) };
                    break;
                default:
                    warnings.Add($"Unknown configuration property '{propertyPath}' ignored.");
                    break;
            }
        }

        return current;
    }

    private static DriverConfig ParseDriver(
        DriverConfig current,
        JsonElement element,
        string path,
        List<string> warnings)
    {
        RequireObject(element, path);
        foreach (var property in element.EnumerateObject())
        {
            var propertyPath = path + "." + property.Name;
            switch (property.Name)
            {
                case "fallback":
                    current = current with { Fallback = ParseDriverFallback(ReadString(property.Value, propertyPath), propertyPath) };
                    break;
                case "runVerification":
                    current = current with { RunVerification = ReadBool(property.Value, propertyPath) };
                    break;
                case "allowPluginProbe":
                    current = current with { AllowPluginProbe = ReadBool(property.Value, propertyPath) };
                    break;
                case "writeReport":
                    current = current with { WriteReport = ReadBool(property.Value, propertyPath) };
                    break;
                default:
                    warnings.Add($"Unknown configuration property '{propertyPath}' ignored.");
                    break;
            }
        }

        return current;
    }

    private static PerforceConfig ParsePerforce(
        PerforceConfig current,
        JsonElement element,
        string path,
        List<string> warnings)
    {
        RequireObject(element, path);
        foreach (var property in element.EnumerateObject())
        {
            var propertyPath = path + "." + property.Name;
            switch (property.Name)
            {
                case "p4Executable":
                    var executable = ReadString(property.Value, propertyPath);
                    if (string.IsNullOrWhiteSpace(executable))
                    {
                        throw Error(propertyPath, "p4Executable must not be empty.");
                    }

                    current = current with { P4Executable = executable };
                    break;
                case "timeoutSeconds":
                    current = current with { TimeoutSeconds = ReadPositiveInt(property.Value, propertyPath) };
                    break;
                case "triggerEnabled":
                    current = current with { TriggerEnabled = ReadBool(property.Value, propertyPath) };
                    break;
                case "acceptYoursAfterApply":
                    current = current with { AcceptYoursAfterApply = ReadBool(property.Value, propertyPath) };
                    break;
                case "useMergeTool":
                    current = current with { UseMergeTool = ReadBool(property.Value, propertyPath) };
                    break;
                default:
                    warnings.Add($"Unknown configuration property '{propertyPath}' ignored.");
                    break;
            }
        }

        return current;
    }

    private static ReportConfig ParseReport(
        ReportConfig current,
        JsonElement element,
        string path,
        List<string> warnings)
    {
        RequireObject(element, path);
        foreach (var property in element.EnumerateObject())
        {
            var propertyPath = path + "." + property.Name;
            switch (property.Name)
            {
                case "includeAudio":
                    current = current with { IncludeAudio = ReadBool(property.Value, propertyPath) };
                    break;
                case "embedAudioAsDataUri":
                    current = current with { EmbedAudioAsDataUri = ReadBool(property.Value, propertyPath) };
                    break;
                case "outputDirectory":
                    current = current with { OutputDirectory = ReadNullableString(property.Value, propertyPath) };
                    break;
                case "maxEmbeddedSnippets":
                    current = current with { MaxEmbeddedSnippets = ReadPositiveInt(property.Value, propertyPath) };
                    break;
                default:
                    warnings.Add($"Unknown configuration property '{propertyPath}' ignored.");
                    break;
            }
        }

        return current;
    }
    private static void RequireObject(JsonElement element, string path)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            throw Error(path, $"Expected a JSON object but found {element.ValueKind}.");
        }
    }

    private static string ReadString(JsonElement element, string path)
    {
        if (element.ValueKind != JsonValueKind.String)
        {
            throw Error(path, $"Expected a string but found {element.ValueKind}.");
        }

        return element.GetString() ?? string.Empty;
    }

    private static string? ReadNullableString(JsonElement element, string path)
    {
        return element.ValueKind switch
        {
            JsonValueKind.Null => null,
            JsonValueKind.String => element.GetString() ?? string.Empty,
            _ => throw Error(path, $"Expected a string or null but found {element.ValueKind}."),
        };
    }

    private static bool ReadBool(JsonElement element, string path)
    {
        return element.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            _ => throw Error(path, $"Expected a boolean but found {element.ValueKind}."),
        };
    }

    private static int ReadInt(JsonElement element, string path)
    {
        if (element.ValueKind != JsonValueKind.Number || !element.TryGetInt32(out var value))
        {
            throw Error(path, $"Expected a 32-bit integer but found {element.ValueKind}.");
        }

        return value;
    }

    private static int ReadPositiveInt(JsonElement element, string path)
    {
        var value = ReadInt(element, path);
        if (value <= 0)
        {
            throw Error(path, $"Expected a positive integer but found {value}.");
        }

        return value;
    }

    private static long ReadPositiveLong(JsonElement element, string path)
    {
        if (element.ValueKind != JsonValueKind.Number || !element.TryGetInt64(out var value))
        {
            throw Error(path, $"Expected a 64-bit integer but found {element.ValueKind}.");
        }

        if (value <= 0)
        {
            throw Error(path, $"Expected a positive integer but found {value}.");
        }

        return value;
    }

    private static double ReadDouble(JsonElement element, string path)
    {
        if (element.ValueKind != JsonValueKind.Number || !element.TryGetDouble(out var value))
        {
            throw Error(path, $"Expected a number but found {element.ValueKind}.");
        }

        return value;
    }

    private static double ReadPositiveDouble(JsonElement element, string path)
    {
        var value = ReadDouble(element, path);
        if (value <= 0)
        {
            throw Error(path, $"Expected a positive number but found {value}.");
        }

        return value;
    }

    private static double ReadNonNegativeDouble(JsonElement element, string path)
    {
        var value = ReadDouble(element, path);
        if (value < 0)
        {
            throw Error(path, $"Expected a non-negative number but found {value}.");
        }

        return value;
    }

    private static string[] ReadStringArray(JsonElement element, string path)
    {
        if (element.ValueKind != JsonValueKind.Array)
        {
            throw Error(path, $"Expected an array but found {element.ValueKind}.");
        }

        var items = new List<string>();
        var index = 0;
        foreach (var item in element.EnumerateArray())
        {
            var itemPath = string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{path}[{index}]");
            items.Add(ReadString(item, itemPath));
            index++;
        }

        return items.ToArray();
    }

    private static PluginProbeMode ParseProbeValue(string value, string path)
    {
        if (string.Equals(value, "off", StringComparison.OrdinalIgnoreCase)
            || string.Equals(value, "0", StringComparison.Ordinal)
            || string.Equals(value, "false", StringComparison.OrdinalIgnoreCase))
        {
            return PluginProbeMode.Off;
        }

        if (string.Equals(value, "allowlist", StringComparison.OrdinalIgnoreCase)
            || string.Equals(value, "1", StringComparison.Ordinal)
            || string.Equals(value, "true", StringComparison.OrdinalIgnoreCase))
        {
            return PluginProbeMode.Allowlist;
        }

        throw Error(path, $"Invalid plugin probe mode '{value}'. Expected 'off' or 'allowlist'.");
    }
    private static MergeStrategy ParseMergeStrategy(string value, string path)
    {
        if (Enum.TryParse<MergeStrategy>(value, ignoreCase: true, out var strategy) && Enum.IsDefined(strategy))
        {
            return strategy;
        }

        var allowed = string.Join(", ", Enum.GetNames<MergeStrategy>());
        throw Error(path, $"Invalid merge strategy '{value}'. Expected one of: {allowed}.");
    }

    private static DriverFallback ParseDriverFallback(string value, string path)
    {
        if (string.Equals(value, "ours", StringComparison.OrdinalIgnoreCase))
        {
            return DriverFallback.Ours;
        }

        if (string.Equals(value, "binary", StringComparison.OrdinalIgnoreCase))
        {
            return DriverFallback.Binary;
        }

        throw Error(path, $"Invalid driver fallback '{value}'. Expected 'ours' or 'binary'.");
    }

    private static int ParsePositiveInt(string value, string path)
    {
        if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) || parsed <= 0)
        {
            throw Error(path, $"Expected a positive integer but found '{value}'.");
        }

        return parsed;
    }

    private static ConfigException Error(string path, string message)
    {
        return new ConfigException("config", path, message);
    }
}
