namespace ConflictResolutionEngine.Core.Model;

/// <summary>
/// Strategy used when both sides changed the same field differently.
/// </summary>
public enum MergeStrategy
{
    ThreeWay,
    PreferOurs,
    PreferTheirs,
    PreferLarger,
    PreferSmaller,
    Ignore,
    Reject,
}
