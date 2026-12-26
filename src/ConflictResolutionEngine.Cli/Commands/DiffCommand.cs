using System.Globalization;
using System.Text;
using ConflictResolutionEngine.Cli.Output;
using ConflictResolutionEngine.Core.Abstractions;
using ConflictResolutionEngine.Core.Diff;
using ConflictResolutionEngine.Core.Model;
using ConflictResolutionEngine.Engine;
using ConflictResolutionEngine.Formats;

namespace ConflictResolutionEngine.Cli.Commands;

/// <summary>
/// <c>dawmerge diff &lt;left&gt; &lt;right&gt;</c>: decodes and lifts both project files and prints
/// the semantic diff as grouped text or as a JSON envelope carrying <see cref="SemanticDiff"/>.
/// </summary>
public static class DiffCommand
{
    public static CommandSpec Spec { get; } = new(
        "diff",
        "Compare two project files semantically.",
        "usage: dawmerge diff <left> <right> [options]",
        [
            new OptionSpec("--summary", TakesValue: false, Help: "print only the change summary"),
            new OptionSpec("--params", TakesValue: false, Help: "include plugin-state details for changed blobs"),
        ],
        HandleAsync);

    private static Task<int> HandleAsync(CommandContext context, CancellationToken cancellationToken)
    {
        var positionals = context.Args.Positionals;
        if (positionals.Count != 2)
        {
            throw new CliUsageException("Expected <left> and <right> project paths.");
        }

        var leftPath = positionals[0];
        var rightPath = positionals[1];
        byte[] leftBytes;
        byte[] rightBytes;
        try
        {
            leftBytes = File.ReadAllBytes(leftPath);
            rightBytes = File.ReadAllBytes(rightPath);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            throw new CliUsageException(exception.Message);
        }

        var registry = AdapterRegistry.CreateDefault();
        var leftFileName = Path.GetFileName(leftPath);
        var rightFileName = Path.GetFileName(rightPath);
        var leftAdapter = registry.Resolve(leftBytes, leftFileName);
        var rightAdapter = registry.Resolve(rightBytes, rightFileName);
        if (leftAdapter is null)
        {
            return Task.FromResult(context.Fail(
                ExitCodes.UnsupportedOrCorrupt,
                "unsupported-format",
                $"No adapter can handle '{leftFileName}'."));
        }

        if (rightAdapter is null)
        {
            return Task.FromResult(context.Fail(
                ExitCodes.UnsupportedOrCorrupt,
                "unsupported-format",
                $"No adapter can handle '{rightFileName}'."));
        }

        if (!string.Equals(leftAdapter.FormatId, rightAdapter.FormatId, StringComparison.Ordinal))
        {
            throw new CliUsageException(
                $"Cannot diff projects of different formats ('{leftAdapter.FormatId}' vs '{rightAdapter.FormatId}').",
                "diff-format-mismatch");
        }

        ProjectGraph leftGraph;
        try
        {
            leftGraph = Lift(leftAdapter, leftBytes, leftFileName, cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return Task.FromResult(context.Fail(
                ExitCodes.UnsupportedOrCorrupt,
                "corrupt-left",
                $"Failed to decode/lift the left input: {exception.Message}"));
        }

        ProjectGraph rightGraph;
        try
        {
            rightGraph = Lift(rightAdapter, rightBytes, rightFileName, cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return Task.FromResult(context.Fail(
                ExitCodes.UnsupportedOrCorrupt,
                "corrupt-right",
                $"Failed to decode/lift the right input: {exception.Message}"));
        }

        var diff = SemanticDiffer.Diff(
            leftGraph,
            rightGraph,
            new DiffOptions { PluginStateDiffHook = PluginStateMergeService.Default });
        if (context.Json)
        {
            JsonOutput.WriteEnvelope(context.Stdout, JsonOutput.ToObject(diff), ExitCodes.Success);
        }
        else
        {
            WriteText(context, diff);
        }

        return Task.FromResult(ExitCodes.Success);
    }

    private static ProjectGraph Lift(
        IProjectAdapter adapter,
        byte[] bytes,
        string fileName,
        CancellationToken cancellationToken)
    {
        var document = adapter.Codec.Decode(bytes, fileName);
        return adapter.Lift(document, LiftOptions.Default, cancellationToken);
    }

    private static void WriteText(CommandContext context, SemanticDiff diff)
    {
        var output = context.CreateTextOutput();
        output.WriteKeyValues(
        [
            new KeyValuePair<string, string>("format", diff.FormatId),
            new KeyValuePair<string, string>("changes", FormatSummary(diff.Summary)),
        ]);
        if (context.Args.Has("--summary"))
        {
            return;
        }

        var includeParams = context.Args.Has("--params");
        foreach (var change in diff.Changes)
        {
            output.WriteLine(FormatHeader(change));
            foreach (var field in change.Fields)
            {
                output.WriteLine(
                    "  " + field.FieldName + ": "
                    + (field.BeforeDisplay ?? "(none)") + " -> " + (field.AfterDisplay ?? "(none)"));
                if (includeParams && field.PluginState is { } state)
                {
                    output.WriteLine("    " + FormatPluginState(state));
                }
            }
        }
    }

    private static string FormatSummary(DiffSummary summary)
    {
        var total = summary.Added + summary.Removed + summary.Modified + summary.Moved + summary.Reordered;
        return string.Create(
            CultureInfo.InvariantCulture,
            $"{total} (added={summary.Added}, removed={summary.Removed}, modified={summary.Modified}, moved={summary.Moved}, reordered={summary.Reordered}, fields={summary.FieldChanges}, plugin-state={summary.PluginStateChanges})");
    }

    private static string FormatHeader(EntityChange change)
    {
        var marker = change.ChangeType switch
        {
            EntityChangeType.Added => "+",
            EntityChangeType.Removed => "-",
            EntityChangeType.Modified => "~",
            EntityChangeType.Moved => ">",
            EntityChangeType.Reordered => ">",
            _ => "?",
        };
        var header = marker + " " + change.ChangeType + " " + change.DisplayPath + " [" + change.KeyPath + "]";
        if (change.ChangeType == EntityChangeType.Moved
            && change.PreviousParent is { } previous
            && change.Parent is { } parent)
        {
            header += string.Create(CultureInfo.InvariantCulture, $" (from {previous} to {parent})");
        }

        if (change.ChangeType == EntityChangeType.Reordered
            && change.BeforeIndex is { } before
            && change.AfterIndex is { } after)
        {
            header += string.Create(CultureInfo.InvariantCulture, $" (index {before} -> {after})");
        }

        return header;
    }

    private static string FormatPluginState(PluginStateChange state)
    {
        var beforeHash = state.BeforeHash?.ShortHex ?? "(none)";
        var afterHash = state.AfterHash?.ShortHex ?? "(none)";
        var encoding = state.NativeEncoding ?? "unknown";
        var mediaType = state.MediaType ?? "unknown";
        var beforeLength = state.BeforeLength?.ToString(CultureInfo.InvariantCulture) ?? "(none)";
        var afterLength = state.AfterLength?.ToString(CultureInfo.InvariantCulture) ?? "(none)";
        var builder = new StringBuilder(string.Create(
            CultureInfo.InvariantCulture,
            $"plugin-state: {beforeHash} -> {afterHash} ({encoding}, {mediaType}, {beforeLength} -> {afterLength} bytes)"));
        if (state.Method is not null)
        {
            builder.Append(", method ").Append(state.Method);
        }

        if (state.Parameters is { } parameters)
        {
            builder.Append(", parameters ").Append(parameters.ChangedCount.ToString(CultureInfo.InvariantCulture));
            if (parameters.ChangedParameterIds.Count > 0)
            {
                builder.Append(" [").Append(string.Join(", ", parameters.ChangedParameterIds)).Append(']');
            }
        }

        if (state.Chunks is { } chunks)
        {
            builder.Append(string.Create(
                CultureInfo.InvariantCulture,
                $", chunks changed={chunks.ChangedChunkIds.Count} added={chunks.AddedChunkIds.Count} removed={chunks.RemovedChunkIds.Count}"));
        }

        if (state.IsFullyExplained is false)
        {
            builder.Append(", not fully explained");
        }

        return builder.ToString();
    }
}
