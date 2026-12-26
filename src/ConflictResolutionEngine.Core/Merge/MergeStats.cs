using ConflictResolutionEngine.Core.Conflicts;

namespace ConflictResolutionEngine.Core.Merge;

/// <summary>
/// Summary statistics for a merge run: entity/field counts, conflicts by kind and auto-resolutions
/// by rule.
/// </summary>
public sealed record MergeStats
{
    public int AddedEntities { get; init; }

    public int RemovedEntities { get; init; }

    public int ModifiedEntities { get; init; }

    public int MovedEntities { get; init; }

    public int FieldsMerged { get; init; }

    public int ConflictCount { get; init; }

    public int AutoResolutionCount { get; init; }

    public IReadOnlyDictionary<ConflictKind, int> ConflictsByKind { get; init; } =
        new Dictionary<ConflictKind, int>();

    public IReadOnlyDictionary<string, int> AutoResolutionsByRule { get; init; } =
        new Dictionary<string, int>();
}
