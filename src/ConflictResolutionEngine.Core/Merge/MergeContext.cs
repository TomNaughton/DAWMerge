using ConflictResolutionEngine.Core.Abstractions;
using ConflictResolutionEngine.Core.Conflicts;
using ConflictResolutionEngine.Core.Model;
using ConflictResolutionEngine.Core.State;

namespace ConflictResolutionEngine.Core.Merge;

/// <summary>
/// Mutable working state of a single merge run: the three input graphs, options, the id allocator,
/// the decision lookup and the accumulated operations/conflicts/auto-resolutions.
/// </summary>
public sealed class MergeContext
{
    private readonly Dictionary<string, DecisionRecord> _decisions;

    public MergeContext(
        ProjectGraph baseGraph,
        ProjectGraph ours,
        ProjectGraph theirs,
        MergeOptions options,
        IEntityIdAllocator? idAllocator = null)
    {
        ArgumentNullException.ThrowIfNull(baseGraph);
        ArgumentNullException.ThrowIfNull(ours);
        ArgumentNullException.ThrowIfNull(theirs);
        ArgumentNullException.ThrowIfNull(options);
        Base = baseGraph;
        Ours = ours;
        Theirs = theirs;
        Options = options;
        IdAllocator = idAllocator ?? options.IdAllocator ?? new DeterministicIdAllocator(ours.Entities.Keys);
        _decisions = new Dictionary<string, DecisionRecord>(StringComparer.Ordinal);
        foreach (var record in options.Decisions)
        {
            if (record is not null && !string.IsNullOrEmpty(record.ConflictId))
            {
                _decisions[record.ConflictId] = record;
            }
        }
    }

    public ProjectGraph Base { get; }

    public ProjectGraph Ours { get; }

    public ProjectGraph Theirs { get; }

    public MergeOptions Options { get; }

    public IEntityIdAllocator IdAllocator { get; }

    public IReadOnlyList<DecisionRecord> Decisions => Options.Decisions;

    public List<MergeOperation> Operations { get; } = [];

    public List<Conflict> Conflicts { get; } = [];

    public List<AutoResolution> AutoResolutions { get; } = [];

    /// <summary>Returns the latest decision option id for a conflict, or <c>null</c>.</summary>
    public string? OptionFor(Conflict conflict)
    {
        ArgumentNullException.ThrowIfNull(conflict);
        return _decisions.TryGetValue(conflict.Id, out var record) ? record.OptionId : null;
    }

    /// <summary>Returns the latest decision record for a conflict id, or <c>null</c>.</summary>
    public DecisionRecord? DecisionFor(string conflictId)
    {
        return _decisions.TryGetValue(conflictId, out var record) ? record : null;
    }

    /// <summary>Applies a decision record to the conflict when one exists for its id.</summary>
    public Conflict ApplyDecision(Conflict conflict)
    {
        ArgumentNullException.ThrowIfNull(conflict);
        var record = DecisionFor(conflict.Id);
        if (record is null)
        {
            return conflict;
        }

        var option = conflict.FindOption(record.OptionId);
        if (option is null)
        {
            return conflict;
        }

        return conflict.Resolve(new ConflictResolution(option.Id, option.Action, record.Actor, record.TimestampUtc));
    }

    /// <summary>Applies any decision, records the conflict and returns it.</summary>
    public Conflict RecordConflict(Conflict conflict)
    {
        ArgumentNullException.ThrowIfNull(conflict);
        var resolved = ApplyDecision(conflict);
        Conflicts.Add(resolved);
        return resolved;
    }

    public void RecordAutoResolution(AutoResolution autoResolution)
    {
        ArgumentNullException.ThrowIfNull(autoResolution);
        AutoResolutions.Add(autoResolution);
    }

    public void RecordOperation(MergeOperation operation)
    {
        ArgumentNullException.ThrowIfNull(operation);
        Operations.Add(operation);
    }

    /// <summary>Stable entity path key used for conflict ids and display, preferring the target graph.</summary>
    public string KeyOf(EntityId id)
    {
        if (Ours.TryGetEntity(id, out _))
        {
            return Ours.PathOf(id).KeyString();
        }

        if (Theirs.TryGetEntity(id, out _))
        {
            return Theirs.PathOf(id).KeyString();
        }

        if (Base.TryGetEntity(id, out _))
        {
            return Base.PathOf(id).KeyString();
        }

        return id.ToString();
    }

    /// <summary>Human-readable display path, preferring the target graph.</summary>
    public string DisplayPathOf(EntityId id)
    {
        if (Ours.TryGetEntity(id, out _))
        {
            return Ours.DisplayPath(id);
        }

        if (Theirs.TryGetEntity(id, out _))
        {
            return Theirs.DisplayPath(id);
        }

        if (Base.TryGetEntity(id, out _))
        {
            return Base.DisplayPath(id);
        }

        return id.ToString();
    }
}
