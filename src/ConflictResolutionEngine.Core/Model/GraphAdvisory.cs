namespace ConflictResolutionEngine.Core.Model;

/// <summary>
/// A non-fatal note produced while lifting a native document (for example a fallback identity or
/// a schema locator that did not resolve).
/// </summary>
public sealed record GraphAdvisory(string Code, string Message, EntityId? Entity = null);
