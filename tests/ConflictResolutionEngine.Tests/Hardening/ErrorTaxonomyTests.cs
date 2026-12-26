using System.Text.Json;
using ConflictResolutionEngine.Cli;
using ConflictResolutionEngine.Core.Abstractions;
using ConflictResolutionEngine.Core.Config;
using ConflictResolutionEngine.Core.Errors;

namespace ConflictResolutionEngine.Tests.Hardening;

public sealed class ErrorTaxonomyTests
{
    [Fact]
    public void ErrorCodes_ContainTheDocumentedTaxonomy()
    {
        string[] expected =
        [
            "usage",
            "config",
            "not-a-repository",
            "unsupported-format",
            "corrupt-project",
            "state-not-found",
            "state-incomplete",
            "self-check-failed",
            "probe-denied",
            "probe-timeout",
            "probe-crashed",
            "p4-unavailable",
            "p4-failed",
            "git-unavailable",
            "io",
            "internal",
        ];

        Assert.Equal(expected, DawmergeErrorCodes.All);
    }

    [Fact]
    public void CliHost_MapsDawmergeException_ToErrorEnvelopeAndExitCode()
    {
        var spec = new CommandSpec(
            "boom",
            "always throws",
            "usage: dawmerge boom",
            [],
            (_, _) => throw new DawmergeException(DawmergeErrorCodes.ProbeDenied, "plugin denied", ExitCodes.ConflictsOrFailed));

        var (exitCode, stdout, stderr) = Run(spec, ["boom", "--json"]);

        Assert.Equal(ExitCodes.ConflictsOrFailed, exitCode);
        Assert.Equal("dawmerge: plugin denied", stderr.Trim());
        using var document = JsonDocument.Parse(stdout);
        var root = document.RootElement;
        Assert.False(root.GetProperty("ok").GetBoolean());
        Assert.Equal(exitCode, root.GetProperty("exitCode").GetInt32());
        Assert.Equal("probe-denied", root.GetProperty("error").GetProperty("code").GetString());
        Assert.Equal("plugin denied", root.GetProperty("error").GetProperty("message").GetString());
    }

    [Fact]
    public void CliHost_MapsConfigException_ToConfigCodeAndUsageExitCode()
    {
        var spec = new CommandSpec(
            "boom",
            "always throws",
            "usage: dawmerge boom",
            [],
            (_, _) => throw new ConfigException("config", "$.audio.sampleRate", "Expected a positive integer."));

        var (exitCode, stdout, _) = Run(spec, ["boom", "--json"]);

        Assert.Equal(ExitCodes.UsageError, exitCode);
        using var document = JsonDocument.Parse(stdout);
        Assert.Equal("config", document.RootElement.GetProperty("error").GetProperty("code").GetString());
    }

    [Fact]
    public void CliHost_MapsUnexpectedExceptionToInternal_AndHidesStackUnlessVerbose()
    {
        static CommandSpec Spec() => new(
            "boom",
            "always throws",
            "usage: dawmerge boom",
            [],
            (_, _) => throw new InvalidOperationException("kaboom"));

        var (quietExit, quietStdout, quietStderr) = Run(Spec(), ["boom"]);
        Assert.Equal(ExitCodes.ConflictsOrFailed, quietExit);
        Assert.Equal(string.Empty, quietStdout);
        Assert.Contains("kaboom", quietStderr, StringComparison.Ordinal);
        Assert.DoesNotContain(" at ", quietStderr, StringComparison.Ordinal);

        var (verboseExit, _, verboseStderr) = Run(Spec(), ["boom", "--verbose"]);
        Assert.Equal(ExitCodes.ConflictsOrFailed, verboseExit);
        Assert.Contains("InvalidOperationException", verboseStderr, StringComparison.Ordinal);

        var (_, jsonStdout, _) = Run(Spec(), ["boom", "--json"]);
        using var document = JsonDocument.Parse(jsonStdout);
        Assert.Equal("internal", document.RootElement.GetProperty("error").GetProperty("code").GetString());
    }

    [Fact]
    public void ProgressSinks_WriteToWriterUnlessQuiet_AndNeverStdout()
    {
        var writer = new StringWriter();
        new TextProgressSink(writer).Report("working");
        Assert.Equal("dawmerge: working" + Environment.NewLine, writer.ToString());

        var quietWriter = new StringWriter();
        new TextProgressSink(quietWriter, quiet: true).Report("ignored");
        Assert.Equal(string.Empty, quietWriter.ToString());

        NullProgressSink.Instance.Report("ignored");
    }

    private static (int ExitCode, string Stdout, string Stderr) Run(CommandSpec spec, string[] args)
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var host = new CliHost(stdout, stderr, commands: [spec]);
        var exitCode = host.RunAsync(args, CancellationToken.None).GetAwaiter().GetResult();
        return (exitCode, stdout.ToString(), stderr.ToString());
    }
}
