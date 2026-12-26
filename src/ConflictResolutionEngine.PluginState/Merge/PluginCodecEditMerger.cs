using ConflictResolutionEngine.Core.Abstractions;
using ConflictResolutionEngine.Core.Merge;
using ConflictResolutionEngine.Core.Model;
using ConflictResolutionEngine.PluginState.Text;

namespace ConflictResolutionEngine.PluginState.Merge;

/// <summary>
/// Three-way merges flattened parameter snapshots for the text-codec merge path. Values are compared
/// with the documented tolerance (<c>max(1e-9, 1e-7 * max(|a|, |b|))</c>) and exact display text.
/// Leaves both sides changed differently become parameter conflicts, as do structural additions and
/// removals that a leaf edit cannot express.
/// </summary>
public static class PluginCodecEditMerger
{
    public static ParameterMergeResult Merge(
        ParameterSnapshot baseSnapshot,
        ParameterSnapshot ours,
        ParameterSnapshot theirs)
    {
        ArgumentNullException.ThrowIfNull(baseSnapshot);
        ArgumentNullException.ThrowIfNull(ours);
        ArgumentNullException.ThrowIfNull(theirs);
        var baseById = Index(baseSnapshot);
        var oursById = Index(ours);
        var theirsById = Index(theirs);

        var merged = new List<PluginParameterValue>();
        var edits = new List<ParameterEdit>();
        var decisions = new List<ParameterDecision>();
        var conflicts = new List<string>();
        foreach (var id in UnionIds(baseSnapshot, ours, theirs))
        {
            baseById.TryGetValue(id, out var baseValue);
            oursById.TryGetValue(id, out var oursValue);
            theirsById.TryGetValue(id, out var theirsValue);
            var oursUnchanged = ParameterSnapshotComparer.ValuesEquivalent(oursValue, baseValue);
            var theirsUnchanged = ParameterSnapshotComparer.ValuesEquivalent(theirsValue, baseValue);
            PluginParameterValue? mergedValue;
            string? source = null;
            if (oursUnchanged && theirsUnchanged)
            {
                mergedValue = oursValue ?? theirsValue ?? baseValue;
            }
            else if (oursUnchanged)
            {
                mergedValue = theirsValue;
                source = MergeSources.Theirs;
            }
            else if (theirsUnchanged)
            {
                mergedValue = oursValue;
                source = MergeSources.Ours;
            }
            else if (ParameterSnapshotComparer.ValuesEquivalent(oursValue, theirsValue))
            {
                mergedValue = oursValue;
                source = MergeSources.Merged;
            }
            else
            {
                conflicts.Add(id);
                continue;
            }

            if (mergedValue is null || baseValue is null)
            {
                // A parameter added or removed relative to base cannot be expressed as a leaf edit.
                conflicts.Add(id);
                continue;
            }

            merged.Add(mergedValue);
            if (!ParameterSnapshotComparer.ValuesEquivalent(mergedValue, baseValue))
            {
                edits.Add(new ParameterEdit(id, mergedValue.Normalized ?? mergedValue.Plain, mergedValue.Display));
            }

            if (source is not null)
            {
                decisions.Add(new ParameterDecision(id, mergedValue.Name, source, ToFieldValue(mergedValue)));
            }
        }

        return new ParameterMergeResult(merged, edits, decisions, conflicts);
    }

    private static Dictionary<string, PluginParameterValue> Index(ParameterSnapshot snapshot)
    {
        var index = new Dictionary<string, PluginParameterValue>(snapshot.Parameters.Count, StringComparer.Ordinal);
        foreach (var value in snapshot.Parameters)
        {
            index[value.Id] = value;
        }

        return index;
    }

    private static List<string> UnionIds(ParameterSnapshot baseSnapshot, ParameterSnapshot ours, ParameterSnapshot theirs)
    {
        var ids = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        AddIds(baseSnapshot, ids, seen);
        AddIds(ours, ids, seen);
        AddIds(theirs, ids, seen);
        return ids;
    }

    private static void AddIds(ParameterSnapshot snapshot, List<string> ids, HashSet<string> seen)
    {
        foreach (var value in snapshot.Parameters)
        {
            if (seen.Add(value.Id))
            {
                ids.Add(value.Id);
            }
        }
    }

    private static FieldValue ToFieldValue(PluginParameterValue value)
    {
        return value.Normalized is { } numeric
            ? new NumberFieldValue(numeric, ValueUnit.None, ParameterSnapshotComparer.FormatNumber(numeric))
            : new TextFieldValue(value.Display);
    }
}
