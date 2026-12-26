using ConflictResolutionEngine.Core.Config;
using ConflictResolutionEngine.Core.Model;

namespace ConflictResolutionEngine.Tests.Core;

public sealed class ConfigLoaderTests
{
    [Fact]
    public void Load_WithoutConfig_ReturnsDefaults()
    {
        using var directory = new TestDirectory();

        var result = ConfigLoader.Load(directory.Root);
        var config = result.Config;

        Assert.Empty(result.Warnings);
        Assert.Null(result.StateDirectory);
        Assert.Null(result.ConfigFilePath);
        Assert.Equal(DawmergeConfig.Default, config);
        Assert.Equal(PluginProbeMode.Off, config.PluginProbe.Mode);
        Assert.Equal(10, config.PluginProbe.TimeoutSeconds);
        Assert.Equal(64L * 1024 * 1024, config.PluginProbe.MaxStateBytes);
        Assert.Equal(DriverFallback.Ours, config.Driver.Fallback);
        Assert.True(config.Driver.WriteReport);
        Assert.True(config.MergePolicy.AllowSequenceMerge);
        Assert.False(config.MergePolicy.AllowAudioEquivalence);
        Assert.Equal(48000, config.Audio.SampleRate);
    }

    [Fact]
    public void Load_FileOverridesDefaults()
    {
        using var directory = new TestDirectory();
        directory.WriteFile(
            ".dawmerge/config.json",
            """
            {
              "adapters": { "disabledFormats": ["ableton.als"], "opaqueGlobs": ["*.ptx", "*.cpr"] },
              "mergePolicy": {
                "allowSequenceMerge": false,
                "allowAudioEquivalence": true,
                "rules": [
                  { "match": "tracks/[Track]/devices/[Device]#plugin.state", "strategy": "preferTheirs", "priority": 5 }
                ]
              },
              "pluginProbe": {
                "mode": "allowlist",
                "allowedPlugins": ["plugin-a", "plugin-b"],
                "timeoutSeconds": 25,
                "maxStateBytes": 1024,
                "allowResynthesis": true
              },
              "audio": { "sampleRate": 44100, "bitDepth": 16, "nullTestThresholdDb": -72.5, "generateSnippets": false, "snippetSeconds": 5.5 },
              "driver": { "fallback": "binary", "runVerification": true, "allowPluginProbe": true, "writeReport": false },
              "perforce": { "p4Executable": "p4x", "timeoutSeconds": 12, "triggerEnabled": true },
              "report": { "includeAudio": false, "embedAudioAsDataUri": false, "outputDirectory": "reports" }
            }
            """);

        var result = ConfigLoader.Load(directory.Root);
        var config = result.Config;

        Assert.Empty(result.Warnings);
        Assert.NotNull(result.ConfigFilePath);
        Assert.EndsWith("config.json", result.ConfigFilePath, StringComparison.OrdinalIgnoreCase);

        string[] expectedFormats = ["ableton.als"];
        string[] expectedGlobs = ["*.ptx", "*.cpr"];
        Assert.Equal(expectedFormats, config.Adapters.DisabledFormats);
        Assert.Equal(expectedGlobs, config.Adapters.OpaqueGlobs);

        Assert.False(config.MergePolicy.AllowSequenceMerge);
        Assert.True(config.MergePolicy.AllowAudioEquivalence);
        var rule = Assert.Single(config.MergePolicy.Rules);
        Assert.Equal("tracks/[Track]/devices/[Device]#plugin.state", rule.Match);
        Assert.Equal(MergeStrategy.PreferTheirs, rule.Strategy);
        Assert.Equal(5, rule.Priority);

        Assert.Equal(PluginProbeMode.Allowlist, config.PluginProbe.Mode);
        string[] expectedPlugins = ["plugin-a", "plugin-b"];
        Assert.Equal(expectedPlugins, config.PluginProbe.AllowedPlugins);
        Assert.Equal(25, config.PluginProbe.TimeoutSeconds);
        Assert.Equal(1024, config.PluginProbe.MaxStateBytes);
        Assert.True(config.PluginProbe.AllowResynthesis);

        Assert.Equal(44100, config.Audio.SampleRate);
        Assert.Equal(16, config.Audio.BitDepth);
        Assert.Equal(-72.5, config.Audio.NullTestThresholdDb);
        Assert.False(config.Audio.GenerateSnippets);
        Assert.Equal(5.5, config.Audio.SnippetSeconds);

        Assert.Equal(DriverFallback.Binary, config.Driver.Fallback);
        Assert.True(config.Driver.RunVerification);
        Assert.True(config.Driver.AllowPluginProbe);
        Assert.False(config.Driver.WriteReport);

        Assert.Equal("p4x", config.Perforce.P4Executable);
        Assert.Equal(12, config.Perforce.TimeoutSeconds);
        Assert.True(config.Perforce.TriggerEnabled);

        Assert.False(config.Report.IncludeAudio);
        Assert.False(config.Report.EmbedAudioAsDataUri);
        Assert.Equal("reports", config.Report.OutputDirectory);
    }
    [Fact]
    public void Load_UnknownPropertiesProduceWarnings()
    {
        using var directory = new TestDirectory();
        directory.WriteFile(
            ".dawmerge/config.json",
            """
            {
              "unknownRoot": 1,
              "pluginProbe": { "unknownNested": true, "timeoutSeconds": 7 }
            }
            """);

        var result = ConfigLoader.Load(directory.Root);

        Assert.Equal(2, result.Warnings.Count);
        Assert.Contains(result.Warnings, warning => warning.Contains("$.unknownRoot", StringComparison.Ordinal));
        Assert.Contains(result.Warnings, warning => warning.Contains("$.pluginProbe.unknownNested", StringComparison.Ordinal));
        Assert.Equal(7, result.Config.PluginProbe.TimeoutSeconds);
    }

    [Fact]
    public void Load_EnvironmentOverridesFile()
    {
        using var directory = new TestDirectory();
        directory.WriteFile(
            ".dawmerge/config.json",
            """
            {
              "pluginProbe": { "timeoutSeconds": 25, "mode": "allowlist" },
              "driver": { "fallback": "binary" }
            }
            """);
        var alternateConfigPath = directory.WriteFile(
            "alt/config.json",
            """{ "pluginProbe": { "timeoutSeconds": 42 } }""");
        var environment = new Dictionary<string, string?>
        {
            ["DAWMERGE_CONFIG"] = "alt/config.json",
            ["DAWMERGE_PLUGIN_PROBE"] = "1",
            ["DAWMERGE_STATE_DIR"] = "env-state",
        };

        var result = ConfigLoader.Load(directory.Root, environment: environment);

        Assert.Empty(result.Warnings);
        Assert.Equal(42, result.Config.PluginProbe.TimeoutSeconds);
        Assert.Equal(PluginProbeMode.Allowlist, result.Config.PluginProbe.Mode);
        Assert.Equal(DriverFallback.Binary, result.Config.Driver.Fallback);
        Assert.Equal("env-state", result.StateDirectory);
        Assert.Equal(Path.GetFullPath(alternateConfigPath), result.ConfigFilePath);
    }

    [Fact]
    public void Load_EnvironmentPluginProbeZeroTurnsProbeOff()
    {
        using var directory = new TestDirectory();
        directory.WriteFile(".dawmerge/config.json", """{ "pluginProbe": { "mode": "allowlist" } }""");
        var environment = new Dictionary<string, string?> { ["DAWMERGE_PLUGIN_PROBE"] = "0" };

        var result = ConfigLoader.Load(directory.Root, environment: environment);

        Assert.Equal(PluginProbeMode.Off, result.Config.PluginProbe.Mode);
    }
    [Fact]
    public void Load_CliOverridesEnvironment()
    {
        using var directory = new TestDirectory();
        var environment = new Dictionary<string, string?>
        {
            ["DAWMERGE_PLUGIN_PROBE"] = "1",
            ["DAWMERGE_STATE_DIR"] = "env-state",
        };
        string[] arguments =
        [
            "merge",
            "--plugin-probe",
            "off",
            "--state-dir",
            "cli-state",
            "--plugin-allow",
            "p1",
            "--plugin-allow=p2",
            "--plugin-timeout",
            "33",
            "--fallback",
            "binary",
            "--allow-resynthesis",
            "--verify",
            "--json",
        ];

        var result = ConfigLoader.Load(directory.Root, arguments, environment);
        var config = result.Config;

        Assert.Equal(PluginProbeMode.Off, config.PluginProbe.Mode);
        Assert.Equal("cli-state", result.StateDirectory);
        string[] expectedPlugins = ["p1", "p2"];
        Assert.Equal(expectedPlugins, config.PluginProbe.AllowedPlugins);
        Assert.Equal(33, config.PluginProbe.TimeoutSeconds);
        Assert.Equal(DriverFallback.Binary, config.Driver.Fallback);
        Assert.True(config.PluginProbe.AllowResynthesis);
        Assert.True(config.Driver.RunVerification);
    }

    [Fact]
    public void Load_CliConfigFileOverridesEnvironmentConfigFile()
    {
        using var directory = new TestDirectory();
        directory.WriteFile("env-config.json", """{ "pluginProbe": { "timeoutSeconds": 11 } }""");
        directory.WriteFile("cli-config.json", """{ "pluginProbe": { "timeoutSeconds": 22 } }""");
        var environment = new Dictionary<string, string?> { ["DAWMERGE_CONFIG"] = "env-config.json" };
        string[] arguments = ["--config", "cli-config.json"];

        var result = ConfigLoader.Load(directory.Root, arguments, environment);

        Assert.Equal(22, result.Config.PluginProbe.TimeoutSeconds);
    }

    [Fact]
    public void Load_MalformedJsonThrowsConfigException()
    {
        using var directory = new TestDirectory();
        directory.WriteFile(".dawmerge/config.json", """{ "pluginProbe": """);

        var exception = Assert.Throws<ConfigException>(() => ConfigLoader.Load(directory.Root));

        Assert.Equal("config", exception.Code);
        Assert.Equal("$", exception.JsonPath);
    }

    [Fact]
    public void Load_BadTypeOrEnumThrowsConfigExceptionWithPath()
    {
        using var directory = new TestDirectory();
        directory.WriteFile(".dawmerge/config.json", """{ "pluginProbe": { "timeoutSeconds": "fast" } }""");

        var typeException = Assert.Throws<ConfigException>(() => ConfigLoader.Load(directory.Root));
        Assert.Equal("config", typeException.Code);
        Assert.Equal("$.pluginProbe.timeoutSeconds", typeException.JsonPath);

        directory.WriteFile(
            ".dawmerge/config.json",
            """{ "mergePolicy": { "rules": [ { "match": "x", "strategy": "nonsense" } ] } }""");
        var enumException = Assert.Throws<ConfigException>(() => ConfigLoader.Load(directory.Root));
        Assert.Equal("$.mergePolicy.rules[0].strategy", enumException.JsonPath);

        directory.WriteFile(".dawmerge/config.json", """{ "pluginProbe": { "timeoutSeconds": 0 } }""");
        var rangeException = Assert.Throws<ConfigException>(() => ConfigLoader.Load(directory.Root));
        Assert.Equal("$.pluginProbe.timeoutSeconds", rangeException.JsonPath);
    }

    [Fact]
    public void Load_MissingEnvironmentConfigFileThrows()
    {
        using var directory = new TestDirectory();
        var environment = new Dictionary<string, string?> { ["DAWMERGE_CONFIG"] = "missing.json" };

        var exception = Assert.Throws<ConfigException>(() => ConfigLoader.Load(directory.Root, environment: environment));

        Assert.Equal("config", exception.Code);
        Assert.Equal("env:DAWMERGE_CONFIG", exception.JsonPath);
    }

    [Fact]
    public void Load_PluginProbeBindings_AreParsedAndValidated()
    {
        using var directory = new TestDirectory();
        directory.WriteFile(
            ".dawmerge/config.json",
            """
            {
              "pluginProbe": {
                "mode": "allowlist",
                "allowedPlugins": ["com.dawmerge.clap-test-plugin"],
                "bindings": [
                  {
                    "deviceMatch": "*Test Delay*",
                    "pluginId": "com.dawmerge.clap-test-plugin",
                    "binaryPath": "C:/Program Files/Common Files/CLAP/test.clap"
                  }
                ]
              }
            }
            """);

        var result = ConfigLoader.Load(directory.Root);
        var binding = Assert.Single(result.Config.PluginProbe.Bindings);
        Assert.Empty(result.Warnings);
        Assert.Equal("*Test Delay*", binding.DeviceMatch);
        Assert.Equal("com.dawmerge.clap-test-plugin", binding.PluginId);
        Assert.Equal("C:/Program Files/Common Files/CLAP/test.clap", binding.BinaryPath);

        directory.WriteFile(
            ".dawmerge/config.json",
            """{ "pluginProbe": { "bindings": [ { "pluginId": "x" } ] } }""");
        var exception = Assert.Throws<ConfigException>(() => ConfigLoader.Load(directory.Root));
        Assert.Equal("$.pluginProbe.bindings[0]", exception.JsonPath);
    }

    [Fact]
    public void Load_MissingCliOptionValueThrows()
    {
        using var directory = new TestDirectory();
        string[] arguments = ["--state-dir"];

        var exception = Assert.Throws<ConfigException>(() => ConfigLoader.Load(directory.Root, arguments));

        Assert.Equal("cli:--state-dir", exception.JsonPath);
    }
}
