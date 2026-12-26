using ConflictResolutionEngine.Tests.Cli;
using ConflictResolutionEngine.Tests.Core;
using ConflictResolutionEngine.Tests.Fixtures;
using ConflictResolutionEngine.Vcs.Git;

namespace ConflictResolutionEngine.Tests.Vcs;

public sealed class GitInstallerTests
{
    [Fact]
    public async Task Install_AddsBlockAndConfig_UpsertIsIdempotent_AndUninstallRestoresAttributes()
    {
        using var repo = new TempGitRepo();
        const string original = "# user rules\n*.txt text eol=lf\n";
        repo.WriteText(".gitattributes", original);
        var installer = new GitInstaller(repo.Git);
        var executable = Path.Combine(Path.GetTempPath(), "dawmerge-tools", "dawmerge.exe");

        var first = await installer.InstallAsync(
            new GitInstallOptions(repo.Root, false, executable, []),
            TestContext.Current.CancellationToken);

        Assert.True(first.BlockAdded);
        Assert.Equal(repo.PathOf(".gitattributes"), first.AttributesPath);
        Assert.Equal(3, first.ConfigKeysSet.Count);
        var text = File.ReadAllText(repo.PathOf(".gitattributes"));
        Assert.StartsWith(original, text, StringComparison.Ordinal);
        Assert.Equal(1, CountOccurrences(text, GitAttributesBlock.BeginMarker));
        Assert.Contains("*.als merge=dawmerge diff=dawmerge", text, StringComparison.Ordinal);
        Assert.Contains("*.rpp merge=dawmerge diff=dawmerge", text, StringComparison.Ordinal);
        Assert.Contains("*.dawproject merge=dawmerge diff=dawmerge", text, StringComparison.Ordinal);
        Assert.Equal(
            $"\"{Forward(executable)}\" merge-driver --repo \"{Forward(repo.Root)}\" %O %A %B %L %P",
            repo.RunGit("config", "--local", "--get", "merge.dawmerge.driver").StdOut.Trim());
        Assert.Equal(
            "dawmerge semantic three-way merge",
            repo.RunGit("config", "--local", "--get", "merge.dawmerge.name").StdOut.Trim());
        Assert.Equal(
            $"\"{Forward(executable)}\" textconv",
            repo.RunGit("config", "--local", "--get", "diff.dawmerge.textconv").StdOut.Trim());

        var second = await installer.InstallAsync(
            new GitInstallOptions(repo.Root, false, executable, []),
            TestContext.Current.CancellationToken);
        Assert.False(second.BlockAdded);
        Assert.Equal(text, File.ReadAllText(repo.PathOf(".gitattributes")));

        var otherExecutable = Path.Combine(Path.GetTempPath(), "dawmerge-tools", "other", "dawmerge.exe");
        var third = await installer.InstallAsync(
            new GitInstallOptions(repo.Root, false, otherExecutable, []),
            TestContext.Current.CancellationToken);
        Assert.False(third.BlockAdded);
        Assert.Contains(
            Forward(otherExecutable),
            repo.RunGit("config", "--local", "--get", "merge.dawmerge.driver").StdOut,
            StringComparison.Ordinal);
        Assert.Equal(text, File.ReadAllText(repo.PathOf(".gitattributes")));

        var status = await installer.GetStatusAsync(false, repo.Root, TestContext.Current.CancellationToken);
        Assert.True(status.Installed);
        Assert.Equal("dawmerge semantic three-way merge", status.Name);

        var uninstall = await installer.UninstallAsync(
            new GitInstallOptions(repo.Root, false, executable, []),
            TestContext.Current.CancellationToken);
        Assert.True(uninstall.BlockAdded);
        Assert.Equal(original, File.ReadAllText(repo.PathOf(".gitattributes")));
        Assert.NotEqual(0, repo.RunGit("config", "--local", "--get", "merge.dawmerge.driver").ExitCode);
        Assert.NotEqual(0, repo.RunGit("config", "--local", "--get", "merge.dawmerge.name").ExitCode);
        Assert.NotEqual(0, repo.RunGit("config", "--local", "--get", "diff.dawmerge.textconv").ExitCode);
    }

    [Fact]
    public async Task Install_OpaqueGlobsAndExistingPatterns_WarnWithoutEditingUserLines()
    {
        using var repo = new TempGitRepo();
        const string original = "# keep me\n*.als -text\n";
        repo.WriteText(".gitattributes", original);
        var installer = new GitInstaller(repo.Git);
        var executable = Path.Combine(Path.GetTempPath(), "dawmerge-tools", "dawmerge.exe");

        var report = await installer.InstallAsync(
            new GitInstallOptions(repo.Root, false, executable, ["*.ptx", "*.cpr"]),
            TestContext.Current.CancellationToken);

        Assert.NotEmpty(report.Warnings);
        Assert.Contains(report.Warnings, static warning => warning.Contains("*.als", StringComparison.Ordinal));
        var text = File.ReadAllText(repo.PathOf(".gitattributes"));
        Assert.StartsWith(original, text, StringComparison.Ordinal);
        Assert.Contains("*.ptx merge=dawmerge -diff", text, StringComparison.Ordinal);
        Assert.Contains("*.cpr merge=dawmerge -diff", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task GlobalMode_TargetsConfiguredAttributesFileAndGlobalConfig()
    {
        using var temp = new TestDirectory();
        var globalConfig = temp.PathOf("global.gitconfig");
        File.WriteAllText(globalConfig, string.Empty);
        var attributes = temp.PathOf("attributes");
        File.WriteAllText(attributes, "# global rules\n");
        var environment = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["GIT_CONFIG_GLOBAL"] = globalConfig,
            ["GIT_CONFIG_NOSYSTEM"] = "1",
            ["HOME"] = temp.Root,
            ["USERPROFILE"] = temp.Root,
            ["XDG_CONFIG_HOME"] = Path.Combine(temp.Root, ".config"),
        };
        var git = new GitProcess("git", environment);
        var configured = git.Run(["config", "--global", "core.attributesFile", attributes], temp.Root);
        Assert.True(configured.Succeeded, configured.StdErr);
        var installer = new GitInstaller(git);
        var executable = Path.Combine(Path.GetTempPath(), "dawmerge-tools", "dawmerge.exe");

        var report = await installer.InstallAsync(
            new GitInstallOptions(null, true, executable, ["*.ptx"]),
            TestContext.Current.CancellationToken);

        Assert.Equal(Path.GetFullPath(attributes), report.AttributesPath);
        var text = File.ReadAllText(attributes);
        Assert.StartsWith("# global rules\n", text, StringComparison.Ordinal);
        Assert.Contains("*.als merge=dawmerge diff=dawmerge", text, StringComparison.Ordinal);
        Assert.Contains("*.ptx merge=dawmerge -diff", text, StringComparison.Ordinal);
        var driver = git.Run(["config", "--global", "--get", "merge.dawmerge.driver"], temp.Root);
        Assert.True(driver.Succeeded, driver.StdErr);
        Assert.Equal($"\"{Forward(executable)}\" merge-driver %O %A %B %L %P", driver.StdOut.Trim());

        var status = await installer.GetStatusAsync(true, null, TestContext.Current.CancellationToken);
        Assert.True(status.Installed);
        Assert.True(status.Global);

        var uninstall = await installer.UninstallAsync(
            new GitInstallOptions(null, true, executable, null),
            TestContext.Current.CancellationToken);
        Assert.True(uninstall.BlockAdded);
        Assert.Equal("# global rules\n", File.ReadAllText(attributes));
        Assert.NotEqual(0, git.Run(["config", "--global", "--get", "merge.dawmerge.driver"], temp.Root).ExitCode);
    }

    [Fact]
    public async Task Cli_GitStatus_Json_ReportsInstalledIntegration()
    {
        using var repo = new TempGitRepo();
        var installer = new GitInstaller(repo.Git);
        var executable = Path.Combine(Path.GetTempPath(), "dawmerge-tools", "dawmerge.exe");
        await installer.InstallAsync(
            new GitInstallOptions(repo.Root, false, executable, []),
            TestContext.Current.CancellationToken);

        var result = CliHarness.Run(["git", "status", "--repo", repo.Root, "--json"]);

        Assert.Equal(0, result.ExitCode);
        using var document = CliHarness.ParseJsonObject(result);
        var root = document.RootElement;
        Assert.True(root.GetProperty("installed").GetBoolean());
        Assert.True(root.GetProperty("attributesBlockPresent").GetBoolean());
        Assert.Contains(Forward(executable), root.GetProperty("driver").GetString()!, StringComparison.Ordinal);
        var adapters = root.GetProperty("adapters").EnumerateArray().Select(static item => item.GetString()).ToArray();
        Assert.Contains("ableton.als", adapters);
        Assert.Contains("reaper.rpp", adapters);
        Assert.Contains("dawproject", adapters);
    }

    private static string Forward(string path)
    {
        return Path.GetFullPath(path).Replace('\\', '/');
    }

    private static int CountOccurrences(string text, string value)
    {
        var count = 0;
        var index = 0;
        while ((index = text.IndexOf(value, index, StringComparison.Ordinal)) >= 0)
        {
            count++;
            index += value.Length;
        }

        return count;
    }
}