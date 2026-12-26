using System.Text;
using ConflictResolutionEngine.Tests.Cli;
using ConflictResolutionEngine.Tests.Core;
using ConflictResolutionEngine.Tests.Fixtures;
using ConflictResolutionEngine.Tests.Merge;
using ConflictResolutionEngine.Vcs.Perforce;

namespace ConflictResolutionEngine.Tests.Vcs;

public sealed class P4TriggerTests
{
    private const string Change = "42";

    [Fact]
    public async Task ValidProjectFile_ReportsOkAndIgnoresNonProjectFiles()
    {
        var fixture = new AlsMergeFixture();
        using var shim = new FakeP4Shim();
        shim.AddRule(
            ["-ztag", "describe", "-s", Change],
            stdout: Describe(("//depot/projects/project.als", "edit"), ("//depot/projects/notes.txt", "add")));
        shim.AddFileRule(["print", "-q", "//depot/projects/project.als@=" + Change], fixture.Base);
        shim.AddFileRule(["print", "-q", "//depot/projects/project.als#head"], fixture.Base);

        var report = await RunAsync(shim);

        Assert.Equal(0, report.ExitCode);
        var file = Assert.Single(report.Files);
        Assert.True(file.Ok);
        Assert.Equal("//depot/projects/project.als", file.DepotPath);
        Assert.Equal(fixture.Base.Length, file.PreviousHeadBytes);
        Assert.Equal(["DAWMERGE: //depot/projects/project.als: OK"], report.OutputLines);
    }

    [Fact]
    public async Task TruncatedProject_FailsParseWithFailedLine()
    {
        var fixture = new AlsMergeFixture();
        var truncated = fixture.Base[..Math.Min(16, fixture.Base.Length)];
        using var shim = new FakeP4Shim();
        shim.AddRule(
            ["-ztag", "describe", "-s", Change],
            stdout: Describe(("//depot/projects/project.als", "edit")));
        shim.AddFileRule(["print", "-q", "//depot/projects/project.als@=" + Change], truncated);

        var report = await RunAsync(shim);

        Assert.Equal(1, report.ExitCode);
        var file = Assert.Single(report.Files);
        Assert.False(file.Ok);
        Assert.Equal("parse-failed", file.Code);
        Assert.Contains("FAILED: parse-failed", Assert.Single(report.OutputLines), StringComparison.Ordinal);
    }

    [Fact]
    public async Task DuplicateIdProject_FailsValidation()
    {
        var builder = AlsFixtureBuilder.Create();
        builder.WithTrack("Drums", "MidiTrack", 5);
        builder.WithTrack("Drums Copy", "MidiTrack", 5);
        var bytes = builder.BuildBytes();
        using var shim = new FakeP4Shim();
        shim.AddRule(
            ["-ztag", "describe", "-s", Change],
            stdout: Describe(("//depot/projects/duplicate.als", "edit")));
        shim.AddFileRule(["print", "-q", "//depot/projects/duplicate.als@=" + Change], bytes);

        var report = await RunAsync(shim);

        Assert.Equal(1, report.ExitCode);
        var file = Assert.Single(report.Files);
        Assert.False(file.Ok);
        Assert.NotNull(file.Code);
        Assert.Contains("FAILED:", Assert.Single(report.OutputLines), StringComparison.Ordinal);
    }

    [Fact]
    public async Task NonProjectFilesOnly_SucceedWithoutInvokingPrint()
    {
        using var shim = new FakeP4Shim();
        shim.AddRule(
            ["-ztag", "describe", "-s", Change],
            stdout: Describe(("//depot/docs/readme.md", "edit")));

        var report = await RunAsync(shim);

        Assert.Equal(0, report.ExitCode);
        Assert.Empty(report.Files);
        Assert.Empty(report.OutputLines);
        Assert.False(shim.WasInvoked("print", "-q"));
    }

    [Fact]
    public void CliTriggerCommand_PrintsProtocolLinesAndReturnsExitCode()
    {
        var fixture = new AlsMergeFixture();
        using var work = new TestDirectory();
        using var shim = new FakeP4Shim();
        shim.AddRule(
            ["-ztag", "describe", "-s", Change],
            stdout: Describe(("//depot/projects/project.als", "edit")));
        shim.AddFileRule(["print", "-q", "//depot/projects/project.als@=" + Change], fixture.Base);
        shim.AddFileRule(["print", "-q", "//depot/projects/project.als#head"], fixture.Base);
        WriteConfig(work, shim.Executable);

        var ok = CliHarness.Run(["p4", "trigger", "change-content", Change, "--repo", work.Root]);

        Assert.Equal(0, ok.ExitCode);
        Assert.Contains("DAWMERGE: //depot/projects/project.als: OK", ok.Stdout, StringComparison.Ordinal);

        shim.AddRule(
            ["-ztag", "describe", "-s", "43"],
            stdout: Describe(("//depot/projects/project.als", "edit")));
        shim.AddFileRule(["print", "-q", "//depot/projects/project.als@=43"], fixture.Base[..16]);
        var failed = CliHarness.Run(["p4", "trigger", "change-content", "43", "--repo", work.Root]);

        Assert.Equal(1, failed.ExitCode);
        Assert.Contains("FAILED: parse-failed", failed.Stdout, StringComparison.Ordinal);
    }

    private static async Task<P4TriggerReport> RunAsync(FakeP4Shim shim)
    {
        var config = P4TestSupport.ConfigFor(shim);
        var service = new P4TriggerService(new PerforceClient(config.Perforce), maxStateBytes: 64L * 1024 * 1024);
        return await service.RunChangeContentAsync(Change, new P4TriggerOptions(), CancellationToken.None);
    }

    private static string Describe(params (string Depot, string Action)[] files)
    {
        var builder = new StringBuilder();
        builder.Append("... change ").Append(Change).Append('\n');
        builder.Append("... status pending\n");
        for (var index = 0; index < files.Length; index++)
        {
            builder.Append("... depotFile").Append(index).Append(' ').Append(files[index].Depot).Append('\n');
            builder.Append("... action").Append(index).Append(' ').Append(files[index].Action).Append('\n');
        }

        return builder.ToString();
    }

    private static void WriteConfig(TestDirectory work, string executable)
    {
        var directory = work.PathOf(".dawmerge");
        Directory.CreateDirectory(directory);
        var json = "{\n  \"perforce\": { \"p4Executable\": "
            + System.Text.Json.JsonSerializer.Serialize(executable)
            + " }\n}\n";
        File.WriteAllText(Path.Combine(directory, "config.json"), json);
    }
}