using ConflictResolutionEngine.Core.Model;
using ConflictResolutionEngine.Formats.Patching;
using ConflictResolutionEngine.Native.Text;

namespace ConflictResolutionEngine.Formats.DawProject;

/// <summary>
/// Rewrites a donor DAWproject XML element subtree so its native ids match the allocated merged
/// ids: entity elements get their <c>id</c> attribute rewritten (or inserted) and every attribute
/// value equal to a remapped donor id (for example a lanes <c>track</c> reference) follows it.
/// Only the imported subtree is touched.
/// </summary>
public static class DawProjectReferenceRemapper
{
    public static string RemapFragment(
        string rawXml,
        IReadOnlyDictionary<EntityId, EntityId> snapshotMap,
        ProjectGraph donorGraph,
        EntityId donorRootId)
    {
        ArgumentNullException.ThrowIfNull(rawXml);
        ArgumentNullException.ThrowIfNull(snapshotMap);
        ArgumentNullException.ThrowIfNull(donorGraph);
        var fragment = LosslessXmlParser.Parse(rawXml, "dp:fragment");
        var rootLocatorStart = donorGraph.TryGetEntity(donorRootId, out var rootEntity)
            && rootEntity?.Locator is { } rootLocator
            ? rootLocator.Start
            : 0;
        var offsets = new Dictionary<int, EntityId>();
        var rawIdMap = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var pair in snapshotMap)
        {
            if (!donorGraph.TryGetEntity(pair.Key, out var donorEntity) || donorEntity?.Locator is not { } locator)
            {
                continue;
            }

            var relative = locator.Start - rootLocatorStart;
            if (relative >= 0 && relative < rawXml.Length)
            {
                offsets[relative] = pair.Value;
            }

            if (TryRawId(pair.Key.LocalId, out var donorRaw)
                && TryRawId(pair.Value.LocalId, out var mergedRaw)
                && !string.Equals(donorRaw, mergedRaw, StringComparison.Ordinal))
            {
                rawIdMap[donorRaw] = mergedRaw;
            }
        }

        var edits = new List<(int Start, int Length, string Replacement)>();
        Walk(fragment.Root, rawXml, offsets, rawIdMap, edits);
        return PatchSupport.ApplyEdits(rawXml, edits);
    }

    private static void Walk(
        XmlElementNode element,
        string rawXml,
        IReadOnlyDictionary<int, EntityId> offsets,
        IReadOnlyDictionary<string, string> rawIdMap,
        List<(int Start, int Length, string Replacement)> edits)
    {
        var hasEntity = offsets.TryGetValue(element.Start, out var mergedId);
        if (hasEntity && TryRawId(mergedId.LocalId, out var newRawId))
        {
            var splice = PatchSupport.SetAttributeSplice("dp:fragment", rawXml, element, "id", newRawId);
            if (splice is not null)
            {
                edits.Add((splice.Start, splice.Length, splice.Replacement));
            }
        }

        foreach (var attribute in element.Attributes)
        {
            if (hasEntity && string.Equals(attribute.Name, "id", StringComparison.Ordinal))
            {
                continue;
            }

            if (rawIdMap.TryGetValue(attribute.Value, out var mapped))
            {
                var splice = PatchSupport.SetAttributeSplice("dp:fragment", rawXml, element, attribute.Name, mapped);
                if (splice is not null)
                {
                    edits.Add((splice.Start, splice.Length, splice.Replacement));
                }
            }
        }

        foreach (var child in element.ChildElements)
        {
            Walk(child, rawXml, offsets, rawIdMap, edits);
        }
    }

    private static bool TryRawId(string localId, out string raw)
    {
        raw = string.Empty;
        if (!localId.StartsWith("dp:", StringComparison.Ordinal))
        {
            return false;
        }

        raw = localId[3..];
        return raw.Length > 0;
    }
}