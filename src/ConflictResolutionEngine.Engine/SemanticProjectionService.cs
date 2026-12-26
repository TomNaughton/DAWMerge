using ConflictResolutionEngine.Core.Abstractions;
using ConflictResolutionEngine.Core.Diff;
using ConflictResolutionEngine.Formats;

namespace ConflictResolutionEngine.Engine;

/// <summary>
/// Result of formatting a project file as semantic text. <see cref="Supported"/> is false for
/// unsupported or corrupt input so callers (Git textconv) can still exit 0.
/// </summary>
public sealed record SemanticProjectionResult(bool Supported, string FormatId, string Text);

/// <summary>
/// Decodes, lifts and projects one project file into <see cref="SemanticTextProjection"/>. Lives in
/// Engine so the VCS layer uses textconv without referencing the format adapters directly.
/// </summary>
public static class SemanticProjectionService
{
    public static SemanticProjectionResult TryProject(
        byte[] bytes,
        string? fileName,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        var adapter = AdapterRegistry.CreateDefault().Resolve(bytes, fileName);
        if (adapter is null)
        {
            return new SemanticProjectionResult(false, string.Empty, string.Empty);
        }

        try
        {
            var document = adapter.Codec.Decode(bytes, fileName);
            var graph = adapter.Lift(document, LiftOptions.Default, cancellationToken);
            return new SemanticProjectionResult(true, graph.FormatId, SemanticTextProjection.Format(graph));
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return new SemanticProjectionResult(false, string.Empty, string.Empty);
        }
    }
}