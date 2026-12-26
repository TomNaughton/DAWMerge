using System.Text.Json.Nodes;
using ConflictResolutionEngine.Cli.Output;
using ConflictResolutionEngine.Core.Config;
using ConflictResolutionEngine.Native.Io;

namespace ConflictResolutionEngine.Cli.Commands;

/// <summary>
/// <c>dawmerge config init [--force]</c>: writes the default <c>.dawmerge/config.json</c> with a
/// <c>$schema</c> pointer to <c>docs/config.schema.json</c>. Never overwrites an existing file
/// without <c>--force</c>.
/// </summary>
public static class ConfigCommand
{
    public const string ConfigRelativePath = ".dawmerge/config.json";

    public static CommandSpec Spec { get; } = new(
        "config",
        "Write a default repository configuration (init).",
        "usage: dawmerge config init [--force]",
        [
            new OptionSpec("--force", TakesValue: false, Help: "overwrite an existing .dawmerge/config.json"),
        ],
        HandleAsync);

    private static Task<int> HandleAsync(CommandContext context, CancellationToken cancellationToken)
    {
        _ = cancellationToken;
        var positionals = context.Args.Positionals;
        if (positionals.Count != 1 || !string.Equals(positionals[0], "init", StringComparison.Ordinal))
        {
            throw new CliUsageException("Expected one config action: init.");
        }

        var path = Path.Combine(context.RepoRoot, ".dawmerge", "config.json");
        if (File.Exists(path) && !context.Args.Has("--force"))
        {
            return Task.FromResult(context.Fail(
                ExitCodes.ConflictsOrFailed,
                DawmergeErrorCodes.Config,
                $"Configuration file '{path}' already exists; pass --force to overwrite."));
        }

        try
        {
            var directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            AtomicFile.WriteAllText(path, ConfigTemplate.CreateJson());
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or NotSupportedException
            or ArgumentException)
        {
            return Task.FromResult(context.Fail(ExitCodes.ConflictsOrFailed, DawmergeErrorCodes.Io, exception.Message));
        }

        if (context.Json)
        {
            var data = new JsonObject
            {
                ["action"] = "init",
                ["path"] = path,
                ["schema"] = ConfigTemplate.SchemaRelativePath,
            };
            JsonOutput.WriteEnvelope(context.Stdout, data, ExitCodes.Success);
        }
        else
        {
            context.CreateTextOutput().WriteKeyValues(
            [
                new KeyValuePair<string, string>("written", "true"),
                new KeyValuePair<string, string>("path", path),
                new KeyValuePair<string, string>("schema", ConfigTemplate.SchemaRelativePath),
            ]);
        }

        return Task.FromResult(ExitCodes.Success);
    }
}
