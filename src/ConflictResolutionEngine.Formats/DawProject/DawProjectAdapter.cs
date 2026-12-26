using ConflictResolutionEngine.Core.Abstractions;
using ConflictResolutionEngine.Core.Model;
using ConflictResolutionEngine.Native.Text;

namespace ConflictResolutionEngine.Formats.DawProject;

/// <summary>
/// DAWproject (<c>.dawproject</c>) adapter: ZIP codec, the schema-backed lifter and the lossless
/// project.xml/ZIP-entry patcher plus donor-id allocator.
/// </summary>
public sealed class DawProjectAdapter : IProjectAdapter
{
    public string FormatId => DawProjectCodec.FormatIdValue;

    public string DisplayName => "DAWproject (.dawproject)";

    public IFormatCodec Codec { get; } = new DawProjectCodec();

    public ProjectGraph Lift(NativeDocument document, LiftOptions options, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(options);
        cancellationToken.ThrowIfCancellationRequested();
        return document switch
        {
            ZipProjectDocument zip => DawProjectLifter.Lift(zip, options, cancellationToken),
            _ => throw new ArgumentException(
                $"Expected a ZIP project document, got '{document.GetType().Name}'.",
                nameof(document)),
        };
    }

    public NativePatchResult Apply(NativeDocument ours, NativePatchContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(ours);
        ArgumentNullException.ThrowIfNull(context);
        cancellationToken.ThrowIfCancellationRequested();
        if (ours is not ZipProjectDocument zip)
        {
            throw new ArgumentException(
                $"Expected a ZIP project document, got '{ours.GetType().Name}'.",
                nameof(ours));
        }

        return DawProjectPatcher.Apply(zip, context, cancellationToken);
    }

    public TimelineProjection? ProjectTimeline(ProjectGraph graph, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(graph);
        cancellationToken.ThrowIfCancellationRequested();
        return DawProjectTimelineProjector.Project(graph, cancellationToken);
    }

    public IEntityIdAllocator CreateIdAllocator(ProjectGraph targetGraph)
    {
        ArgumentNullException.ThrowIfNull(targetGraph);
        return new DawProjectIdAllocator(targetGraph);
    }
}
