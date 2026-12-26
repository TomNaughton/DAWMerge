namespace ConflictResolutionEngine.Core.Model;

/// <summary>
/// One entity in a lifted project graph. <see cref="NativeDigest"/> is a noise-stripped hash of the
/// entity's native representation; <see cref="IsOpaque"/> marks entities whose native content could
/// not be lifted and therefore merge only by wholesale side choice.
/// </summary>
public sealed record ProjectEntity(
    EntityId Id,
    EntityKind Kind,
    EntityId? Parent,
    string? Name,
    IReadOnlyList<EntityId> Children,
    IReadOnlyDictionary<string, FieldValue> Fields,
    NativeLocator? Locator,
    ContentHash NativeDigest,
    bool IsOpaque);
