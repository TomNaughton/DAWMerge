using DAWMerge.Cli.Output;
using DAWMerge.Core.Abstractions;
using DAWMerge.Vcs.Perforce;

namespace DAWMerge.Cli;

/// <summary>Everything a command handler may need: parsed arguments, writers and resolved paths.</summary>
public sealed class CommandContext
{
    public CommandContext(
        ParsedArgs args,
        GlobalOptions globals,
        TextWriter stdout,
        TextWriter stderr,
        TextReader stdin,
        string repoRoot,
        bool colorEnabled)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(globals);
        ArgumentNullException.ThrowIfNull(stdout);
        ArgumentNullException.ThrowIfNull(stderr);
        ArgumentNullException.ThrowIfNull(stdin);
        ArgumentNullException.ThrowIfNull(repoRoot);
        Args = args;
        Globals = globals;
        Stdout = stdout;
        Stderr = stderr;
        Stdin = stdin;
        RepoRoot = repoRoot;
        ColorEnabled = colorEnabled;
    }

    public ParsedArgs Args { get; }

    public GlobalOptions Globals { get; }

    public TextWriter Stdout { get; }

    public TextWriter Stderr { get; }

    public TextReader Stdin { get; }

    public string RepoRoot { get; }

    public bool ColorEnabled { get; }

    public PerforceClient? WorkspaceClient { get; init; }

    public bool Json => Globals.Json;

    public TextOutput CreateTextOutput()
    {
        return new TextOutput(Stdout, ColorEnabled);
    }

    /// <summary>Progress sink for this command: stderr only when <c>--verbose</c> is set and <c>--quiet</c> is not.</summary>
    public IProgressSink Progress =>
        Globals.Quiet || !Globals.Verbose
            ? NullProgressSink.Instance
            : new TextProgressSink(Stderr);

    /// <summary>
    /// Reports a non-usage failure: writes the diagnostic to stderr and, with <c>--json</c>, writes
    /// one error envelope to stdout. Returns <paramref name="exitCode"/> for convenient chaining.
    /// </summary>
    public int Fail(int exitCode, string code, string message, IReadOnlyList<string>? warnings = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(code);
        ArgumentNullException.ThrowIfNull(message);
        Stderr.WriteLine("dawmerge: " + message);
        if (Json)
        {
            JsonOutput.WriteEnvelope(Stdout, data: null, exitCode, warnings, JsonOutput.Error(code, message));
        }

        return exitCode;
    }
}
