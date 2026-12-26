namespace ConflictResolutionEngine.Core.Diff;

/// <summary>Counts of every change category in a <see cref="SemanticDiff"/>.</summary>
public sealed record DiffSummary(
    int Added,
    int Removed,
    int Modified,
    int Moved,
    int Reordered,
    int FieldChanges,
    int PluginStateChanges)
{
    public static DiffSummary Empty { get; } = new(0, 0, 0, 0, 0, 0, 0);
}
