namespace ConflictResolutionEngine.Core.Conflicts;

/// <summary>
/// The recorded decision for a conflict: which option was chosen, who chose it and when.
/// </summary>
public sealed record ConflictResolution(
    string OptionId,
    ResolutionAction Action,
    string Actor,
    DateTimeOffset TimestampUtc);
