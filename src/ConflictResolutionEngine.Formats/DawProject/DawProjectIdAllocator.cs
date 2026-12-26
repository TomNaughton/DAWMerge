using System.Globalization;
using ConflictResolutionEngine.Core.Abstractions;
using ConflictResolutionEngine.Core.Model;

namespace ConflictResolutionEngine.Formats.DawProject;

/// <summary>
/// Deterministic DAWproject id allocation for donor additions. Existing target ids are never
/// reused; a donor id is preserved when free and otherwise a fresh <c>dp:id&lt;N&gt;</c> id is
/// allocated (children natural note ids are re-derived from the mapped clip id).
/// </summary>
public sealed class DawProjectIdAllocator : IEntityIdAllocator
{
    private const string NotePrefix = "~n:note:";

    private readonly HashSet<string> _used = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _entityMap = new(StringComparer.Ordinal);
    private int _next = 1;

    public DawProjectIdAllocator(ProjectGraph targetGraph)
    {
        ArgumentNullException.ThrowIfNull(targetGraph);
        foreach (var entity in targetGraph.Entities.Values)
        {
            _used.Add(entity.Id.LocalId);
            var localId = entity.Id.LocalId;
            if (localId.StartsWith("dp:id", StringComparison.Ordinal)
                && int.TryParse(localId[5..], NumberStyles.None, CultureInfo.InvariantCulture, out var numeric)
                && numeric >= _next)
            {
                _next = numeric + 1;
            }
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

        if (kind == EntityKind.MidiNote)
        {
            return AllocateNote(donorId);
        }

        if (_used.Add(donorId.LocalId))
        {
            _entityMap[donorId.LocalId] = donorId.LocalId;
            return donorId;
        }

        while (true)
        {
            var candidate = string.Create(CultureInfo.InvariantCulture, $"dp:id{_next++}");
            if (_used.Add(candidate))
            {
                _entityMap[donorId.LocalId] = candidate;
                return new EntityId(kind, candidate);
            }
        }
    }

    private EntityId AllocateNote(EntityId donorId)
    {
        var donorLocal = donorId.LocalId;
        var candidate = donorLocal;
        if (donorLocal.StartsWith(NotePrefix, StringComparison.Ordinal))
        {
            var remainder = donorLocal[NotePrefix.Length..];
            foreach (var pair in _entityMap)
            {
                if (pair.Key.Length == 0 || !remainder.StartsWith(pair.Key + ":", StringComparison.Ordinal))
                {
                    continue;
                }

                candidate = NotePrefix + pair.Value + ":" + remainder[(pair.Key.Length + 1)..];
                break;
            }
        }

        if (_used.Add(candidate))
        {
            _entityMap[donorLocal] = candidate;
            return new EntityId(EntityKind.MidiNote, candidate);
        }

        for (var attempt = 1; ; attempt++)
        {
            var suffixed = string.Create(CultureInfo.InvariantCulture, $"{candidate}:{attempt}");
            if (_used.Add(suffixed))
            {
                _entityMap[donorLocal] = suffixed;
                return new EntityId(EntityKind.MidiNote, suffixed);
            }
        }
    }
}