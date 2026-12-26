using DAWMerge.Core.Abstractions;
using DAWMerge.Core.Conflicts;
using DAWMerge.Core.Model;
using DAWMerge.Core.State;

namespace DAWMerge.Core.Merge;

/// <summary>
/// Result of a three-way merge: the merged graph, the ordered operations that produce it, every
/// conflict (resolved or not), auto-resolutions, statistics and the overall status.
/// </summary>
public sealed record MergeResult(
    ProjectGraph Base,
    ProjectGraph Ours,
    ProjectGraph Theirs,
    ProjectGraph Merged,
    IReadOnlyList<MergeOperation> Operations,
    IReadOnlyList<Conflict> Conflicts,
    IReadOnlyList<AutoResolution> AutoResolutions,
    MergeStats Stats,
    MergeStateStatus Status,
    MergeOptions Options)
{
    /// <summary>True when at least one conflict has no recorded resolution.</summary>
    public bool HasUnresolvedConflicts
    {
        get
        {
            foreach (var conflict in Conflicts)
            {
                if (!conflict.IsResolved)
                {
                    return true;
                }
            }

            return false;
        }
    }

    public bool IsClean => Status == MergeStateStatus.Clean;
}
