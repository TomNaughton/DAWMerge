using System.Text.Json.Nodes;
using ConflictResolutionEngine.Cli.Output;
using ConflictResolutionEngine.Vcs.Git;

namespace ConflictResolutionEngine.Cli.Commands;

/// <summary>
/// <c>dawmerge textconv &lt;path&gt;</c>: prints the semantic text projection for Git's textconv.
/// Unsupported or corrupt input prints a diagnostic and still exits 0 so <c>git diff</c> keeps
/// working.
/// </summary>
public static class TextConvCommand
{
    public static CommandSpec Spec { get; } = new(
        "textconv",
        "Print the semantic text projection of a project file (used by git diff).",
        "usage: dawmerge textconv <path>",
        [],
        HandleAsync);

    private static Task<int> HandleAsync(CommandContext context, CancellationToken cancellationToken)
    {
        var positionals = context.Args.Positionals;
        if (positionals.Count != 1)
        {
            throw new CliUsageException("Expected exactly one project file path.");
        }

        var path = positionals[0];
        var result = GitTextConvCommand.Run(path, cancellationToken);
        if (!result.Supported)
        {
            return Task.FromResult(Unsupported(context, Path.GetFileName(path)));
        }

        if (context.Json)
        {
            var data = new JsonObject
            {
                ["formatId"] = result.FormatId,
                ["text"] = result.Text,
            };
            JsonOutput.WriteEnvelope(context.Stdout, data, ExitCodes.Success);
        }
        else
        {
            context.Stdout.Write(result.Text);
        }

        return Task.FromResult(ExitCodes.Success);
    }

    private static int Unsupported(CommandContext context, string fileName)
    {
        var message = "unsupported format (" + fileName + ")";
        context.Stderr.WriteLine("dawmerge: " + message);
        if (context.Json)
        {
            var data = new JsonObject
            {
                ["formatId"] = string.Empty,
                ["text"] = string.Empty,
            };
            JsonOutput.WriteEnvelope(context.Stdout, data, ExitCodes.Success, [message]);
        }

        return ExitCodes.Success;
    }
}
