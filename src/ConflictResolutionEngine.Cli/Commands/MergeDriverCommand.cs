using ConflictResolutionEngine.Vcs.Git;

namespace ConflictResolutionEngine.Cli.Commands;

/// <summary>
/// <c>dawmerge merge-driver</c>: Git merge driver entry point invoked as
/// <c>dawmerge merge-driver --repo &lt;repoRoot&gt; %O %A %B %L %P</c>.
/// </summary>
public static class MergeDriverCommand
{
    public static CommandSpec Spec { get; } = new(
        "merge-driver",
        "Git merge driver entry point (%O %A %B %L %P).",
        "usage: dawmerge merge-driver [--repo <dir>] <base> <ours> <theirs> <marker-size> <path>",
        [],
        HandleAsync);

    private static Task<int> HandleAsync(CommandContext context, CancellationToken cancellationToken)
    {
        var positionals = context.Args.Positionals;
        if (positionals.Count != 5)
        {
            throw new CliUsageException("merge-driver expects five positional arguments: %O %A %B %L %P.");
        }

        GitDriverArgs driverArgs;
        try
        {
            driverArgs = GitDriverArgs.Parse(positionals);
        }
        catch (FormatException exception)
        {
            throw new CliUsageException(exception.Message);
        }

        var command = new GitDriverCommand(gitDirResolver: GitProcess.TryGetAbsoluteGitDir);
        var exitCode = command.Run(context.RepoRoot, driverArgs, context.Stderr, cancellationToken);
        return Task.FromResult(exitCode);
    }
}