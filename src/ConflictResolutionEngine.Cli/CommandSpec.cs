namespace ConflictResolutionEngine.Cli;

/// <summary>
/// Declaration of one verb: its option table, usage text and handler. Adding a verb means adding a
/// <see cref="CommandSpec"/> and one entry to the dispatch table.
/// </summary>
public sealed record CommandSpec(
    string Name,
    string Summary,
    string Usage,
    IReadOnlyList<OptionSpec> Options,
    Func<CommandContext, CancellationToken, Task<int>> Handler);
