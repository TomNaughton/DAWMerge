using ConflictResolutionEngine.Core.Model;

namespace ConflictResolutionEngine.Core.Abstractions;

/// <summary>
/// Lifts a native document into a format-independent <see cref="ProjectGraph"/> and patches a native
/// document back from a merged graph. Adapters lift blobs but never interpret them.
/// </summary>
public interface IProjectAdapter
{
    string FormatId { get; }

    string DisplayName { get; }

    IFormatCodec Codec { get; }

    ProjectGraph Lift(NativeDocument document, LiftOptions options, CancellationToken cancellationToken);

    NativePatchResult Apply(NativeDocument ours, NativePatchContext context, CancellationToken cancellationToken);

    TimelineProjection? ProjectTimeline(ProjectGraph graph, CancellationToken cancellationToken);

    IEntityIdAllocator CreateIdAllocator(ProjectGraph targetGraph);
}
