using System.Reflection;
using System.Text.Json;
using ConflictResolutionEngine.Cli;
using ConflictResolutionEngine.Core.Config;
using ConflictResolutionEngine.Tests.Cli;
using ConflictResolutionEngine.Tests.Core;

namespace ConflictResolutionEngine.Tests.Hardening;

public sealed class ConfigSchemaTests
{
    [Fact]
    public void Schema_PropertiesMatchDawmergeConfig_OneToOne()
    {
        var schemaPath = Path.Combine(TestPaths.RepoRoot, "docs", "config.schema.json");
        Assert.True(File.Exists(schemaPath), "docs/config.schema.json is missing.");
        using var document = JsonDocument.Parse(File.ReadAllText(schemaPath));
        var root = document.RootElement;

        var schemaProperties = root.GetProperty("properties")
            .EnumerateObject()
            .Select(static property => property.Name)
            .Where(static name => !string.Equals(name, "$schema", StringComparison.Ordinal))
            .OrderBy(static name => name, StringComparer.Ordinal)
            .ToArray();
        Assert.Equal(InstancePropertyNames(typeof(DawmergeConfig)), schemaProperties);

        var defs = root.GetProperty("$defs");
        var sections = new (string Name, Type Type)[]
        {
            ("adapters", typeof(AdaptersConfig)),
            ("mergePolicy", typeof(MergePolicyConfig)),
            ("mergePolicyRule", typeof(MergePolicyRuleConfig)),
            ("pluginProbe", typeof(PluginProbeConfig)),
            ("pluginProbeBinding", typeof(PluginProbeBindingConfig)),
            ("audio", typeof(AudioConfig)),
            ("driver", typeof(DriverConfig)),
            ("perforce", typeof(PerforceConfig)),
            ("report", typeof(ReportConfig)),
        };
        foreach (var (name, type) in sections)
        {
            Assert.True(defs.TryGetProperty(name, out var definition), $"Schema $defs is missing '{name}'.");
            var names = definition.GetProperty("properties")
                .EnumerateObject()
                .Select(static property => property.Name)
                .OrderBy(static propertyName => propertyName, StringComparer.Ordinal)
                .ToArray();
            Assert.Equal(InstancePropertyNames(type), names);
        }
    }

    [Fact]
    public void ConfigInit_WritesDefaultsWithSchemaPointer_AndRefusesOverwriteWithoutForce()
    {
        using var directory = new TestDirectory();

        var first = CliHarness.Run(["config", "init", "--repo", directory.Root, "--json"]);

        Assert.Equal(ExitCodes.Success, first.ExitCode);
        Assert.Equal(string.Empty, first.Stderr);
        var path = directory.PathOf(".dawmerge/config.json");
        Assert.True(File.Exists(path));
        var text = File.ReadAllText(path);
        Assert.Contains("\"$schema\": \"../docs/config.schema.json\"", text, StringComparison.Ordinal);
        Assert.Equal(ConfigTemplate.CreateJson(), text);
        using (var document = CliHarness.ParseJsonObject(first))
        {
            Assert.True(document.RootElement.GetProperty("ok").GetBoolean());
            Assert.Equal(path, document.RootElement.GetProperty("path").GetString());
            Assert.Equal("../docs/config.schema.json", document.RootElement.GetProperty("schema").GetString());
        }

        var loaded = ConfigLoader.Load(directory.Root);
        Assert.Empty(loaded.Warnings);
        Assert.NotNull(loaded.ConfigFilePath);
        Assert.Equal(PluginProbeMode.Off, loaded.Config.PluginProbe.Mode);
        Assert.Equal(48000, loaded.Config.Audio.SampleRate);
        Assert.Equal("stems", loaded.Config.Audio.Mode);
        Assert.Equal("ours", loaded.Config.Driver.Fallback.ToString().ToLowerInvariant());

        var second = CliHarness.Run(["config", "init", "--repo", directory.Root, "--json"]);
        Assert.Equal(ExitCodes.ConflictsOrFailed, second.ExitCode);
        using (var document = CliHarness.ParseJsonObject(second))
        {
            Assert.Equal("config", document.RootElement.GetProperty("error").GetProperty("code").GetString());
        }

        var forced = CliHarness.Run(["config", "init", "--force", "--repo", directory.Root]);
        Assert.Equal(ExitCodes.Success, forced.ExitCode);
        Assert.Contains("written: true", forced.Stdout, StringComparison.Ordinal);
    }

    private static string[] InstancePropertyNames(Type type)
    {
        return type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(static property => property.SetMethod is not null)
            .Select(static property => char.ToLowerInvariant(property.Name[0]) + property.Name[1..])
            .OrderBy(static name => name, StringComparer.Ordinal)
            .ToArray();
    }
}
