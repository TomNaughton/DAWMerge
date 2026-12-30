using System.Text.Json;
using DAWMerge.Desktop;
using DAWMerge.Native.Io;
using DAWMerge.Tests.Fixtures;
using DAWMerge.Tests.Merge;

namespace DAWMerge.Tests.Desktop;

public sealed class WorkspaceTests : IDisposable
{
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("dawmerge-ui-");
    private readonly Workspace _workspace;

    public WorkspaceTests()
    {
        _workspace = new Workspace(_directory.FullName);
    }

    public void Dispose() => _directory.Delete(recursive: true);

    private async Task<JsonElement> RunAsync(object request)
    {
        var response = await _workspace.HandleAsync(JsonSerializer.SerializeToElement(request), TestContext.Current.CancellationToken);
        return JsonSerializer.SerializeToElement(response, JsonSerializerOptions.Web);
    }

    [Fact]
    public async Task PerforceSetup_AcceptsOnlyServerAddressesWithoutCommandOrCredentialSyntax()
    {
        var name = VersionControl.Operations.Keys.Single(k => k.StartsWith("Perforce · Choose server", StringComparison.Ordinal));
        var repo = _directory.FullName;
        foreach (var invalid in new[] { "rsh:local:1666", "host:0", "host:65536", "user@host:1666", "host:1666\n" })
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                RunAsync(new { action = "vcs", name, repo, value = invalid, other = "studio" }));
        }

        var result = await RunAsync(new { action = "vcs", name, repo, value = "ssl:studio.example:1666", other = "studio" });
        Assert.Equal(0, result.GetProperty("code").GetInt32());
        Assert.Empty(_directory.EnumerateFileSystemInfos());
    }

    [Fact]
    public async Task Trust_RequiresExplicitMatchingSslServerAndFingerprint()
    {
        var select = VersionControl.Operations.Keys.Single(k => k.StartsWith("Perforce · Choose server", StringComparison.Ordinal));
        var name = VersionControl.Operations.Keys.Single(k => k.StartsWith("Perforce · Trust SSL server", StringComparison.Ordinal));
        var repo = _directory.FullName;
        const string server = "ssl:studio.example:1666";
        var fingerprint = string.Join(':', Enumerable.Repeat("AA", 20));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            RunAsync(new { action = "vcs", name, repo, value = server, other = fingerprint }));
        await RunAsync(new { action = "vcs", name = select, repo, value = server, other = "studio" });
        foreach (var bad in new[] { "-y", "AA:BB", fingerprint + ":AB", fingerprint + " -f" })
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                RunAsync(new { action = "vcs", name, repo, value = server, other = bad }));
        }

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            RunAsync(new { action = "vcs", name, repo, value = "ssl:other.example:1666", other = fingerprint }));
    }

    [Fact]
    public async Task Export_RequiresFreshJsonDestination()
    {
        var path = Path.Combine(_directory.FullName, "decisions.json");
        var data = new[] { new { conflictId = "track-1", optionId = "theirs" } };
        var request = new { action = "export", path, data };
        await RunAsync(request);
        await Assert.ThrowsAsync<IOException>(() => RunAsync(request));
        await Assert.ThrowsAsync<InvalidDataException>(() => RunAsync(new { action = "export", path = path + ".rpp", data }));
        Assert.Equal(JsonSerializer.Serialize(data), File.ReadAllText(path));
    }

    [Fact]
    public async Task EmptyPerforceSelection_NeverResolvesAllByDefault()
    {
        string[] args = ["p4", "--repo", _directory.FullName, "resolve"];
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => RunAsync(new { action = "tool", args }));
        Assert.Contains("Select a file", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(5)]
    [InlineData(10)]
    [InlineData(25)]
    [InlineData(39)]
    [InlineData(40)]
    [InlineData(41)]
    [InlineData(50)]
    [InlineData(100)]
    [InlineData(250)]
    [InlineData(500)]
    [InlineData(1000)]
    public async Task ManyTracks_OneHiddenConflictBlocksSave(int count)
    {
        var builder = RppFixtureBuilder.Create("desktop");
        for (var i = 0; i < count; i++)
        {
            builder.WithTrack($"Track {i % 7}");
        }

        var project = builder.BuildText();
        string[] paths = [Path.Combine(_directory.FullName, "base.rpp"),
            Path.Combine(_directory.FullName, "ours.rpp"), Path.Combine(_directory.FullName, "theirs.rpp")];
        AtomicFile.WriteAllText(paths[0], project);
        AtomicFile.WriteAllText(paths[1], project.Replace("VOLPAN 0.75", "VOLPAN 0.2", StringComparison.Ordinal));
        AtomicFile.WriteAllText(paths[2], project.Replace("VOLPAN 0.75", "VOLPAN 0.3", StringComparison.Ordinal));
        var review = await RunAsync(new { action = "review", paths });
        var ids = review.GetProperty("conflicts").EnumerateArray().Select(c => c.GetProperty("id").GetString()!).ToArray();
        Assert.Equal(count, ids.Length);
        Assert.Distinct(ids);
        var choices = ids.Skip(1).ToDictionary(id => id, _ => "theirs");
        var output = review.GetProperty("output").GetString()!;
        var save = new { action = "save", choices, output };
        await Assert.ThrowsAsync<InvalidOperationException>(() => RunAsync(save));
        Assert.False(File.Exists(output));
        choices.Add(ids[0], "ours");
        await RunAsync(save);
        var result = File.ReadAllText(output);
        Assert.Equal(count - 1, result.Split("VOLPAN 0.3", StringSplitOptions.None).Length - 1);
        Assert.Equal(1, result.Split("VOLPAN 0.2", StringSplitOptions.None).Length - 1);
    }

    [Fact]
    public async Task RejectsUnlistedOperationsAndInvalidReviewKeys()
    {
        await Assert.ThrowsAsync<InvalidOperationException>(() => RunAsync(new
        {
            action = "vcs", repo = _directory.FullName, name = "unknown", value = "",
        }));
        await Assert.ThrowsAsync<InvalidDataException>(() => RunAsync(new { action = "resume", key = "../elsewhere" }));
        string[] args = ["resolve", "--state", "../elsewhere", "--apply"];
        await Assert.ThrowsAsync<InvalidOperationException>(() => RunAsync(new { action = "tool", args }));
    }

    [Theory]
    [InlineData("als")]
    [InlineData("rpp")]
    [InlineData("dawproject")]
    public async Task ReviewAndSave_PreservesInputsAndValidatesDecisions(string format)
    {
        IMergeFixture fixture = format switch
        {
            "als" => new AlsMergeFixture(),
            "rpp" => new RppMergeFixture(),
            _ => new DawProjectMergeFixture(),
        };
        string[] names = ["base", "ours", "theirs"];
        var paths = names.Select(n => Path.Combine(_directory.FullName, n + "." + format)).ToArray();
        var original = fixture.Base;
        var ours = fixture.EditTrackVolume(original, fixture.TrackA, 0.2);
        var theirs = fixture.EditTrackVolume(original, fixture.TrackA, 0.3);
        AtomicFile.WriteAllBytes(paths[0], original);
        AtomicFile.WriteAllBytes(paths[1], ours);
        AtomicFile.WriteAllBytes(paths[2], theirs);
        var review = await RunAsync(new { action = "review", paths });
        var row = Assert.Single(review.GetProperty("conflicts").EnumerateArray());
        var output = review.GetProperty("output").GetString()!;
        var choices = new Dictionary<string, string>();
        var save = new { action = "save", output, choices };
        await Assert.ThrowsAsync<InvalidOperationException>(() => RunAsync(save));
        var id = row.GetProperty("id").GetString()!;
        choices[id] = "invalid";
        await Assert.ThrowsAsync<InvalidOperationException>(() => RunAsync(save));
        Assert.False(File.Exists(output));
        choices[id] = "theirs";
        await RunAsync(new { action = "checkpoint", output, choices });
        var snapshots = await RunAsync(new { action = "reviews" });
        var key = Assert.Single(snapshots.EnumerateArray()).GetProperty("key").GetString();
        var resumed = await RunAsync(new { action = "resume", key });
        Assert.Equal("theirs", resumed.GetProperty("choices").GetProperty(id).GetString());
        await RunAsync(save);
        var merged = fixture.Lift(File.ReadAllBytes(output));
        Assert.Equal(0.3, MergeHarness.NumberField(merged, fixture.TrackA, fixture.VolumeField), 6);
        await Assert.ThrowsAsync<IOException>(() => RunAsync(save));
        await Assert.ThrowsAsync<IOException>(() => RunAsync(new { action = "save", output = paths[1], choices }));
        Assert.Equal(original, File.ReadAllBytes(paths[0]));
        Assert.Equal(ours, File.ReadAllBytes(paths[1]));
        Assert.Equal(theirs, File.ReadAllBytes(paths[2]));
        AtomicFile.WriteAllBytes(paths[1], original);
        await Assert.ThrowsAsync<InvalidOperationException>(() => RunAsync(new { action = "resume", key }));
        await Assert.ThrowsAsync<InvalidOperationException>(() => RunAsync(new { action = "check" }));
        var clean = await RunAsync(new { action = "review", paths });
        Assert.Empty(clean.GetProperty("conflicts").EnumerateArray());
        choices.Clear();
        var copy = Path.Combine(_directory.FullName, "fast." + format);
        await RunAsync(new { action = "save", output = copy, choices });
        Assert.Equal(theirs, File.ReadAllBytes(copy));
        AtomicFile.WriteAllBytes(paths[0], []);
        await Assert.ThrowsAnyAsync<Exception>(() => RunAsync(new { action = "review", paths }));
    }
}
