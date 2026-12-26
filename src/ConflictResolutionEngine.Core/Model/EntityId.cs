using System.Globalization;
using System.Text.Json.Serialization;
using ConflictResolutionEngine.Core.Json;

namespace ConflictResolutionEngine.Core.Model;

/// <summary>
/// Identity of an entity inside a project graph. <see cref="LocalId"/> is adapter-namespaced
/// (for example <c>als:13</c>, <c>als:note:2:1</c>, <c>rpp:track:{guid}</c>, <c>dp:id2</c> or
/// <c>~n:&lt;kind&gt;:&lt;12-hex&gt;</c> for natural keys). Equality is ordinal on both parts.
/// </summary>
[JsonConverter(typeof(EntityIdJsonConverter))]
public readonly record struct EntityId
{
    public EntityId(EntityKind kind, string localId)
    {
        ArgumentNullException.ThrowIfNull(localId);
        Kind = kind;
        LocalId = localId;
    }

    /// <summary>The sentinel identity <c>(Session, "")</c>.</summary>
    public static EntityId None { get; } = new(EntityKind.Session, string.Empty);

    public EntityKind Kind { get; }

    public string LocalId { get; }

    public bool IsNone => Kind == EntityKind.Session && string.IsNullOrEmpty(LocalId);

    /// <summary>
    /// Parses the canonical <c>Kind:LocalId</c> string produced by <see cref="ToString"/>.
    /// </summary>
    public static bool TryParse(string? text, out EntityId id)
    {
        id = None;
        if (string.IsNullOrEmpty(text))
        {
            return false;
        }

        var separator = text.IndexOf(':', StringComparison.Ordinal);
        if (separator <= 0)
        {
            return false;
        }

        var kindText = text[..separator];
        var found = false;
        var kind = EntityKind.Session;
        foreach (var candidate in Enum.GetValues<EntityKind>())
        {
            if (string.Equals(candidate.ToString(), kindText, StringComparison.OrdinalIgnoreCase))
            {
                kind = candidate;
                found = true;
                break;
            }
        }

        if (!found)
        {
            return false;
        }

        id = new EntityId(kind, text[(separator + 1)..]);
        return true;
    }

    public override string ToString()
    {
        return string.Create(CultureInfo.InvariantCulture, $"{Kind}:{LocalId ?? string.Empty}");
    }
}
