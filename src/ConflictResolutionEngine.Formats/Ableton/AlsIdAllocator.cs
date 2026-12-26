using System.Globalization;
using ConflictResolutionEngine.Core.Abstractions;
using ConflictResolutionEngine.Core.Model;

namespace ConflictResolutionEngine.Formats.Ableton;

/// <summary>
/// Deterministic ALS id allocation for donor additions. Entities from our own side keep their
/// existing native id (they are already in the target document); entities imported from the other
/// side receive fresh integer ids (<c>als:&lt;n&gt;</c>, <c>als:note:&lt;clip&gt;:&lt;n&gt;</c>,
/// <c>als:env:&lt;owner&gt;:&lt;pointee&gt;</c>, <c>als:evt:&lt;envKey&gt;:&lt;n&gt;</c>) derived
/// from the target graph and the allocation order, so repeated merges are byte-identical.
/// </summary>
public sealed class AlsIdAllocator : IEntityIdAllocator
{
    private const string NotePrefix = "als:note:";
    private const string EnvPrefix = "als:env:";
    private const string EventPrefix = "als:evt:";

    private readonly HashSet<string> _used = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _entityMap = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _envMap = new(StringComparer.Ordinal);
    private int _next;

    public AlsIdAllocator(ProjectGraph targetGraph)
    {
        ArgumentNullException.ThrowIfNull(targetGraph);
        var maximum = 0;
        foreach (var entity in targetGraph.Entities.Values)
        {
            _used.Add(entity.Id.LocalId);
            foreach (var segment in entity.Id.LocalId.Split(':'))
            {
                if (int.TryParse(segment, NumberStyles.None, CultureInfo.InvariantCulture, out var value)
                    && value > maximum)
                {
                    maximum = value;
                }
            }
        }

        _next = maximum + 1;
    }

    public EntityId Allocate(EntityKind kind, EntityId donorId, DonorSide side)
    {
        var donorLocal = donorId.LocalId;
        if (side == DonorSide.Ours)
        {
            _entityMap[donorLocal] = donorLocal;
            _used.Add(donorLocal);
            return donorId;
        }

        return kind switch
        {
            EntityKind.MidiNote => AllocateNote(donorId),
            EntityKind.AutomationEnvelope => AllocateEnvelope(donorId),
            EntityKind.AutomationEvent => AllocateEvent(donorId),
            _ => AllocatePlain(kind, donorId),
        };
    }

    private EntityId AllocatePlain(EntityKind kind, EntityId donorId)
    {
        while (true)
        {
            var candidate = string.Create(CultureInfo.InvariantCulture, $"als:{_next++}");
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
        var clipText = "1";
        if (donorLocal.StartsWith(NotePrefix, StringComparison.Ordinal))
        {
            var remainder = donorLocal[NotePrefix.Length..];
            var lastColon = remainder.LastIndexOf(':');
            if (lastColon > 0)
            {
                var donorClipText = remainder[..lastColon];
                var donorClipLocal = "als:" + donorClipText;
                var mappedClip = _entityMap.TryGetValue(donorClipLocal, out var value) ? value : donorClipLocal;
                clipText = mappedClip.StartsWith("als:", StringComparison.Ordinal) ? mappedClip[4..] : donorClipText;
            }
        }

        while (true)
        {
            var candidate = string.Create(CultureInfo.InvariantCulture, $"als:note:{clipText}:{_next++}");
            if (_used.Add(candidate))
            {
                _entityMap[donorLocal] = candidate;
                return new EntityId(EntityKind.MidiNote, candidate);
            }
        }
    }

    private EntityId AllocateEnvelope(EntityId donorId)
    {
        var donorLocal = donorId.LocalId;
        var envKey = donorLocal.StartsWith(EnvPrefix, StringComparison.Ordinal)
            ? donorLocal[EnvPrefix.Length..]
            : donorLocal;
        var (ownerLocal, pointee) = SplitEnvKey(envKey);
        var mappedOwner = _entityMap.TryGetValue(ownerLocal, out var value) ? value : ownerLocal;
        var newEnvKey = string.IsNullOrEmpty(pointee) ? mappedOwner : mappedOwner + ":" + pointee;
        var candidate = EnvPrefix + newEnvKey;
        _used.Add(candidate);
        _entityMap[donorLocal] = candidate;
        _envMap[envKey] = newEnvKey;
        return new EntityId(EntityKind.AutomationEnvelope, candidate);
    }

    private EntityId AllocateEvent(EntityId donorId)
    {
        var donorLocal = donorId.LocalId;
        var envKey = string.Empty;
        if (donorLocal.StartsWith(EventPrefix, StringComparison.Ordinal))
        {
            var remainder = donorLocal[EventPrefix.Length..];
            var lastColon = remainder.LastIndexOf(':');
            if (lastColon > 0)
            {
                envKey = remainder[..lastColon];
            }
        }

        var newEnvKey = _envMap.TryGetValue(envKey, out var mapped) ? mapped : envKey;
        while (true)
        {
            var number = _next++;
            var candidate = string.IsNullOrEmpty(newEnvKey)
                ? string.Create(CultureInfo.InvariantCulture, $"{EventPrefix}{number}")
                : string.Create(CultureInfo.InvariantCulture, $"{EventPrefix}{newEnvKey}:{number}");
            if (_used.Add(candidate))
            {
                _entityMap[donorLocal] = candidate;
                return new EntityId(EntityKind.AutomationEvent, candidate);
            }
        }
    }

    private (string OwnerLocal, string Pointee) SplitEnvKey(string envKey)
    {
        foreach (var key in _entityMap.Keys)
        {
            if (envKey.StartsWith(key + ":", StringComparison.Ordinal))
            {
                return (key, envKey[(key.Length + 1)..]);
            }
        }

        if (envKey.StartsWith("als:", StringComparison.Ordinal))
        {
            var second = envKey.IndexOf(':', 4);
            if (second > 0)
            {
                return (envKey[..second], envKey[(second + 1)..]);
            }
        }

        return (envKey, string.Empty);
    }
}