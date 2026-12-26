using ConflictResolutionEngine.Tests.Core;

namespace ConflictResolutionEngine.Tests.Fixtures;

/// <summary>
/// Locates the synthetic native CLAP test plugin (<c>tests/native/ClapTestPlugin</c>): the
/// <c>DAWMERGE_TEST_CLAP_PLUGIN</c> environment variable wins, otherwise the default build output
/// <c>tests/native/ClapTestPlugin/build/clap_test_plugin.clap</c>. Tests that need the real plugin
/// skip with a clear reason when it is absent and copy the binary into a temporary plugin root
/// passed as <c>allowedRoot</c>.
/// </summary>
internal static class SyntheticClapPluginLocator
{
    public const string EnvironmentVariable = "DAWMERGE_TEST_CLAP_PLUGIN";
    public const string PluginId = "com.dawmerge.clap-test-plugin";
    public const string PluginFileName = "clap_test_plugin.clap";

    public static string SkipReason =>
        "The synthetic CLAP test plugin was not found. Build it with "
        + "'pwsh tests/native/ClapTestPlugin/build.ps1' or set " + EnvironmentVariable + ".";

    public static string? Find()
    {
        var configured = Environment.GetEnvironmentVariable(EnvironmentVariable);
        if (!string.IsNullOrWhiteSpace(configured) && File.Exists(configured))
        {
            return Path.GetFullPath(configured);
        }

        var candidate = Path.Combine(
            TestPaths.RepoRoot,
            "tests",
            "native",
            "ClapTestPlugin",
            "build",
            PluginFileName);
        return File.Exists(candidate) ? Path.GetFullPath(candidate) : null;
    }

    /// <summary>Copies the plugin into a temporary plugin root; returns <c>null</c> when the binary is absent.</summary>
    public static (string AllowedRoot, string PluginPath)? TryInstall(
        TestDirectory directory,
        string rootName = "clap-root")
    {
        ArgumentNullException.ThrowIfNull(directory);
        var source = Find();
        if (source is null)
        {
            return null;
        }

        var allowedRoot = directory.PathOf(rootName);
        Directory.CreateDirectory(allowedRoot);
        var pluginPath = Path.Combine(allowedRoot, PluginFileName);
        File.Copy(source, pluginPath, overwrite: true);
        return (allowedRoot, pluginPath);
    }
}
