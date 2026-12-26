namespace ConflictResolutionEngine.Core.Abstractions;

/// <summary>Options controlling how an adapter lifts a native document into a graph.</summary>
public sealed record LiftOptions(bool ComputeNativeDigests = true)
{
    public static LiftOptions Default { get; } = new();
}
