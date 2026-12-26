using ConflictResolutionEngine.Core.Abstractions;

namespace ConflictResolutionEngine.Core.Diff;

/// <summary>
/// Options controlling <see cref="SemanticDiffer"/> and <see cref="SemanticTextProjection"/>.
/// <see cref="Tolerant"/> compares numeric field values with the schema epsilon values instead of
/// raw text; <see cref="DetectReorders"/> reports sibling order changes as <see cref="EntityChangeType.Reordered"/>.
/// </summary>
public sealed record DiffOptions(bool Tolerant = true, bool DetectReorders = true)
{
    public static DiffOptions Default { get; } = new();

    /// <summary>Optional plugin-state diff hook; when absent plugin-state changes carry hash/length only.</summary>
    public IPluginStateDiffHook? PluginStateDiffHook { get; init; }
}
