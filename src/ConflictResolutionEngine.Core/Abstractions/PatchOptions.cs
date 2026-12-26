namespace ConflictResolutionEngine.Core.Abstractions;

/// <summary>Options controlling how an adapter patches a native document.</summary>
public sealed record PatchOptions(bool IgnoreMissingLocators = false)
{
    public static PatchOptions Default { get; } = new();
}
