using ConflictResolutionEngine.Cli;
using ConflictResolutionEngine.Core.Model;
using ConflictResolutionEngine.Core.State;
using ConflictResolutionEngine.Tests.Cli;
using ConflictResolutionEngine.Tests.Core;

namespace ConflictResolutionEngine.Tests.Hardening;

public sealed class StateCommandsTests
{
    [Fact]
    public void StateListShowPrune_FollowTheJsonContract()
    {
        using var directory = new TestDirectory();
        var stateDirectory = directory.PathOf(".dawmerge/state");
        var store = new MergeStateStore(stateDirectory);
        var now = DateTimeOffset.UtcNow;
        var old = new MergeState
        {
            Id = new StateId("s-oldapplied"),
            ProjectPath = "projects/song.als",
            FormatId = "ableton.als",
            ToolVersion = "0.1.0",
            CreatedAtUtc = now.AddDays(-40),
            Status = MergeStateStatus.Conflicted,
            Conflicts = [new ConflictStateRecord("C-1", "FieldValue", EntityId.None, "volume")],
            Applied = true,
            Vcs = VcsKinds.Git,
            VcsFile = "projects/song.als",
        };
        var fresh = new MergeState
        {
            Id = new StateId("s-fresh"),
            ProjectPath = "projects/song.als",
            FormatId = "ableton.als",
            ToolVersion = "0.1.0",
            CreatedAtUtc = now.AddDays(-1),
            Status = MergeStateStatus.Clean,
            Vcs = VcsKinds.Git,
        };
        store.Save(old);
        store.SaveInputs(old.Id, [1, 2, 3], [4, 5], [6]);
        store.Save(fresh);
        store.SaveInputs(fresh.Id, [1], [2], [3]);

        var list = CliHarness.Run(["state", "list", "--repo", directory.Root, "--json"]);
        Assert.Equal(ExitCodes.Success, list.ExitCode);
        Assert.Equal(string.Empty, list.Stderr);
        long oldBytes;
        using (var document = CliHarness.ParseJsonObject(list))
        {
            var root = document.RootElement;
            Assert.True(root.GetProperty("ok").GetBoolean());
            Assert.Equal(2, root.GetProperty("count").GetInt32());
            var states = root.GetProperty("states").EnumerateArray().ToArray();
            Assert.Equal("s-fresh", states[0].GetProperty("id").GetString());
            Assert.Equal("s-oldapplied", states[1].GetProperty("id").GetString());
            Assert.True(states[1].GetProperty("applied").GetBoolean());
            oldBytes = states[1].GetProperty("storedBytes").GetInt64();
            Assert.True(oldBytes > 0);
        }

        var textList = CliHarness.Run(["state", "list", "--repo", directory.Root]);
        Assert.Equal(ExitCodes.Success, textList.ExitCode);
        Assert.Contains("s-oldapplied", textList.Stdout, StringComparison.Ordinal);

        var show = CliHarness.Run(["state", "show", "s-oldapplied", "--repo", directory.Root, "--json"]);
        Assert.Equal(ExitCodes.Success, show.ExitCode);
        using (var document = CliHarness.ParseJsonObject(show))
        {
            var state = document.RootElement.GetProperty("state");
            Assert.Equal("s-oldapplied", state.GetProperty("id").GetString());
            Assert.True(state.GetProperty("applied").GetBoolean());
            Assert.Equal("Conflicted", state.GetProperty("status").GetString());
            var conflict = Assert.Single(state.GetProperty("conflicts").EnumerateArray());
            Assert.Equal("C-1", conflict.GetProperty("id").GetString());
        }

        var missing = CliHarness.Run(["state", "show", "s-missing", "--repo", directory.Root, "--json"]);
        Assert.Equal(ExitCodes.ConflictsOrFailed, missing.ExitCode);
        using (var document = CliHarness.ParseJsonObject(missing))
        {
            Assert.Equal("state-not-found", document.RootElement.GetProperty("error").GetProperty("code").GetString());
        }

        var dryRun = CliHarness.Run(
            ["state", "prune", "--older-than", "30d", "--dry-run", "--repo", directory.Root, "--json"]);
        Assert.Equal(ExitCodes.Success, dryRun.ExitCode);
        using (var document = CliHarness.ParseJsonObject(dryRun))
        {
            var root = document.RootElement;
            Assert.True(root.GetProperty("dryRun").GetBoolean());
            var pruned = Assert.Single(root.GetProperty("pruned").EnumerateArray());
            Assert.Equal("s-oldapplied", pruned.GetProperty("id").GetString());
            Assert.Equal(oldBytes, root.GetProperty("freedBytes").GetInt64());
        }

        Assert.True(Directory.Exists(store.StateDirectoryFor(old.Id)));

        var applied = CliHarness.Run(
            ["state", "prune", "--older-than", "30d", "--applied-only", "--repo", directory.Root, "--json"]);
        Assert.Equal(ExitCodes.Success, applied.ExitCode);
        using (var document = CliHarness.ParseJsonObject(applied))
        {
            var pruned = Assert.Single(document.RootElement.GetProperty("pruned").EnumerateArray());
            Assert.Equal("s-oldapplied", pruned.GetProperty("id").GetString());
        }

        Assert.False(Directory.Exists(store.StateDirectoryFor(old.Id)));
        Assert.True(Directory.Exists(store.StateDirectoryFor(fresh.Id)));

        var all = CliHarness.Run(["state", "prune", "--repo", directory.Root]);
        Assert.Equal(ExitCodes.Success, all.ExitCode);
        Assert.Contains("pruned s-fresh", all.Stdout, StringComparison.Ordinal);
        Assert.False(Directory.Exists(store.StateDirectoryFor(fresh.Id)));
        Assert.Empty(store.List());
    }

    [Fact]
    public void StatePrune_InvalidOlderThan_IsAUsageError()
    {
        using var directory = new TestDirectory();

        var result = CliHarness.Run(["state", "prune", "--older-than", "soon", "--repo", directory.Root, "--json"]);

        Assert.Equal(ExitCodes.UsageError, result.ExitCode);
        using var document = CliHarness.ParseJsonObject(result);
        Assert.Equal("usage", document.RootElement.GetProperty("error").GetProperty("code").GetString());
    }
}
