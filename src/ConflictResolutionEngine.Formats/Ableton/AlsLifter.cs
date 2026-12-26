using ConflictResolutionEngine.Core.Abstractions;
using ConflictResolutionEngine.Core.Model;
using ConflictResolutionEngine.Native.Text;

namespace ConflictResolutionEngine.Formats.Ableton;

/// <summary>
/// Lifts a decoded Ableton Live Set into the format-independent <see cref="ProjectGraph"/>:
/// session, tracks (including the main/master track), devices, built-in parameters, clips, MIDI
/// notes, automation envelopes/events, scenes and locators. Anything not lifted stays protected by
/// the per-entity <see cref="AlsNativeDigest"/>.
/// </summary>
public static class AlsLifter
{
    public static ProjectGraph Lift(AlsDocument document, LiftOptions options, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(document);
        return Lift(document.Xml, options, cancellationToken);
    }

    public static ProjectGraph Lift(LosslessXmlDocument xml, LiftOptions options, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(xml);
        ArgumentNullException.ThrowIfNull(options);
        cancellationToken.ThrowIfCancellationRequested();
        var context = new AlsLiftContext(xml, options.ComputeNativeDigests);
        context.Run(cancellationToken);
        return context.Build();
    }
}
