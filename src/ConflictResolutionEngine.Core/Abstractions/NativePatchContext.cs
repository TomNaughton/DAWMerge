using ConflictResolutionEngine.Core.Model;

namespace ConflictResolutionEngine.Core.Abstractions;

/// <summary>
/// Everything an adapter needs to patch <c>ours</c> into the merged document: the three lifted graphs,
/// the merged graph, the ordered operations that produced it, any donor→target id remapping and the
/// decoded base/theirs documents used to copy donor native text. The patched <c>ours</c> document is
/// passed separately to <c>Apply</c>.
/// </summary>
public sealed record NativePatchContext(
    ProjectGraph BaseGraph,
    ProjectGraph OursGraph,
    ProjectGraph TheirsGraph,
    ProjectGraph MergedGraph,
    IReadOnlyList<MergeOperation> Operations,
    IReadOnlyDictionary<EntityId, EntityId> IdRemap,
    PatchOptions Options,
    NativeDocument? BaseDocument = null,
    NativeDocument? TheirsDocument = null);
