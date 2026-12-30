using System.Reflection;
using DAWMerge.Cli.Commands;
using DAWMerge.Cli.Output;
using DAWMerge.Core.Config;
using DAWMerge.Core.Errors;
using DAWMerge.Vcs.Perforce;

namespace DAWMerge.Cli;

/// <summary>
/// In-process host for the <c>dawmerge</c> executable: verb dispatch, option parsing, help and
/// version output, exit codes and the JSON envelope contract.
/// </summary>
public sealed class CliHost
{
    public PerforceClient? WorkspaceClient { get; init; }

    private readonly TextWriter _stdout;
    private readonly TextWriter _stderr;
    private readonly TextReader _stdin;
    private readonly bool _stdoutIsConsole;
    private readonly IReadOnlyList<CommandSpec> _commands;
    private readonly IReadOnlyList<CommandSpec> _hiddenCommands;

    public CliHost(
        TextWriter stdout,
        TextWriter stderr,
        TextReader? stdin = null,
        bool stdoutIsConsole = false,
        IReadOnlyList<CommandSpec>? commands = null,
        IReadOnlyList<CommandSpec>? hiddenCommands = null)
    {
        ArgumentNullException.ThrowIfNull(stdout);
        ArgumentNullException.ThrowIfNull(stderr);
        _stdout = stdout;
        _stderr = stderr;
        _stdin = stdin ?? TextReader.Null;
        _stdoutIsConsole = stdoutIsConsole;
        _commands = commands ?? DefaultCommands;
        _hiddenCommands = hiddenCommands ?? DefaultHiddenCommands;
    }

    public static IReadOnlyList<CommandSpec> DefaultCommands { get; } =
    [
        MergeCommand.Spec,
        DiffCommand.Spec,
        TextConvCommand.Spec,
        MergeDriverCommand.Spec,
        GitCommands.Spec,
        P4Command.Spec,
        ResolveCommand.Spec,
        PluginCommand.Spec,
        AudioCommand.Spec,
        HearCommand.Spec,
        ReportCommand.Spec,
        VerifyCommand.Spec,
        DoctorCommand.Spec,
        ConfigCommand.Spec,
        StateCommand.Spec,
    ];

    /// <summary>Internal verbs reachable by name but never listed in help (for example <c>plugin-probe</c>).</summary>
    public static IReadOnlyList<CommandSpec> DefaultHiddenCommands { get; } =
    [
        PluginProbeCommand.Spec,
    ];

    public static string VersionLine { get; } = BuildVersionLine();

    public async Task<int> RunAsync(string[] args, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(args);
        try
        {
            return await RunCoreAsync(args, cancellationToken).ConfigureAwait(false);
        }
        catch (CliUsageException exception)
        {
            return WriteUsageError(args, exception);
        }
        catch (ConfigException exception)
        {
            return WriteFailure(args, ExitCodes.UsageError, exception.Code, exception.Message);
        }
        catch (DawmergeException exception)
        {
            return WriteFailure(args, exception.ExitCode, exception.Code, exception.Message);
        }
        catch (OperationCanceledException)
        {
            _stderr.WriteLine("dawmerge: cancelled");
            return ExitCodes.ConflictsOrFailed;
        }
        catch (Exception exception)
        {
            if (ContainsFlag(args, "--verbose"))
            {
                _stderr.WriteLine(exception.ToString());
            }

            return WriteFailure(args, ExitCodes.ConflictsOrFailed, DawmergeErrorCodes.Internal, exception.Message);
        }
    }

    private async Task<int> RunCoreAsync(string[] args, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (args.Length == 0)
        {
            CliHelp.WriteGeneral(_stdout, _commands, VersionLine);
            return ExitCodes.Success;
        }

        if (ContainsFlag(args, "--version"))
        {
            _stdout.WriteLine(VersionLine);
            return ExitCodes.Success;
        }

        var verbIndex = FindVerbIndex(args);
        if (verbIndex < 0)
        {
            var parsedWithoutVerb = ArgReader.Parse(args, GlobalOptions.Specs);
            if (GlobalOptions.From(parsedWithoutVerb).Help)
            {
                CliHelp.WriteGeneral(_stdout, _commands, VersionLine);
                return ExitCodes.Success;
            }

            throw new CliUsageException("No command specified.");
        }

        var verb = args[verbIndex];
        var command = FindCommand(verb) ?? throw new CliUsageException($"Unknown command '{verb}'.");
        var commandTokens = new List<string>(args.Length - 1);
        for (var index = 0; index < args.Length; index++)
        {
            if (index != verbIndex)
            {
                commandTokens.Add(args[index]);
            }
        }

        var specs = CombineSpecs(command);
        var parsed = ArgReader.Parse(commandTokens, specs);
        var globals = GlobalOptions.From(parsed);
        if (globals.Help)
        {
            CliHelp.WriteCommand(_stdout, command);
            return ExitCodes.Success;
        }

        ArgReader.ValidateRequired(parsed, specs);
        var repoRoot = ResolveRepoRoot(globals.Repo);
        var context = new CommandContext(
            parsed,
            globals,
            _stdout,
            _stderr,
            _stdin,
            repoRoot,
            _stdoutIsConsole && !globals.NoColor) { WorkspaceClient = WorkspaceClient };
        return await command.Handler(context, cancellationToken).ConfigureAwait(false);
    }

    private static int FindVerbIndex(string[] args)
    {
        for (var index = 0; index < args.Length; index++)
        {
            var token = args[index];
            if (string.Equals(token, "--", StringComparison.Ordinal))
            {
                return -1;
            }

            if (token.Length > 1 && token[0] == '-')
            {
                var name = token;
                var hasInlineValue = false;
                var equals = token.IndexOf('=', StringComparison.Ordinal);
                if (equals > 0 && token.StartsWith("--", StringComparison.Ordinal))
                {
                    name = token[..equals];
                    hasInlineValue = true;
                }

                var globalSpec = FindGlobalSpec(name)
                    ?? throw new CliUsageException($"Unknown option '{name}'.");
                if (globalSpec.TakesValue && !hasInlineValue)
                {
                    if (index + 1 >= args.Length)
                    {
                        throw new CliUsageException($"Option '{name}' requires a value.");
                    }

                    index++;
                }

                continue;
            }

            return index;
        }

        return -1;
    }

    private static OptionSpec? FindGlobalSpec(string name)
    {
        foreach (var spec in GlobalOptions.Specs)
        {
            if (string.Equals(spec.Name, name, StringComparison.Ordinal))
            {
                return spec;
            }
        }

        return null;
    }

    private static List<OptionSpec> CombineSpecs(CommandSpec command)
    {
        var specs = new List<OptionSpec>(command.Options.Count + GlobalOptions.Specs.Count);
        specs.AddRange(command.Options);
        specs.AddRange(GlobalOptions.Specs);
        return specs;
    }

    private CommandSpec? FindCommand(string name)
    {
        foreach (var command in _commands)
        {
            if (string.Equals(command.Name, name, StringComparison.Ordinal))
            {
                return command;
            }
        }

        foreach (var command in _hiddenCommands)
        {
            if (string.Equals(command.Name, name, StringComparison.Ordinal))
            {
                return command;
            }
        }

        return null;
    }

    private static string ResolveRepoRoot(string? repo)
    {
        try
        {
            return Path.GetFullPath(repo ?? Environment.CurrentDirectory);
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or IOException)
        {
            throw new CliUsageException("Invalid --repo path: " + exception.Message);
        }
    }

    private int WriteUsageError(string[] args, CliUsageException exception)
    {
        return WriteFailure(args, ExitCodes.UsageError, exception.Code, exception.Message);
    }

    private int WriteFailure(string[] args, int exitCode, string code, string message)
    {
        _stderr.WriteLine("dawmerge: " + message);
        if (ContainsFlag(args, "--json"))
        {
            JsonOutput.WriteEnvelope(
                _stdout,
                data: null,
                exitCode,
                warnings: null,
                JsonOutput.Error(code, message));
        }

        return exitCode;
    }

    private static bool ContainsFlag(IReadOnlyList<string> args, string flag)
    {
        foreach (var arg in args)
        {
            if (string.Equals(arg, "--", StringComparison.Ordinal))
            {
                return false;
            }

            if (string.Equals(arg, flag, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static string BuildVersionLine()
    {
        var assembly = typeof(CliHost).Assembly;
        var informational = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (string.IsNullOrWhiteSpace(informational))
        {
            informational = assembly.GetName().Version?.ToString() ?? "0.0.0";
        }

        return $"dawmerge {informational} (DAWMerge)";
    }
}
