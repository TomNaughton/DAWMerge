namespace ConflictResolutionEngine.Cli;

/// <summary>Global options accepted by every command.</summary>
public sealed record GlobalOptions(
    bool Json,
    string? Repo,
    string? StateDirectory,
    bool Quiet,
    bool Verbose,
    bool NoColor,
    bool Version,
    bool Help)
{
    public static IReadOnlyList<OptionSpec> Specs { get; } =
    [
        new("--json", TakesValue: false, Help: "emit exactly one JSON object on stdout"),
        new("--repo", TakesValue: true, Help: "repository root (default: current directory)"),
        new("--state-dir", TakesValue: true, Help: "directory for merge state"),
        new("--quiet", TakesValue: false, Help: "suppress non-essential output"),
        new("--verbose", TakesValue: false, Help: "emit verbose diagnostics on stderr"),
        new("--no-color", TakesValue: false, Help: "disable ANSI colour"),
        new("--version", TakesValue: false, Help: "print the tool version"),
        new("--help", TakesValue: false, Help: "print help"),
        new("-h", TakesValue: false, Help: "print help"),
    ];

    public static GlobalOptions From(ParsedArgs args)
    {
        ArgumentNullException.ThrowIfNull(args);
        return new GlobalOptions(
            args.Has("--json"),
            args.Value("--repo"),
            args.Value("--state-dir"),
            args.Has("--quiet"),
            args.Has("--verbose"),
            args.Has("--no-color"),
            args.Has("--version"),
            args.Has("--help") || args.Has("-h"));
    }
}
