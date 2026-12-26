using System.Globalization;
using ConflictResolutionEngine.Core.Abstractions;
using ConflictResolutionEngine.Core.Model;

namespace ConflictResolutionEngine.Formats.Reaper;

/// <summary>
/// Deterministic RPP id allocation for donor additions. Entities from our side keep their ids;
/// imported entities keep their donor identity when it is free (GUID preserved, natural note ids
/// re-derived from the mapped clip) and receive a derived GUID (<see cref="RppGuid.Derive"/>) when
/// the donor GUID collides with an existing or already allocated id.
/// </summary>
public sealed class RppIdAllocator : IEntityIdAllocator
{
    private readonly HashSet<string> _used = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _entityMap = new(StringComparer.Ordinal);

    public RppIdAllocator(ProjectGraph targetGraph)
    {
        ArgumentNullException.ThrowIfNull(targetGraph);
        foreach (var entity in targetGraph.Entities.Values)
        {
            _used.Add(entity.Id.LocalId);
        }
    }

    public EntityId Allocate(EntityKind kind, EntityId donorId, DonorSide side)
    {
        if (side == DonorSide.Ours)
        {
            _entityMap[donorId.LocalId] = donorId.LocalId;
            _used.Add(donorId.LocalId);
            return donorId;
        }

        return kind switch
        {
            EntityKind.MidiNote => AllocateDerived(kind, donorId, "~n:note:"),
            EntityKind.AutomationEnvelope => AllocateDerived(kind, donorId, "rpp:env:"),
            EntityKind.AutomationEvent => AllocateDerived(kind, donorId, "rpp:pt:"),
            EntityKind.Track => AllocateGuid(kind, donorId, side, "rpp:track:"),
            EntityKind.Device => AllocateGuid(kind, donorId, side, "rpp:fx:"),
            EntityKind.Clip => AllocateGuid(kind, donorId, side, "rpp:item:"),
            _ => AllocatePlain(kind, donorId),
        };
    }

    private EntityId AllocateGuid(EntityKind kind, EntityId donorId, DonorSide side, string prefix)
    {
        var donorLocal = donorId.LocalId;
        if (donorLocal.StartsWith(prefix, StringComparison.Ordinal))
        {
            var guid = donorLocal[prefix.Length..];
            if (RppGuid.TryParse(guid, out _) && _used.Add(donorLocal))
            {
                _entityMap[donorLocal] = donorLocal;
                return new EntityId(kind, donorLocal);
            }

            for (var attempt = 0; ; attempt++)
            {
                var derived = RppGuid.Derive(kind, donorId, side, attempt);
                var candidate = prefix + derived;
                if (_used.Add(candidate))
                {
                    _entityMap[donorLocal] = candidate;
                    return new EntityId(kind, candidate);
                }
            }
        }

        return AllocatePlain(kind, donorId);
    }

    private EntityId AllocatePlain(EntityKind kind, EntityId donorId)
    {
        var donorLocal = donorId.LocalId;
        if (_used.Add(donorLocal))
        {
            _entityMap[donorLocal] = donorLocal;
            return new EntityId(kind, donorLocal);
        }

        for (var attempt = 0; ; attempt++)
        {
            var guid = RppGuid.Derive(kind, donorId, DonorSide.Theirs, attempt);
            var candidate = string.Create(CultureInfo.InvariantCulture, $"~n:{kind.ToString().ToLowerInvariant()}:{guid}");
            if (_used.Add(candidate))
            {
                _entityMap[donorLocal] = candidate;
                return new EntityId(kind, candidate);
            }
        }
    }

    private EntityId AllocateDerived(EntityKind kind, EntityId donorId, string prefix)
    {
        var donorLocal = donorId.LocalId;
        var candidate = donorLocal;
        if (donorLocal.StartsWith(prefix, StringComparison.Ordinal))
        {
            var remainder = donorLocal[prefix.Length..];
            foreach (var pair in _entityMap)
            {
                if (pair.Key.Length == 0 || !remainder.StartsWith(pair.Key + ":", StringComparison.Ordinal))
                {
                    continue;
                }

                var rest = remainder[(pair.Key.Length + 1)..];
                candidate = prefix + pair.Value + ":" + rest;
                break;
            }
        }

        if (_used.Add(candidate))
        {
            _entityMap[donorLocal] = candidate;
            return new EntityId(kind, candidate);
        }

        for (var attempt = 1; ; attempt++)
        {
            var suffixed = string.Create(CultureInfo.InvariantCulture, $"{candidate}:{attempt}");
            if (_used.Add(suffixed))
            {
                _entityMap[donorLocal] = suffixed;
                return new EntityId(kind, suffixed);
            }
        }
    }
}