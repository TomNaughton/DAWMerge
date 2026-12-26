using ConflictResolutionEngine.Core.Abstractions;
using ConflictResolutionEngine.Core.Conflicts;
using ConflictResolutionEngine.Core.Model;

namespace ConflictResolutionEngine.Core.Merge;

/// <summary>
/// Deterministic identifier derivation used by the merge engine: imported donor entities get a
/// stable <c>~merge:&lt;hex&gt;</c> id and conflicts get a stable <c>C-&lt;hex&gt;</c> id so repeated
/// merges of the same inputs produce identical output.
/// </summary>
public static class DeterministicId
{
    public const string ImportedPrefix = "~merge:";
    public const string ConflictPrefix = "C-";
    public const int ConflictIdHexLength = 10;

    /// <summary>Derives a fresh id for an entity imported from <paramref name="side"/>.</summary>
    public static EntityId Derive(EntityKind kind, EntityId donorId, DonorSide side)
    {
        var material = string.Concat("merge|", side.ToString(), "|", donorId.Kind.ToString(), "|", donorId.LocalId);
        return new EntityId(kind, ImportedPrefix + ContentHash.OfString(material).ShortHex);
    }

    /// <summary>
    /// Computes a stable conflict id: <c>"C-" + hex(SHA256(kind + "|" + entityKey + "|" + fieldName))[..10]</c>.
    /// </summary>
    public static string ConflictId(ConflictKind kind, string entityKey, string? fieldName)
    {
        ArgumentNullException.ThrowIfNull(entityKey);
        var material = string.Concat(kind.ToString(), "|", entityKey, "|", fieldName ?? string.Empty);
        return ConflictPrefix + ContentHash.OfString(material).ShortHex[..ConflictIdHexLength];
    }
}

/// <summary>
/// Default deterministic <see cref="IEntityIdAllocator"/>: derives <c>~merge:</c> ids and appends a
/// counter when the derived id collides with an existing or previously allocated id.
/// </summary>
public sealed class DeterministicIdAllocator : IEntityIdAllocator
{
    private readonly HashSet<EntityId> _used;

    public DeterministicIdAllocator(IEnumerable<EntityId>? seeds = null)
    {
        _used = seeds is null ? [] : [.. seeds];
    }

    public EntityId Allocate(EntityKind kind, EntityId donorId, DonorSide side)
    {
        var candidate = DeterministicId.Derive(kind, donorId, side);
        if (_used.Add(candidate))
        {
            return candidate;
        }

        var baseId = candidate.LocalId;
        for (var counter = 1; ; counter++)
        {
            var suffixed = new EntityId(kind, baseId + ":" + counter.ToString(System.Globalization.CultureInfo.InvariantCulture));
            if (_used.Add(suffixed))
            {
                return suffixed;
            }
        }
    }
}
