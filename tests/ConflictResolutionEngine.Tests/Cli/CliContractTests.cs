using System.Reflection;
using System.Text;
using System.Text.Json;
using ConflictResolutionEngine.Cli;
using ConflictResolutionEngine.Core.Diff;
using ConflictResolutionEngine.Tests.Core;
using ConflictResolutionEngine.Tests.Merge;

namespace ConflictResolutionEngine.Tests.Cli;

public sealed class CliContractTests
{
    [Fact]
    public void Version_PrintsInformationalVersionLine()
    {
        var result = CliHarness.Run(["--version"]);

        Assert.Equal(ExitCodes.Success, result.ExitCode);
        Assert.Equal(string.Empty, result.Stderr);
        Assert.Equal(CliHost.VersionLine, result.Stdout.Trim());
        var informational = typeof(CliHost).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?
            .InformationalVersion;
        if (!string.IsNullOrWhiteSpace(informational))
        {
            Assert.Equal($"dawmerge {informational} (ConflictResolutionEngine)", CliHost.VersionLine);
        }
    }

    [Fact]
    public void Help_PrintsCommandsAndGlobalOptions()
    {
        var result = CliHarness.Run(["--help"]);

        Assert.Equal(ExitCodes.Success, result.ExitCode);
        Assert.Equal(string.Empty, result.Stderr);
        Assert.Contains("usage: dawmerge <command> [options]", result.Stdout, StringComparison.Ordinal);
        foreach (var command in CliHost.DefaultCommands)
        {
            Assert.Contains(command.Name, result.Stdout, StringComparison.Ordinal);
        }

        foreach (var option in GlobalOptions.Specs)
        {
            Assert.Contains(option.Name, result.Stdout, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void NoArguments_PrintsGeneralHelpAndExitsZero()
    {
        var result = CliHarness.Run([]);

        Assert.Equal(ExitCodes.Success, result.ExitCode);
        Assert.Contains("usage: dawmerge <command> [options]", result.Stdout, StringComparison.Ordinal);
        Assert.Equal(string.Empty, result.Stderr);
    }

    [Theory]
    [InlineData("merge")]
    [InlineData("diff")]
    [InlineData("textconv")]
    public void Help_ForVerb_ExitsZeroAndListsEveryOption(string verb)
    {
        var result = CliHarness.Run([verb, "--help"]);

        Assert.Equal(ExitCodes.Success, result.ExitCode);
        Assert.Equal(string.Empty, result.Stderr);
        Assert.Contains($"usage: dawmerge {verb}", result.Stdout, StringComparison.Ordinal);
        foreach (var spec in CliHarness.SpecFor(verb).Options.Concat(GlobalOptions.Specs))
        {
            Assert.Contains(spec.Name, result.Stdout, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData("merge")]
    [InlineData("diff")]
    [InlineData("textconv")]
    public void MissingRequiredInput_TextMode_ExitsTwoWithEmptyStdout(string verb)
    {
        var result = CliHarness.Run([verb]);

        Assert.Equal(ExitCodes.UsageError, result.ExitCode);
        Assert.Equal(string.Empty, result.Stdout);
        Assert.NotEqual(string.Empty, result.Stderr);
    }

    [Theory]
    [InlineData("merge")]
    [InlineData("diff")]
    [InlineData("textconv")]
    public void MissingRequiredInput_JsonMode_WritesSingleErrorEnvelope(string verb)
    {
        var result = CliHarness.Run([verb, "--json"]);

        AssertErrorEnvelope(result, ExitCodes.UsageError, "usage");
    }

    [Theory]
    [InlineData("merge")]
    [InlineData("diff")]
    [InlineData("textconv")]
    public void UnknownOption_ExitsTwoWithDiagnostic(string verb)
    {
        var result = CliHarness.Run([verb, "--not-an-option"]);

        Assert.Equal(ExitCodes.UsageError, result.ExitCode);
        Assert.Equal(string.Empty, result.Stdout);
        Assert.Contains("--not-an-option", result.Stderr, StringComparison.Ordinal);
    }

    [Fact]
    public void UnknownCommand_ExitsTwo_AndHonoursJsonEnvelope()
    {
        var text = CliHarness.Run(["frobnicate"]);

        Assert.Equal(ExitCodes.UsageError, text.ExitCode);
        Assert.Equal(string.Empty, text.Stdout);
        Assert.Contains("frobnicate", text.Stderr, StringComparison.Ordinal);

        var json = CliHarness.Run(["frobnicate", "--json"]);
        AssertErrorEnvelope(json, ExitCodes.UsageError, "usage");
    }

    [Fact]
    public void OptionValue_SupportsEqualsFormAndDoubleDashTerminator()
    {
        using var directory = new TestDirectory();
        var path = CliHarness.WriteText(directory, "notes.xyz", "hello");

        var equalForm = CliHarness.Run(["--repo=" + directory.Root, "textconv", path]);
        Assert.Equal(ExitCodes.Success, equalForm.ExitCode);

        var terminated = CliHarness.Run(["textconv", "--", path]);
        Assert.Equal(ExitCodes.Success, terminated.ExitCode);
    }

    [Fact]
    public void Merge_CleanInputs_ExitZero_WithJsonEnvelope()
    {
        var fixture = new AlsMergeFixture();
        var baseBytes = fixture.Base;
        var oursBytes = fixture.EditTrackVolume(baseBytes, fixture.TrackA, 0.25);
        var theirsBytes = fixture.EditTrackName(baseBytes, fixture.TrackA, "Drums CLI");
        using var directory = new TestDirectory();
        var inputs = CliHarness.WriteMergeInputs(directory, fixture.FileName, baseBytes, oursBytes, theirsBytes);

        var result = CliHarness.Run(
        [
            "merge",
            "--base", inputs.BasePath,
            "--ours", inputs.OursPath,
            "--theirs", inputs.TheirsPath,
            "--out", inputs.OutPath,
            "--no-state",
            "--json",
        ]);

        Assert.Equal(ExitCodes.Success, result.ExitCode);
        Assert.Equal(string.Empty, result.Stderr);
        using var document = CliHarness.ParseJsonObject(result);
        var root = document.RootElement;
        AssertEnvelopeHeader(root, exitCode: 0, ok: true);
        Assert.Equal("Clean", root.GetProperty("status").GetString());
        Assert.True(root.GetProperty("selfCheckPassed").GetBoolean());
        Assert.Equal(64, root.GetProperty("mergedHash").GetString()!.Length);
        Assert.Equal(0, root.GetProperty("conflicts").GetArrayLength());
        Assert.Equal(JsonValueKind.Null, root.GetProperty("error").ValueKind);
        Assert.Equal(0, root.GetProperty("warnings").GetArrayLength());
        Assert.True(File.Exists(inputs.OutPath));
    }

    [Fact]
    public void Merge_ConflictedInputs_ExitOne_WithJsonEnvelope()
    {
        var fixture = new AlsMergeFixture();
        var baseBytes = fixture.Base;
        var oursBytes = fixture.EditTrackVolume(baseBytes, fixture.TrackA, 0.2);
        var theirsBytes = fixture.EditTrackVolume(baseBytes, fixture.TrackA, 0.3);
        using var directory = new TestDirectory();
        var inputs = CliHarness.WriteMergeInputs(directory, fixture.FileName, baseBytes, oursBytes, theirsBytes);

        var result = CliHarness.Run(
        [
            "merge",
            "--base", inputs.BasePath,
            "--ours", inputs.OursPath,
            "--theirs", inputs.TheirsPath,
            "--out", inputs.OutPath,
            "--no-state",
            "--json",
        ]);

        Assert.Equal(ExitCodes.ConflictsOrFailed, result.ExitCode);
        using var document = CliHarness.ParseJsonObject(result);
        var root = document.RootElement;
        AssertEnvelopeHeader(root, exitCode: ExitCodes.ConflictsOrFailed, ok: false);
        Assert.Equal("Conflicted", root.GetProperty("status").GetString());
        var conflict = Assert.Single(root.GetProperty("conflicts").EnumerateArray());
        Assert.False(string.IsNullOrEmpty(conflict.GetProperty("id").GetString()));
        Assert.Equal(JsonValueKind.Null, root.GetProperty("error").ValueKind);
    }

    [Fact]
    public void Merge_UnsupportedInputs_ExitThree_WithErrorEnvelope()
    {
        using var directory = new TestDirectory();
        var inputs = CliHarness.WriteMergeInputs(
            directory,
            "notes.xyz",
            Encoding.UTF8.GetBytes("base"),
            Encoding.UTF8.GetBytes("ours"),
            Encoding.UTF8.GetBytes("theirs"));

        var result = CliHarness.Run(
        [
            "merge",
            "--base", inputs.BasePath,
            "--ours", inputs.OursPath,
            "--theirs", inputs.TheirsPath,
            "--out", inputs.OutPath,
            "--no-state",
            "--json",
        ]);

        AssertErrorEnvelope(result, ExitCodes.UnsupportedOrCorrupt, "unsupported-format");
        using var document = CliHarness.ParseJsonObject(result);
        Assert.Equal("Unsupported", document.RootElement.GetProperty("status").GetString());
    }

    [Fact]
    public void Merge_CorruptInputs_ExitThree_WithCorruptErrorCode()
    {
        var fixture = new RppMergeFixture();
        var baseBytes = fixture.Base;
        var theirsBytes = fixture.EditTrackName(baseBytes, fixture.TrackC, "Keys Theirs");
        var corrupt = Encoding.UTF8.GetBytes("<REAPER_PROJECT 0.1 \"7.0\" 1\n  <TRACK\n");
        using var directory = new TestDirectory();
        var inputs = CliHarness.WriteMergeInputs(directory, fixture.FileName, baseBytes, corrupt, theirsBytes);

        var result = CliHarness.Run(
        [
            "merge",
            "--base", inputs.BasePath,
            "--ours", inputs.OursPath,
            "--theirs", inputs.TheirsPath,
            "--out", inputs.OutPath,
            "--no-state",
            "--json",
        ]);

        Assert.Equal(ExitCodes.UnsupportedOrCorrupt, result.ExitCode);
        using var document = CliHarness.ParseJsonObject(result);
        AssertEnvelopeHeader(document.RootElement, ExitCodes.UnsupportedOrCorrupt, ok: false);
        Assert.Equal("Corrupt", document.RootElement.GetProperty("status").GetString());
        var code = document.RootElement.GetProperty("error").GetProperty("code").GetString();
        Assert.NotNull(code);
        Assert.StartsWith("corrupt-", code, StringComparison.Ordinal);
    }

    [Fact]
    public void Diff_HumanAndJsonOutputsAreConsistent()
    {
        var fixture = new AlsMergeFixture();
        var baseBytes = fixture.Base;
        var changed = fixture.EditTrackVolume(baseBytes, fixture.TrackA, 0.25);
        using var directory = new TestDirectory();
        var leftPath = CliHarness.WriteBytes(directory, "left.als", baseBytes);
        var rightPath = CliHarness.WriteBytes(directory, "right.als", changed);

        var text = CliHarness.Run(["diff", leftPath, rightPath]);
        var json = CliHarness.Run(["diff", leftPath, rightPath, "--json"]);

        Assert.Equal(ExitCodes.Success, text.ExitCode);
        Assert.Equal(string.Empty, text.Stderr);
        Assert.Equal(ExitCodes.Success, json.ExitCode);
        Assert.Equal(string.Empty, json.Stderr);
        using var document = CliHarness.ParseJsonObject(json);
        var root = document.RootElement;
        AssertEnvelopeHeader(root, exitCode: 0, ok: true);
        Assert.Equal("ableton.als", root.GetProperty("formatId").GetString());
        Assert.True(root.GetProperty("hasChanges").GetBoolean());
        var changes = root.GetProperty("changes");
        Assert.Equal(1, changes.GetArrayLength());
        var change = changes[0];
        Assert.Equal((int)EntityChangeType.Modified, change.GetProperty("changeType").GetInt32());
        var displayPath = change.GetProperty("displayPath").GetString()!;
        Assert.Contains("~ Modified " + displayPath, text.Stdout, StringComparison.Ordinal);
        var field = Assert.Single(change.GetProperty("fields").EnumerateArray());
        Assert.Equal("volume", field.GetProperty("fieldName").GetString());
        var beforeDisplay = field.GetProperty("beforeDisplay").GetString()!;
        var afterDisplay = field.GetProperty("afterDisplay").GetString()!;
        Assert.Contains("volume: " + beforeDisplay + " -> " + afterDisplay, text.Stdout, StringComparison.Ordinal);
        var summary = root.GetProperty("summary");
        Assert.Equal(1, summary.GetProperty("modified").GetInt32());
        Assert.Equal(1, summary.GetProperty("fieldChanges").GetInt32());
        Assert.Contains("modified=1", text.Stdout, StringComparison.Ordinal);
        Assert.Contains("format: ableton.als", text.Stdout, StringComparison.Ordinal);
    }

    [Fact]
    public void Diff_Json_IsDeterministic_WithFixedEnvelopePropertyOrder()
    {
        var fixture = new AlsMergeFixture();
        var baseBytes = fixture.Base;
        var changed = fixture.EditTrackVolume(baseBytes, fixture.TrackA, 0.25);
        using var directory = new TestDirectory();
        var leftPath = CliHarness.WriteBytes(directory, "left.als", baseBytes);
        var rightPath = CliHarness.WriteBytes(directory, "right.als", changed);

        var first = CliHarness.Run(["diff", leftPath, rightPath, "--json"]);
        var second = CliHarness.Run(["diff", leftPath, rightPath, "--json"]);

        Assert.Equal(first.Stdout, second.Stdout);
        using var document = CliHarness.ParseJsonObject(first);
        var names = document.RootElement.EnumerateObject().Select(property => property.Name).ToArray();
        Assert.Equal(["schemaVersion", "ok", "exitCode"], names.Take(3));
        Assert.Equal("error", names[^2]);
        Assert.Equal("warnings", names[^1]);
    }

    [Fact]
    public void Diff_FormatMismatch_ExitsTwoWithErrorCode()
    {
        var alsFixture = new AlsMergeFixture();
        var rppFixture = new RppMergeFixture();
        using var directory = new TestDirectory();
        var leftPath = CliHarness.WriteBytes(directory, "left.als", alsFixture.Base);
        var rightPath = CliHarness.WriteBytes(directory, "right.rpp", rppFixture.Base);

        var result = CliHarness.Run(["diff", leftPath, rightPath, "--json"]);

        AssertErrorEnvelope(result, ExitCodes.UsageError, "diff-format-mismatch");
    }

    [Fact]
    public void Diff_UnsupportedInput_ExitsThree()
    {
        using var directory = new TestDirectory();
        var leftPath = CliHarness.WriteText(directory, "left.xyz", "a");
        var rightPath = CliHarness.WriteText(directory, "right.xyz", "b");

        var result = CliHarness.Run(["diff", leftPath, rightPath, "--json"]);

        AssertErrorEnvelope(result, ExitCodes.UnsupportedOrCorrupt, "unsupported-format");
    }

    [Fact]
    public void Diff_SummaryAndParams_AdjustTextOutputOnly()
    {
        var fixture = new AlsMergeFixture();
        var baseBytes = fixture.Base;
        var changed = fixture.ChangePluginState(baseBytes, fixture.PluginDevice, [0x78, 0x9C, 0x09, 0x08, 0x07]);
        using var directory = new TestDirectory();
        var leftPath = CliHarness.WriteBytes(directory, "left.als", baseBytes);
        var rightPath = CliHarness.WriteBytes(directory, "right.als", changed);

        var full = CliHarness.Run(["diff", leftPath, rightPath]);
        var summary = CliHarness.Run(["diff", leftPath, rightPath, "--summary"]);
        var parameters = CliHarness.Run(["diff", leftPath, rightPath, "--params"]);

        Assert.Equal(ExitCodes.Success, full.ExitCode);
        Assert.Contains("plugin.state:", full.Stdout, StringComparison.Ordinal);
        Assert.DoesNotContain("plugin-state:", full.Stdout, StringComparison.Ordinal);
        Assert.Equal(ExitCodes.Success, summary.ExitCode);
        Assert.Contains("changes:", summary.Stdout, StringComparison.Ordinal);
        Assert.DoesNotContain("plugin.state", summary.Stdout, StringComparison.Ordinal);
        Assert.Equal(ExitCodes.Success, parameters.ExitCode);
        Assert.Contains("plugin-state:", parameters.Stdout, StringComparison.Ordinal);

        var jsonDefault = CliHarness.Run(["diff", leftPath, rightPath, "--json"]);
        var jsonSummary = CliHarness.Run(["diff", leftPath, rightPath, "--json", "--summary"]);
        var jsonParams = CliHarness.Run(["diff", leftPath, rightPath, "--json", "--params"]);
        Assert.Equal(jsonDefault.Stdout, jsonSummary.Stdout);
        Assert.Equal(jsonDefault.Stdout, jsonParams.Stdout);
    }

    [Fact]
    public void TextConv_OutputsSemanticTextProjectionVerbatim()
    {
        var fixture = new AlsMergeFixture();
        var bytes = fixture.EditTrackVolume(fixture.Base, fixture.TrackA, 0.25);
        using var directory = new TestDirectory();
        var path = CliHarness.WriteBytes(directory, "project.als", bytes);

        var result = CliHarness.Run(["textconv", path]);

        Assert.Equal(ExitCodes.Success, result.ExitCode);
        Assert.Equal(string.Empty, result.Stderr);
        var expected = SemanticTextProjection.Format(fixture.Lift(bytes));
        Assert.Equal(expected, result.Stdout);
        Assert.NotEqual(string.Empty, result.Stdout);
    }

    [Fact]
    public void TextConv_UnsupportedAndCorruptInputs_ExitZeroWithDiagnostic()
    {
        using var directory = new TestDirectory();
        var unsupportedPath = CliHarness.WriteText(directory, "notes.xyz", "hello");
        var corruptPath = CliHarness.WriteText(
            directory,
            "broken.rpp",
            "<REAPER_PROJECT 0.1 \"7.0\" 1\n  <TRACK\n");

        var unsupported = CliHarness.Run(["textconv", unsupportedPath]);
        Assert.Equal(ExitCodes.Success, unsupported.ExitCode);
        Assert.Equal(string.Empty, unsupported.Stdout);
        Assert.Equal("dawmerge: unsupported format (notes.xyz)", unsupported.Stderr.Trim());

        var corrupt = CliHarness.Run(["textconv", corruptPath]);
        Assert.Equal(ExitCodes.Success, corrupt.ExitCode);
        Assert.Equal(string.Empty, corrupt.Stdout);
        Assert.Equal("dawmerge: unsupported format (broken.rpp)", corrupt.Stderr.Trim());
    }

    [Fact]
    public void TextConv_JsonMode_WritesTextEnvelope()
    {
        var fixture = new AlsMergeFixture();
        using var directory = new TestDirectory();
        var path = CliHarness.WriteBytes(directory, "project.als", fixture.Base);

        var result = CliHarness.Run(["textconv", path, "--json"]);

        Assert.Equal(ExitCodes.Success, result.ExitCode);
        using var document = CliHarness.ParseJsonObject(result);
        var root = document.RootElement;
        AssertEnvelopeHeader(root, exitCode: 0, ok: true);
        Assert.Equal("ableton.als", root.GetProperty("formatId").GetString());
        Assert.Equal(
            SemanticTextProjection.Format(fixture.Lift(fixture.Base)),
            root.GetProperty("text").GetString());
    }

    [Fact]
    public void Color_IsUsedOnlyForConsoleOutput_AndDisabledByNoColor()
    {
        var fixture = new AlsMergeFixture();
        var baseBytes = fixture.Base;
        var oursBytes = fixture.EditTrackVolume(baseBytes, fixture.TrackA, 0.25);
        var theirsBytes = fixture.EditTrackName(baseBytes, fixture.TrackA, "Drums CLI");
        using var directory = new TestDirectory();
        var inputs = CliHarness.WriteMergeInputs(directory, fixture.FileName, baseBytes, oursBytes, theirsBytes);
        string[] baseArgs =
        [
            "merge",
            "--base", inputs.BasePath,
            "--ours", inputs.OursPath,
            "--theirs", inputs.TheirsPath,
            "--out", inputs.OutPath,
            "--no-state",
        ];

        var colored = CliHarness.Run(baseArgs, stdoutIsConsole: true);
        var noColor = CliHarness.Run([.. baseArgs, "--no-color"], stdoutIsConsole: true);
        var piped = CliHarness.Run(baseArgs, stdoutIsConsole: false);

        Assert.Equal(ExitCodes.Success, colored.ExitCode);
        Assert.Contains("\u001b[", colored.Stdout, StringComparison.Ordinal);
        Assert.Equal(ExitCodes.Success, noColor.ExitCode);
        Assert.DoesNotContain("\u001b[", noColor.Stdout, StringComparison.Ordinal);
        Assert.Equal(ExitCodes.Success, piped.ExitCode);
        Assert.DoesNotContain("\u001b[", piped.Stdout, StringComparison.Ordinal);
    }

    [Fact]
    public void Exe_Help_ExitsZeroAndListsCommands()
    {
        var result = CliHarness.RunExe("--help");

        Assert.Equal(ExitCodes.Success, result.ExitCode);
        Assert.Equal(string.Empty, result.Stderr);
        Assert.Contains("usage: dawmerge <command> [options]", result.Stdout, StringComparison.Ordinal);
        Assert.Contains("merge", result.Stdout, StringComparison.Ordinal);
        Assert.Contains("diff", result.Stdout, StringComparison.Ordinal);
        Assert.Contains("textconv", result.Stdout, StringComparison.Ordinal);
    }

    [Fact]
    public void Exe_Version_ExitsZeroAndPrintsVersionLine()
    {
        var result = CliHarness.RunExe("--version");

        Assert.Equal(ExitCodes.Success, result.ExitCode);
        Assert.Equal(string.Empty, result.Stderr);
        Assert.Equal(CliHost.VersionLine, result.Stdout.Trim());
    }

    private static void AssertEnvelopeHeader(JsonElement root, int exitCode, bool ok)
    {
        Assert.Equal(1, root.GetProperty("schemaVersion").GetInt32());
        Assert.Equal(ok, root.GetProperty("ok").GetBoolean());
        Assert.Equal(exitCode, root.GetProperty("exitCode").GetInt32());
    }

    private static void AssertErrorEnvelope(CliRunResult result, int expectedExitCode, string expectedCode)
    {
        Assert.Equal(expectedExitCode, result.ExitCode);
        Assert.NotEqual(string.Empty, result.Stderr);
        using var document = CliHarness.ParseJsonObject(result);
        var root = document.RootElement;
        AssertEnvelopeHeader(root, expectedExitCode, ok: false);
        var error = root.GetProperty("error");
        Assert.Equal(expectedCode, error.GetProperty("code").GetString());
        Assert.False(string.IsNullOrEmpty(error.GetProperty("message").GetString()));
        Assert.Equal(0, root.GetProperty("warnings").GetArrayLength());
    }
}
