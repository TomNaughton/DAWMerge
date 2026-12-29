using System.Text.Json;
using DAWMerge.Core.State;
using DAWMerge.Desktop;
using DAWMerge.Native.Io;
using DAWMerge.Tests.Fixtures;
using DAWMerge.Tests.Merge;
using DAWMerge.Vcs.Git;

namespace DAWMerge.Tests.Desktop;

public sealed class ReviewSafetyTests
{
    private static async Task<JsonElement> SendAsync(Workspace host, object command)
    {
        var data = await host.HandleAsync(JsonSerializer.SerializeToElement(command), TestContext.Current.CancellationToken);
        return JsonSerializer.SerializeToElement(data, JsonSerializerOptions.Web);
    }

    [Fact]
    public async Task Driver_ResumeDetectsASecondEditorAndExternalChanges()
    {
        using var repo = new TempGitRepo();
        var f = new RppMergeFixture();
        var original = repo.Write("base.rpp", f.Base);
        var incoming = repo.Write("incoming.rpp", f.EditTrackVolume(f.Base, f.TrackA, 0.3));
        var current = repo.Write("session.rpp", f.EditTrackVolume(f.Base, f.TrackA, 0.2));
        var driver = new GitDriverCommand();
        Assert.Equal(1, driver.Run(repo.Root, new GitDriverArgs(original, current, incoming, 7, "session.rpp"),
            TextWriter.Null, TestContext.Current.CancellationToken));
        var first = new Workspace(repo.PathOf("review"));
        var second = new Workspace(repo.PathOf("review"));
        var states = await SendAsync(first, new { action = "driverStates", repo = repo.Root });
        var id = Assert.Single(states.EnumerateArray()).GetProperty("id").GetString();
        var open = new { action = "driverReview", repo = repo.Root, state = id };
        var model = await SendAsync(first, open);
        await SendAsync(second, open);
        var key = Assert.Single(model.GetProperty("conflicts").EnumerateArray()).GetProperty("id").GetString()!;
        var choices = new Dictionary<string, string> { [key] = "theirs" };
        await SendAsync(first, new { action = "checkpoint", choices });
        var apply = new { action = "driverApply", choices };
        await Assert.ThrowsAsync<IOException>(() => SendAsync(second, apply));
        var resumed = await SendAsync(second, open);
        Assert.Equal("theirs", resumed.GetProperty("choices").GetProperty(key).GetString());
        var partial = File.ReadAllBytes(current);
        AtomicFile.WriteAllBytes(current, f.Base);
        await Assert.ThrowsAsync<IOException>(() => SendAsync(second, apply));
        Assert.Equal(f.Base, File.ReadAllBytes(current));
        AtomicFile.WriteAllBytes(current, partial);
        await SendAsync(second, open);
        choices[key] = "ours";
        await SendAsync(second, apply);
        var graph = f.Lift(File.ReadAllBytes(current));
        Assert.Equal(0.2, MergeHarness.NumberField(graph, f.TrackA, f.VolumeField), 5);
        var saved = Assert.Single(new MergeStateStore(repo.StateDirectory).List());
        Assert.True(saved.Applied);
        Assert.Equal(2, saved.Decisions.Count);
        Assert.Equal("", repo.RunGit("diff", "--cached", "--name-only").StdOut);
    }

    [Fact]
    public async Task Replacement_IsBoundToTheExactPathAndContents()
    {
        using var repo = new TempGitRepo();
        var f = new RppMergeFixture();
        string[] paths = [repo.Write("a.rpp", f.Base), repo.Write("b.rpp", f.Base), repo.Write("c.rpp", f.Base)];
        var output = repo.WriteText("b merged.rpp", "previous");
        var host = new Workspace(repo.PathOf("reviews"));
        var opened = await SendAsync(host, new { action = "review", paths });
        Assert.NotEqual(output, opened.GetProperty("output").GetString());
        await Assert.ThrowsAsync<IOException>(() => SendAsync(host, new { action = "destination", output = paths[0] }));
        var preview = new { action = "destination", output };
        var before = await SendAsync(host, preview);
        var choices = new Dictionary<string, string>();
        AtomicFile.WriteAllText(output, "changed");
        await Assert.ThrowsAsync<IOException>(() => SendAsync(host, new { action = "save", output, choices, replace = before.GetProperty("replace") }));
        Assert.Equal("changed", File.ReadAllText(output));
        var fresh = await SendAsync(host, preview);
        var save = new { action = "save", output, choices, replace = fresh.GetProperty("replace") };
        await SendAsync(host, save);
        Assert.Equal(f.Base, File.ReadAllBytes(output));
        await Assert.ThrowsAsync<IOException>(() => SendAsync(host, save));
    }
}
