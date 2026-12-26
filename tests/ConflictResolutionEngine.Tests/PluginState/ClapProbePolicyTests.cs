using ConflictResolutionEngine.Core.Abstractions;
using ConflictResolutionEngine.Core.Config;
using ConflictResolutionEngine.Core.Model;
using ConflictResolutionEngine.PluginState.Clap;
using ConflictResolutionEngine.Tests.Core;

namespace ConflictResolutionEngine.Tests.PluginState;

public sealed class ClapProbePolicyTests
{
    private static readonly PluginProbeConfig Allowlist = new()
    {
        Mode = PluginProbeMode.Allowlist,
        AllowedPlugins = ["com.example.synth"],
    };

    [Fact]
    public void IsAllowed_ModeOffOrNonClap_Denies()
    {
        var identity = new PluginIdentity(PluginFormat.Clap, "com.example.synth");

        Assert.False(ClapProbePolicy.IsAllowed(identity, PluginProbeConfig.Default));
        Assert.True(ClapProbePolicy.IsAllowed(identity, Allowlist));
        Assert.False(ClapProbePolicy.IsAllowed(new PluginIdentity(PluginFormat.Vst3, "com.example.synth"), Allowlist));
        Assert.False(ClapProbePolicy.IsAllowed(null, Allowlist));
        Assert.False(ClapProbePolicy.IsAllowed(identity, Allowlist with { AllowedPlugins = ["other.plugin"] }));
    }

    [Fact]
    public void IsAllowed_AllowlistByBinaryPath_MatchesLiftedIdentity()
    {
        var binaryPath = Path.Combine(Path.GetTempPath(), "dawmerge-policy", "test.clap");
        var identity = new PluginIdentity(PluginFormat.Clap, "CLAP: Test Delay (Synthetic)|" + binaryPath);
        var config = Allowlist with { AllowedPlugins = [binaryPath] };

        Assert.True(ClapProbePolicy.IsAllowed(identity, config));
        Assert.True(ClapProbePolicy.IsAllowed(identity, Allowlist with { AllowedPlugins = ["CLAP: Test Delay (Synthetic)"] }));
        Assert.Equal(binaryPath, ClapProbePolicy.ExtractBinaryPath(identity.Id));
        Assert.Null(ClapProbePolicy.ExtractBinaryPath("com.example.synth"));
    }

    [Fact]
    public void ResolveTarget_RejectsWhenNotAllowedOrDisabled()
    {
        using var environment = new ClapProbeTestEnvironment();
        var request = Request(environment.Identity);

        Assert.NotNull(ClapProbePolicy.ResolveTarget(request, environment.Config, environment.Catalog));
        Assert.Null(ClapProbePolicy.ResolveTarget(request with { ProbeAllowed = false }, environment.Config, environment.Catalog));
        Assert.Null(ClapProbePolicy.ResolveTarget(request, PluginProbeConfig.Default, environment.Catalog));
        Assert.Null(ClapProbePolicy.ResolveTarget(
            request,
            environment.Config with { AllowedPlugins = ["other.plugin"] },
            environment.Catalog));
    }

    [Fact]
    public void ResolveTarget_UsesBindingWhenIdentityLacksBinaryPath()
    {
        using var directory = new TestDirectory();
        var root = directory.PathOf("clap-root");
        Directory.CreateDirectory(root);
        var pluginPath = Path.Combine(root, "bound.clap");
        File.WriteAllBytes(pluginPath, [0x4D, 0x5A]);
        var catalog = new ClapPluginCatalog([root]);
        var config = new PluginProbeConfig
        {
            Mode = PluginProbeMode.Allowlist,
            AllowedPlugins = ["com.dawmerge.clap-test-plugin"],
            TimeoutSeconds = 7,
            Bindings =
            [
                new PluginProbeBindingConfig
                {
                    DeviceMatch = "*Test Delay*",
                    PluginId = "com.dawmerge.clap-test-plugin",
                    BinaryPath = pluginPath,
                },
            ],
        };
        var request = new PluginStateMergeRequest(
            new EntityId(EntityKind.Device, "device:1"),
            "Session:1/Track:2 \"Drums\"/Device:3 \"Test Delay\"",
            null,
            [1],
            [2],
            [3],
            "binary",
            ProbeAllowed: true,
            AllowResynthesis: true);

        var target = ClapProbePolicy.ResolveTarget(request, config, catalog);

        Assert.NotNull(target);
        Assert.Equal(Path.GetFullPath(pluginPath), target!.PluginPath);
        Assert.Equal(Path.GetFullPath(root), target.AllowedRoot);
        Assert.Equal("com.dawmerge.clap-test-plugin", target.PluginId);
        Assert.Equal(7000, target.TimeoutMs);

        Assert.Null(ClapProbePolicy.ResolveTarget(
            request with { DisplayPath = "Session:1/Track:2/Device:3" },
            config,
            catalog));
    }

    [Fact]
    public void ResolveTarget_RejectsPluginInsideGitWorkTree()
    {
        using var directory = new TestDirectory();
        var repoRoot = directory.PathOf("repo");
        var pluginRoot = Path.Combine(repoRoot, "plugins");
        Directory.CreateDirectory(pluginRoot);
        Directory.CreateDirectory(Path.Combine(repoRoot, ".git"));
        var pluginPath = Path.Combine(pluginRoot, "test.clap");
        File.WriteAllBytes(pluginPath, [0x4D, 0x5A]);
        var catalog = new ClapPluginCatalog([pluginRoot]);
        var config = Allowlist with { AllowedPlugins = [pluginPath] };
        var identity = new PluginIdentity(PluginFormat.Clap, "CLAP: Test|" + pluginPath);

        Assert.True(ClapProbePolicy.IsInsideGitWorkTree(pluginPath));
        Assert.False(ClapProbePolicy.IsInsideGitWorkTree(Path.Combine(Path.GetTempPath(), "no-git-here", "x.clap")));
        Assert.False(catalog.IsInAllowedRoot(pluginPath));
        Assert.Null(ClapProbePolicy.ResolveTarget(Request(identity), config, catalog));
    }

    [Fact]
    public void Catalog_RejectsSymlinkEscapes()
    {
        using var directory = new TestDirectory();
        var root = directory.PathOf("clap-root");
        Directory.CreateDirectory(root);
        var outside = directory.PathOf("outside");
        Directory.CreateDirectory(outside);
        File.WriteAllBytes(Path.Combine(outside, "evil.clap"), [0x4D, 0x5A]);
        var link = Path.Combine(root, "link");
        try
        {
            Directory.CreateSymbolicLink(link, outside);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            Assert.Skip("Symbolic links are not available in this environment: " + exception.Message);
            return;
        }

        var catalog = new ClapPluginCatalog([root]);

        Assert.False(catalog.IsInAllowedRoot(Path.Combine(link, "evil.clap")));
        Assert.True(catalog.IsInAllowedRoot(Path.Combine(root, "ok.clap")));
    }

    [Fact]
    public void EnvironmentFlag_NeverWidensTheAllowlist()
    {
        using var directory = new TestDirectory();
        var environment = new Dictionary<string, string?>
        {
            [ConfigLoader.PluginProbeEnvironmentVariable] = "1",
        };

        var config = ConfigLoader.Load(directory.Root, [], environment).Config;
        var identity = new PluginIdentity(PluginFormat.Clap, "com.example.synth");

        Assert.Equal(PluginProbeMode.Allowlist, config.PluginProbe.Mode);
        Assert.Empty(config.PluginProbe.AllowedPlugins);
        Assert.False(ClapProbePolicy.IsAllowed(identity, config.PluginProbe));
        Assert.False(ClapProbePolicy.IsAllowed(identity, config.PluginProbe with { AllowedPlugins = ["other.plugin"] }));
    }

    [Fact]
    public void Catalog_Enumerate_ListsFilesWithSizeAndModifiedTime()
    {
        using var directory = new TestDirectory();
        var root = directory.PathOf("clap-root");
        Directory.CreateDirectory(Path.Combine(root, "nested"));
        var first = Path.Combine(root, "a.clap");
        var second = Path.Combine(root, "nested", "b.clap");
        File.WriteAllBytes(first, [1, 2, 3]);
        File.WriteAllBytes(second, [4, 5]);
        var catalog = new ClapPluginCatalog([root, directory.PathOf("missing-root")]);

        var plugins = catalog.Enumerate();

        Assert.Equal(2, plugins.Count);
        Assert.Equal(first, plugins[0].Path);
        Assert.Equal(3, plugins[0].SizeBytes);
        Assert.True(plugins[0].ModifiedUtc > DateTimeOffset.MinValue);
        Assert.Equal(second, plugins[1].Path);
        Assert.Equal(2, plugins[1].SizeBytes);
    }

    private static PluginStateMergeRequest Request(PluginIdentity identity)
    {
        return new PluginStateMergeRequest(
            new EntityId(EntityKind.Device, "device:1"),
            "Session:1/Track:1/Device:1",
            identity,
            [1],
            [2],
            [3],
            "binary",
            ProbeAllowed: true,
            AllowResynthesis: true);
    }
}
