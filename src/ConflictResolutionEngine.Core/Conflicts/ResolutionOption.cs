using ConflictResolutionEngine.Core.Model;

namespace ConflictResolutionEngine.Core.Conflicts;

/// <summary>
/// One selectable resolution for a conflict. Standard ids are <c>ours</c>, <c>theirs</c>,
/// <c>base</c>, <c>both</c> and <c>merged-blob</c>.
/// </summary>
public sealed record ResolutionOption(
    string Id,
    ResolutionAction Action,
    string Label,
    DonorSide? Donor = null,
    FieldValue? Value = null);
