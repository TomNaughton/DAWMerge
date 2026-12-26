using ConflictResolutionEngine.Core.Model;

namespace ConflictResolutionEngine.Core.Abstractions;

public enum PatchIssueSeverity
{
    Info,
    Warning,
    Error,
}

/// <summary>A non-fatal or fatal problem recorded while patching a native document.</summary>
public sealed record PatchIssue(
    PatchIssueSeverity Severity,
    string Code,
    string Message,
    EntityId? Entity = null)
{
    public bool IsError => Severity == PatchIssueSeverity.Error;
}
