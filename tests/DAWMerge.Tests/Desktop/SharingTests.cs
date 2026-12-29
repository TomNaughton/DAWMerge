using System.Text.Json;
using DAWMerge.Core.Config;
using DAWMerge.Core.State;
using DAWMerge.Desktop;
using DAWMerge.Tests.Fixtures;
using DAWMerge.Tests.Merge;
using DAWMerge.Vcs.Perforce;

namespace DAWMerge.Tests.Desktop;

public sealed class SharingTests
{
    [Fact]
    public void PolicyMatrix_IsIndependentOfProviderAndMode()
    {
        foreach (var verdict in Enum.GetValues<VerificationVerdict>())
        {
            Assert.Equal(verdict switch
            {
                VerificationVerdict.Verified => "Allow",
                VerificationVerdict.Failed => "Review",
                _ => "Confirm",
            }, SharingPolicy.Evaluate("Standard", verdict));
            Assert.Equal(verdict switch
            {
                VerificationVerdict.Verified => "Allow",
                VerificationVerdict.VerifiedWithWarnings => "Confirm",
                _ => "Block",
            }, SharingPolicy.Evaluate("Require evidence", verdict));
            Assert.Equal(verdict == VerificationVerdict.Verified ? "Allow" : "Block", SharingPolicy.Evaluate("Strict", verdict));
        }
    }

    private static async Task<JsonElement> RunAsync(Workspace host, object command)
    {
        var result = await host.HandleAsync(JsonSerializer.SerializeToElement(command), TestContext.Current.CancellationToken);
        return JsonSerializer.SerializeToElement(result, JsonSerializerOptions.Web);
    }

    [Fact]
    public async Task GitPush_ReviewsCommitsAndRejectsChangedPolicyOrReplayedTicket()
    {
        using var repo = new TempGitRepo();
        using var remote = new TempGitRepo();
        var host = new Workspace(repo.PathOf("reviews"));
        repo.RunGitOrThrow("remote", "add", "team", remote.Root);
        repo.Write("nested/lead vocal.rpp", new RppMergeFixture().Base);
        repo.Commit("project");
        repo.WriteText("Notes.md", "synthetic");
        var expected = repo.Commit("notes");
        var request = new { action = "previewShare", repo = repo.Root, provider = "Git", destination = "team", branch = "mix" };
        var review = await RunAsync(host, request);
        var preview = review.GetProperty("preview");
        Assert.True(preview.GetProperty("needsConfirmation").GetBoolean());
        Assert.Equal(2, preview.GetProperty("items").GetArrayLength());
        await RunAsync(host, new { action = "policy", repo = repo.Root, update = "Strict" });
        await Assert.ThrowsAsync<InvalidOperationException>(() => RunAsync(host,
            new { action = "publish", ticket = review.GetProperty("ticket"), acknowledge = true }));
        var blocked = await RunAsync(host, request);
        Assert.True(blocked.GetProperty("preview").GetProperty("blocked").GetBoolean());
        Assert.False(remote.RunGit("rev-parse", "--verify", "mix").Succeeded);
        await RunAsync(host, new { action = "policy", repo = repo.Root, update = "Standard" });
        var fresh = await RunAsync(host, request);
        var send = new { action = "publish", ticket = fresh.GetProperty("ticket"), acknowledge = true };
        var result = await RunAsync(host, send);
        Assert.True(result.GetProperty("code").GetInt32() == 0, result.GetProperty("output").GetString());
        Assert.Equal(expected, remote.RunGit("rev-parse", "mix").StdOut.Trim());
        await Assert.ThrowsAsync<InvalidOperationException>(() => RunAsync(host, send));
        await Assert.ThrowsAsync<InvalidOperationException>(() => RunAsync(host, request));
    }

    [Fact]
    public async Task Submit_RechecksWorkspaceBytesAndOnlySubmitsOnce()
    {
        using var repo = new TempGitRepo();
        using var shim = new FakeP4Shim();
        var file = repo.Write("sound.rpp", new RppMergeFixture().Base);
        shim.AddRule(["-ztag", "info"], $"... clientRoot {repo.Root}\n... clientName studio\n... serverAddress local\n");
        shim.AddRule(["-ztag", "opened", "-c", "24"], "... depotFile //sound/a.rpp\n... action edit\n... change 24\n");
        shim.AddRule(["-ztag", "where", "//sound/a.rpp"], $"... path {file}\n");
        shim.AddRule(["submit", "-c", "24"], "Change 24 submitted.");
        var host = new Workspace(repo.PathOf("reviews"), new PerforceClient(new PerforceConfig { P4Executable = shim.Executable }));
        var request = new { action = "previewShare", repo = repo.Root, provider = "Perforce", destination = "24", branch = "" };
        var stale = await RunAsync(host, request);
        repo.WriteText("sound.rpp", "changed");
        await Assert.ThrowsAsync<InvalidOperationException>(() => RunAsync(host,
            new { action = "publish", ticket = stale.GetProperty("ticket"), acknowledge = true }));
        Assert.False(shim.WasInvoked("submit"));
        var fresh = await RunAsync(host, request);
        var send = new { action = "publish", ticket = fresh.GetProperty("ticket"), acknowledge = true };
        var result = await RunAsync(host, send);
        Assert.Equal(0, result.GetProperty("code").GetInt32());
        await Assert.ThrowsAsync<InvalidOperationException>(() => RunAsync(host, send));
        Assert.Equal(1, shim.CountInvocations("submit"));
    }
}
