using System.Text;
using System.Text.Json;
using ConflictResolutionEngine.Cli.Commands;
using ConflictResolutionEngine.Tests.Core;

namespace ConflictResolutionEngine.Tests.Merge;

public sealed class CliMergeSmokeTests
{
    [Fact]
    public void CleanMerge_WritesMergedFileAndExitsZero()
    {
        var fixture = new AlsMergeFixture();
        var ours = fixture.EditTrackVolume(fixture.Base, fixture.TrackA, 0.25);
        var theirs = fixture.EditTrackName(fixture.Base, fixture.TrackA, "Drums CLI");
        using var directory = new TestDirectory();

        var (exit, stdout, stderr) = RunCli(
            directory,
            fixture.FileName,
            fixture.Base,
            ours,
            theirs,
            ["--no-state"]);

        Assert.Equal(MergeCommand.ExitSuccess, exit);
        Assert.Equal(string.Empty, stderr);
        Assert.Contains("status: Clean", stdout, StringComparison.Ordinal);
        Assert.Contains("self-check: passed", stdout, StringComparison.Ordinal);
        Assert.Contains("state: (disabled)", stdout, StringComparison.Ordinal);
        var merged = fixture.Lift(File.ReadAllBytes(directory.PathOf("out/project.als")));
        Assert.Equal(0.25, MergeHarness.NumberField(merged, fixture.TrackA, fixture.VolumeField), 9);
        Assert.Equal("Drums CLI", MergeHarness.TextField(merged, fixture.TrackA, "name"));
    }

    [Fact]
    public void CleanMerge_Json_ReportsStatusAndHashes()
    {
        var fixture = new AlsMergeFixture();
        var ours = fixture.EditTrackVolume(fixture.Base, fixture.TrackA, 0.25);
        var theirs = fixture.EditTrackName(fixture.Base, fixture.TrackA, "Drums CLI");
        using var directory = new TestDirectory();

        var (exit, stdout, _) = RunCli(
            directory,
            fixture.FileName,
            fixture.Base,
            ours,
            theirs,
            ["--no-state", "--json"]);

        Assert.Equal(MergeCommand.ExitSuccess, exit);
        using var document = JsonDocument.Parse(stdout);
        var root = document.RootElement;
        Assert.True(root.GetProperty("ok").GetBoolean());
        Assert.Equal(0, root.GetProperty("exitCode").GetInt32());
        Assert.Equal("Clean", root.GetProperty("status").GetString());
        Assert.True(root.GetProperty("selfCheckPassed").GetBoolean());
        Assert.Equal(64, root.GetProperty("mergedHash").GetString()!.Length);
        Assert.Equal(JsonValueKind.Null, root.GetProperty("error").ValueKind);
        Assert.Equal(0, root.GetProperty("conflicts").GetArrayLength());
    }

    [Fact]
    public void ConflictedMerge_ExitsOne_AndDecisionsFileResolvesIt()
    {
        var fixture = new AlsMergeFixture();
        var ours = fixture.EditTrackVolume(fixture.Base, fixture.TrackA, 0.2);
        var theirs = fixture.EditTrackVolume(fixture.Base, fixture.TrackA, 0.3);
        using var directory = new TestDirectory();

        var (exit, stdout, _) = RunCli(
            directory,
            fixture.FileName,
            fixture.Base,
            ours,
            theirs,
            ["--no-state", "--json"]);
        Assert.Equal(MergeCommand.ExitConflicts, exit);
        string conflictId;
        using (var document = JsonDocument.Parse(stdout))
        {
            var root = document.RootElement;
            Assert.False(root.GetProperty("ok").GetBoolean());
            Assert.Equal("Conflicted", root.GetProperty("status").GetString());
            var conflict = Assert.Single(root.GetProperty("conflicts").EnumerateArray());
            conflictId = conflict.GetProperty("id").GetString()!;
        }

        Assert.True(File.Exists(directory.PathOf("out/project.als")));
        var decisionsPath = directory.WriteFile(
            "decisions.json",
            "[{\"conflictId\":\"" + conflictId + "\",\"optionId\":\"theirs\"}]");
        var (resolvedExit, resolvedOut, _) = RunCli(
            directory,
            fixture.FileName,
            fixture.Base,
            ours,
            theirs,
            ["--no-state", "--decisions", decisionsPath]);
        Assert.Equal(MergeCommand.ExitSuccess, resolvedExit);
        Assert.Contains("status: AutoResolved", resolvedOut, StringComparison.Ordinal);
        Assert.Contains("self-check: passed", resolvedOut, StringComparison.Ordinal);
        Assert.Contains("conflicts: 1", resolvedOut, StringComparison.Ordinal);
        var merged = fixture.Lift(File.ReadAllBytes(directory.PathOf("out/project.als")));
        Assert.Equal(0.3, MergeHarness.NumberField(merged, fixture.TrackA, fixture.VolumeField), 9);
        Assert.False(File.Exists(Path.Combine(directory.Root, ".dawmerge")));
    }

    [Fact]
    public void UnsupportedFormat_ExitsThreeWithErrorCode()
    {
        using var directory = new TestDirectory();
        var (exit, stdout, _) = RunCli(
            directory,
            "notes.xyz",
            Encoding.UTF8.GetBytes("base"),
            Encoding.UTF8.GetBytes("ours"),
            Encoding.UTF8.GetBytes("theirs"),
            ["--no-state", "--json"]);

        Assert.Equal(MergeCommand.ExitUnsupportedOrCorrupt, exit);
        using var document = JsonDocument.Parse(stdout);
        var root = document.RootElement;
        Assert.False(root.GetProperty("ok").GetBoolean());
        Assert.Equal("Unsupported", root.GetProperty("status").GetString());
        Assert.Equal("unsupported-format", root.GetProperty("error").GetProperty("code").GetString());
    }

    [Fact]
    public void CorruptInput_ExitsThreeWithCorruptErrorCode()
    {
        var fixture = new RppMergeFixture();
        var theirs = fixture.EditTrackName(fixture.Base, fixture.TrackC, "Keys Theirs");
        var corrupt = Encoding.UTF8.GetBytes("<REAPER_PROJECT 0.1 \"7.0\" 1\n  <TRACK\n");
        using var directory = new TestDirectory();

        var (exit, stdout, _) = RunCli(
            directory,
            fixture.FileName,
            fixture.Base,
            corrupt,
            theirs,
            ["--no-state", "--json"]);

        Assert.Equal(MergeCommand.ExitUnsupportedOrCorrupt, exit);
        using var document = JsonDocument.Parse(stdout);
        var root = document.RootElement;
        Assert.Equal("Corrupt", root.GetProperty("status").GetString());
        var code = root.GetProperty("error").GetProperty("code").GetString();
        Assert.NotNull(code);
        Assert.StartsWith("corrupt-", code, StringComparison.Ordinal);
    }

    [Fact]
    public void MissingRequiredOption_ExitsTwoAndWritesStderr()
    {
        using var directory = new TestDirectory();
        var (exit, stdout, stderr) = RunCli(directory, "project.als", [0x01], [0x02], [0x03], [], includeOut: false);

        Assert.Equal(MergeCommand.ExitUsage, exit);
        Assert.Equal(string.Empty, stdout);
        Assert.Contains("--out", stderr, StringComparison.Ordinal);
    }

    [Fact]
    public void Help_PrintsUsageAndExitsZero()
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();

        var exit = MergeCommand.Run(["--help"], stdout, stderr);

        Assert.Equal(MergeCommand.ExitSuccess, exit);
        Assert.Contains("usage: dawmerge merge", stdout.ToString(), StringComparison.Ordinal);
        Assert.Equal(string.Empty, stderr.ToString());
    }

    private static (int Exit, string Stdout, string Stderr) RunCli(
        TestDirectory directory,
        string fileName,
        byte[] baseBytes,
        byte[] oursBytes,
        byte[] theirsBytes,
        string[] extra,
        bool includeOut = true)
    {
        var basePath = WriteBytes(directory, "in/base-" + fileName, baseBytes);
        var oursPath = WriteBytes(directory, "in/ours-" + fileName, oursBytes);
        var theirsPath = WriteBytes(directory, "in/theirs-" + fileName, theirsBytes);
        var outPath = directory.PathOf("out/" + fileName);
        var args = new List<string>
        {
            "--base", basePath,
            "--ours", oursPath,
            "--theirs", theirsPath,
        };
        if (includeOut)
        {
            args.Add("--out");
            args.Add(outPath);
        }

        args.AddRange(extra);
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var exit = MergeCommand.Run([.. args], stdout, stderr);
        return (exit, stdout.ToString(), stderr.ToString());
    }

    private static string WriteBytes(TestDirectory directory, string relativePath, byte[] bytes)
    {
        var path = directory.PathOf(relativePath);
        var parent = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(parent))
        {
            Directory.CreateDirectory(parent);
        }

        File.WriteAllBytes(path, bytes);
        return path;
    }
}