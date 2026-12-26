namespace ConflictResolutionEngine.Core.Abstractions;

/// <summary>The patched native document plus every issue the patcher recorded.</summary>
public sealed record NativePatchResult(
    NativeDocument Document,
    IReadOnlyList<PatchIssue> Issues)
{
    public bool Succeeded => !Issues.Any(static issue => issue.IsError);
}
