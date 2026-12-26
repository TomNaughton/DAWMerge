using ConflictResolutionEngine.Core.Model;

namespace ConflictResolutionEngine.Core.Conflicts;

/// <summary>
/// Audio evidence scope for a conflict: the affected track ids and time window, plus whether an
/// audible check is required at all. <see cref="RequiresAudibleCheck"/> is <c>false</c> for purely
/// cosmetic fields.
/// </summary>
public sealed record AcousticScope(
    IReadOnlyList<EntityId> TrackIds,
    double StartSeconds,
    double EndSeconds,
    bool RequiresAudibleCheck);
