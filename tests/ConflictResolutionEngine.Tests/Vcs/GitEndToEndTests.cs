using System.Text.Json;
using ConflictResolutionEngine.Core.Model;
using ConflictResolutionEngine.Tests.Cli;
using ConflictResolutionEngine.Tests.Fixtures;
using ConflictResolutionEngine.Tests.Merge;
using ConflictResolutionEngine.Vcs.Git;

namespace ConflictResolutionEngine.Tests.Vcs;

public sealed class GitEndToEndTests
{
    [Fact]
    public async Task CleanDisjointEdits_MergeDriverResolvesAllThreeFormats_AndCommitSucceeds()
    {
        Assert.SkipUnless(GitAvailable(), "git executable is not available.");
        var fixtures = CreateFixtures();
        using var repo = new TempGitRepo();
        await InstallAsync(repo);
        foreach (var fixture in fixtures)
        {
            repo.Write(RelativePath(fixture), fixture.Base);
        }

        repo.Commit("base");
        repo.Checkout("ours", create: true);
        foreach (var fixture in fixtures)
        {
            repo.Write(RelativePath(fixture), fixture.EditTrackVolume(fixture.Base, fixture.TrackA, 0.25));
        }

        repo.Commit("ours edits volumes");
        repo.Checkout("main");
        repo.Checkout("theirs", create: true);
        foreach (var fixture in fixtures)
        {
            repo.Write(RelativePath(fixture), fixture.EditTrackName(fixture.Base, fixture.TrackA, "Drums Theirs"));
        }

        repo.Commit("theirs edits names");
        repo.Checkout("ours");

        var merge = repo.Merge("theirs", noCommit: true);

        Assert.True(merge.Succeeded, "git merge failed: " + merge.StdErr);
        foreach (var fixture in fixtures)
        {
            var mergedBytes = File.ReadAllBytes(repo.PathOf(RelativePath(fixture)));
            var graph = fixture.Lift(mergedBytes);
            Assert.Equal(0.25, MergeHarness.NumberField(graph, fixture.TrackA, fixture.VolumeField), 9);
            Assert.Equal("Drums Theirs", MergeHarness.TextField(graph, fixture.TrackA, "name"));
        }

        repo.RunGitOrThrow("commit", "-m", "merge theirs");
        Assert.Equal(string.Empty, repo.Status().Trim());
    }

    [Fact]
    public async Task ConflictingEdits_LeaveUnmergedPath_ResolveListChooseApply_ThenCommit()
    {
        Assert.SkipUnless(GitAvailable(), "git executable is not available.");
        foreach (var fixture in CreateFixtures())
        {
            using var repo = new TempGitRepo();
            await InstallAsync(repo);
            var relativePath = RelativePath(fixture);
            repo.Write(relativePath, fixture.Base);
            repo.Commit("base");
            repo.Checkout("ours", create: true);
            repo.Write(relativePath, fixture.EditTrackVolume(fixture.Base, fixture.TrackA, 0.2));
            repo.Commit("ours volume");
            repo.Checkout("main");
            repo.Checkout("theirs", create: true);
            repo.Write(relativePath, fixture.EditTrackVolume(fixture.Base, fixture.TrackA, 0.3));
            repo.Commit("theirs volume");
            repo.Checkout("ours");

            var merge = repo.Merge("theirs");

            Assert.False(merge.Succeeded, $"Expected a conflict for {fixture.Name}.");
            Assert.Contains("UU " + relativePath, repo.Status(), StringComparison.Ordinal);
            var partialGraph = fixture.Lift(File.ReadAllBytes(repo.PathOf(relativePath)));
            Assert.Equal(0.2, MergeHarness.NumberField(partialGraph, fixture.TrackA, fixture.VolumeField), 9);

            var listed = CliHarness.Run(["resolve", "--repo", repo.Root, "--path", relativePath, "--list", "--json"]);
            Assert.Equal(0, listed.ExitCode);
            string stateId;
            string conflictId;
            using (var document = CliHarness.ParseJsonObject(listed))
            {
                var root = document.RootElement;
                stateId = root.GetProperty("stateId").GetString()!;
                var conflict = Assert.Single(root.GetProperty("conflicts").EnumerateArray());
                conflictId = conflict.GetProperty("id").GetString()!;
                Assert.False(conflict.GetProperty("resolved").GetBoolean());
                var options = conflict.GetProperty("options").EnumerateArray()
                    .Select(static option => option.GetProperty("id").GetString())
                    .ToArray();
                Assert.Contains("theirs", options);
            }

            var applied = CliHarness.Run(
            [
                "resolve",
                "--repo", repo.Root,
                "--state", stateId,
                "--choose", conflictId + "=theirs",
                "--apply",
                "--json",
            ]);
            Assert.Equal(0, applied.ExitCode);
            using (var document = CliHarness.ParseJsonObject(applied))
            {
                var root = document.RootElement;
                Assert.True(root.GetProperty("applied").GetBoolean());
                Assert.Equal(0, root.GetProperty("undecidedConflictIds").GetArrayLength());
                Assert.Equal("git add " + relativePath, root.GetProperty("next").GetString());
            }

            var finalPath = repo.PathOf(relativePath);
            var finalBytes = File.ReadAllBytes(finalPath);
            var finalGraph = fixture.Lift(finalBytes);
            Assert.Equal(0.3, MergeHarness.NumberField(finalGraph, fixture.TrackA, fixture.VolumeField), 9);
            var textconv = CliHarness.Run(["textconv", finalPath]);
            Assert.Equal(0, textconv.ExitCode);
            Assert.NotEqual(string.Empty, textconv.Stdout);

            repo.RunGitOrThrow("add", relativePath);
            repo.RunGitOrThrow("commit", "-m", "resolved conflict for " + fixture.Name);
            Assert.Equal(string.Empty, repo.Status().Trim());
        }
    }

    [Fact]
    public async Task GitDiff_UsesSemanticTextConv_InsteadOfBinaryOrXmlGarbage()
    {
        Assert.SkipUnless(GitAvailable(), "git executable is not available.");
        var fixtures = CreateFixtures();
        using var repo = new TempGitRepo();
        await InstallAsync(repo);
        foreach (var fixture in fixtures)
        {
            repo.Write(RelativePath(fixture), fixture.Base);
        }

        repo.Commit("base");
        repo.Checkout("ours", create: true);
        foreach (var fixture in fixtures)
        {
            repo.Write(RelativePath(fixture), fixture.EditTrackVolume(fixture.Base, fixture.TrackA, 0.25));
        }

        repo.Commit("ours volumes");
        foreach (var fixture in fixtures)
        {
            var relativePath = RelativePath(fixture);
            var diff = repo.RunGit("diff", "main", "ours", "--", relativePath);
            Assert.True(diff.Succeeded, diff.StdErr);
            Assert.DoesNotContain("Binary files", diff.StdOut, StringComparison.Ordinal);
            Assert.DoesNotContain("<?xml", diff.StdOut, StringComparison.Ordinal);
            Assert.Contains("volume = ", diff.StdOut, StringComparison.Ordinal);
        }
    }

    private static IMergeFixture[] CreateFixtures()
    {
        return [new AlsMergeFixture(), new RppMergeFixture(), new DawProjectMergeFixture()];
    }

    private static string RelativePath(IMergeFixture fixture)
    {
        return "projects/" + fixture.FileName;
    }

    private static string DawmergeExecutable =>
        Path.Combine(AppContext.BaseDirectory, OperatingSystem.IsWindows() ? "dawmerge.exe" : "dawmerge");

    private static async Task InstallAsync(TempGitRepo repo)
    {
        Assert.True(File.Exists(DawmergeExecutable), $"The dawmerge executable was not found at '{DawmergeExecutable}'.");
        var installer = new GitInstaller(repo.Git);
        var report = await installer.InstallAsync(
            new GitInstallOptions(repo.Root, false, DawmergeExecutable, []),
            TestContext.Current.CancellationToken);
        Assert.True(report.BlockAdded);
    }

    private static bool GitAvailable()
    {
        try
        {
            return new GitProcess().Run(["--version"]).Succeeded;
        }
        catch (Exception exception) when (exception is IOException or OperationCanceledException)
        {
            return false;
        }
    }
}