using ConflictResolutionEngine.Core.Conflicts;
using ConflictResolutionEngine.Core.Model;

namespace ConflictResolutionEngine.Core.Merge;

/// <summary>
/// The only constructor of <see cref="Conflict"/> instances. Computes stable conflict ids, the
/// option list for each conflict kind and the acoustic scope of an entity/field.
/// </summary>
public static class MergeConflictFactory
{
    public const string OptionOurs = "ours";
    public const string OptionTheirs = "theirs";
    public const string OptionBase = "base";
    public const string OptionBoth = "both";
    public const string OptionMergedBlob = "merged-blob";
    public const string OptionAcceptMerged = "accept-merged";

    /// <summary>Entity key used by the session-level acoustic verification conflict.</summary>
    public const string AcousticVerificationKey = "acoustic-verification";

    public static Conflict CreateFieldConflict(
        EntityId entity,
        string entityKey,
        string fieldName,
        FieldValue? baseValue,
        FieldValue? oursValue,
        FieldValue? theirsValue,
        ConflictKind kind = ConflictKind.FieldValue,
        AcousticScope? scope = null,
        string? explanation = null,
        PluginStateEvidence? pluginEvidence = null)
    {
        ArgumentNullException.ThrowIfNull(entityKey);
        ArgumentNullException.ThrowIfNull(fieldName);
        var id = DeterministicId.ConflictId(kind, entityKey, fieldName);
        var options = OptionsFor(kind, pluginEvidence?.MergedBlob is not null);
        var text = explanation ?? $"Field '{fieldName}' changed differently on both sides.";
        return new Conflict(
            id,
            kind,
            entity,
            fieldName,
            entityKey,
            text,
            options,
            scope,
            baseValue,
            oursValue,
            theirsValue,
            pluginEvidence);
    }

    public static Conflict CreateEntityConflict(
        EntityId entity,
        string entityKey,
        ConflictKind kind,
        string explanation,
        string? fieldName = null,
        AcousticScope? scope = null,
        FieldValue? baseValue = null,
        FieldValue? oursValue = null,
        FieldValue? theirsValue = null,
        PluginStateEvidence? pluginEvidence = null)
    {
        ArgumentNullException.ThrowIfNull(entityKey);
        ArgumentNullException.ThrowIfNull(explanation);
        var id = DeterministicId.ConflictId(kind, entityKey, fieldName);
        var options = OptionsFor(kind, pluginEvidence?.MergedBlob is not null);
        return new Conflict(
            id,
            kind,
            entity,
            fieldName,
            entityKey,
            explanation,
            options,
            scope,
            baseValue,
            oursValue,
            theirsValue,
            pluginEvidence);
    }

    public static IReadOnlyList<ResolutionOption> OptionsFor(ConflictKind kind, bool hasMergedBlob = false)
    {
        switch (kind)
        {
            case ConflictKind.FieldValue:
            case ConflictKind.DeleteModify:
            case ConflictKind.Reorder:
            case ConflictKind.MoveMove:
                return [Ours(), Theirs(), Base()];
            case ConflictKind.ParentChange:
            case ConflictKind.ReferenceIntegrity:
            case ConflictKind.OpaqueChange:
            case ConflictKind.PluginOpaqueState:
            case ConflictKind.PluginNonParametric:
            case ConflictKind.UnsupportedEntity:
                return [Ours(), Theirs()];
            case ConflictKind.AddAdd:
                return
                [
                    Ours(),
                    Theirs(),
                    new ResolutionOption(OptionBoth, ResolutionAction.KeepBoth, "Keep both", null),
                ];
            case ConflictKind.PluginResidualState:
                return hasMergedBlob
                    ? [Ours(), Theirs(), new ResolutionOption(OptionMergedBlob, ResolutionAction.TakeMergedPluginState, "Merged plugin state", null)]
                    : [Ours(), Theirs()];
            case ConflictKind.AcousticVerification:
                return
                [
                    new ResolutionOption(OptionAcceptMerged, ResolutionAction.AcceptMerged, "Accept merged", null),
                    Ours(),
                    Theirs(),
                ];
            default:
                return [Ours(), Theirs()];
        }
    }

    /// <summary>
    /// Builds the acoustic scope for a conflict: ancestor track ids, clip time window when known
    /// (otherwise the whole timeline) and whether an audible check is required.
    /// </summary>
    public static AcousticScope BuildScope(ProjectGraph graph, EntityId entity, string? fieldName, FieldDescriptor? descriptor)
    {
        ArgumentNullException.ThrowIfNull(graph);
        var segments = graph.PathOf(entity).Segments;
        var trackIds = new List<EntityId>();
        foreach (var segment in segments)
        {
            if (segment.Kind == EntityKind.Track)
            {
                trackIds.Add(segment);
            }
        }

        var start = 0.0;
        var end = graph.Timeline?.LengthSeconds ?? 0.0;
        for (var index = segments.Count - 1; index >= 0; index--)
        {
            if (!graph.TryGetEntity(segments[index], out var candidate) || candidate is null)
            {
                continue;
            }

            if (candidate.Fields.TryGetValue("clip.start", out var startValue)
                && candidate.Fields.TryGetValue("clip.end", out var endValue)
                && startValue is NumberFieldValue startNumber
                && endValue is NumberFieldValue endNumber)
            {
                start = startNumber.Value;
                end = endNumber.Value;
                break;
            }
        }

        var requiresAudio = descriptor?.Sensitivity != FieldSensitivity.Cosmetic && IsAudibleField(fieldName);
        return new AcousticScope(trackIds, start, end, requiresAudio);
    }

    /// <summary>
    /// True when a field name changes what the mix sounds like: note fields, plugin state and the
    /// gain/pan/mute/volume leaves. Used for acoustic scopes and audio-equivalence decisions.
    /// </summary>
    public static bool IsAudibleField(string? fieldName)
    {
        if (string.IsNullOrEmpty(fieldName))
        {
            return true;
        }

        if (fieldName.StartsWith("note.", StringComparison.Ordinal))
        {
            return true;
        }

        var leaf = fieldName[(fieldName.LastIndexOf('.') + 1)..];
        return leaf switch
        {
            "gain" or "pan" or "mute" or "volume" or "state" => true,
            _ => false,
        };
    }

    private static ResolutionOption Ours() => new(OptionOurs, ResolutionAction.TakeOurs, "Ours", DonorSide.Ours);

    private static ResolutionOption Theirs() => new(OptionTheirs, ResolutionAction.TakeTheirs, "Theirs", DonorSide.Theirs);

    private static ResolutionOption Base() => new(OptionBase, ResolutionAction.TakeBase, "Base", null);
}
