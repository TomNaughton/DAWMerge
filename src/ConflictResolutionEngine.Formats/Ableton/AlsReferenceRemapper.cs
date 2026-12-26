using System.Globalization;
using ConflictResolutionEngine.Core.Abstractions;
using ConflictResolutionEngine.Core.Model;
using ConflictResolutionEngine.Formats.Patching;
using ConflictResolutionEngine.Native.Text;

namespace ConflictResolutionEngine.Formats.Ableton;

/// <summary>
/// Rewrites a donor ALS element subtree so its native ids match the allocated merged ids: every
/// lifted entity element gets its <c>Id</c>/<c>NoteId</c> attribute rewritten (or inserted), the
/// envelope <c>PointeeId</c> reference follows the owning entity and each clip's
/// <c>NoteIdGenerator/NextId</c> is raised above the highest imported <c>NoteId</c>. Only the
/// imported subtree is touched.
/// </summary>
public static class AlsReferenceRemapper
{
    private const string NotePrefix = "als:note:";

    public static string RemapFragment(
        string rawXml,
        IReadOnlyDictionary<EntityId, EntityId> snapshotMap,
        ProjectGraph donorGraph,
        EntityId donorRootId,
        ICollection<string> issues)
    {
        ArgumentNullException.ThrowIfNull(rawXml);
        ArgumentNullException.ThrowIfNull(snapshotMap);
        ArgumentNullException.ThrowIfNull(donorGraph);
        ArgumentNullException.ThrowIfNull(issues);
        var fragment = LosslessXmlParser.Parse(rawXml, "als:fragment");
        var rootElement = fragment.Root;
        var rootLocatorStart = donorGraph.TryGetEntity(donorRootId, out var rootEntity)
            && rootEntity?.Locator is { } rootLocator
            ? rootLocator.Start
            : 0;

        var offsets = new Dictionary<int, (EntityId Donor, EntityId Merged)>();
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
                offsets[relative] = (pair.Key, pair.Value);
            }

            if (TryBasicRawId(pair.Key.LocalId, out var donorRaw)
                && TryBasicRawId(pair.Value.LocalId, out var mergedRaw)
                && !string.Equals(donorRaw, mergedRaw, StringComparison.Ordinal))
            {
                rawIdMap[donorRaw] = mergedRaw;
            }
        }

        var edits = new List<(int Start, int Length, string Replacement)>();
        Walk(rootElement, rawXml, offsets, rawIdMap, edits, issues);
        var phaseOne = PatchSupport.ApplyEdits(rawXml, edits);
        return AdjustNextNoteIds(phaseOne);
    }

    private static void Walk(
        XmlElementNode element,
        string rawXml,
        IReadOnlyDictionary<int, (EntityId Donor, EntityId Merged)> offsets,
        IReadOnlyDictionary<string, string> rawIdMap,
        List<(int Start, int Length, string Replacement)> edits,
        ICollection<string> issues)
    {
        if (offsets.TryGetValue(element.Start, out var pair))
        {
            ApplyEntityIdentity(element, rawXml, pair.Merged, edits, issues);
        }

        if (string.Equals(element.Name, "PointeeId", StringComparison.Ordinal))
        {
            var value = element.GetAttribute("Value");
            if (value is not null && rawIdMap.TryGetValue(value, out var mapped))
            {
                AddAttributeEdit(element, rawXml, "Value", mapped, edits);
            }
        }

        foreach (var child in element.ChildElements)
        {
            Walk(child, rawXml, offsets, rawIdMap, edits, issues);
        }
    }

    private static void ApplyEntityIdentity(
        XmlElementNode element,
        string rawXml,
        EntityId mergedId,
        List<(int Start, int Length, string Replacement)> edits,
        ICollection<string> issues)
    {
        switch (mergedId.Kind)
        {
            case EntityKind.Track:
            case EntityKind.Device:
            case EntityKind.Clip:
            case EntityKind.Scene:
            case EntityKind.Locator:
                if (TryBasicRawId(mergedId.LocalId, out var newId))
                {
                    AddAttributeEdit(element, rawXml, "Id", newId, edits);
                }
                else
                {
                    issues.Add($"Cannot express merged id '{mergedId}' as an ALS Id attribute.");
                }

                break;
            case EntityKind.MidiNote:
                if (mergedId.LocalId.StartsWith(NotePrefix, StringComparison.Ordinal))
                {
                    var noteId = mergedId.LocalId[(mergedId.LocalId.LastIndexOf(':') + 1)..];
                    AddAttributeEdit(element, rawXml, "NoteId", noteId, edits);
                }
                else
                {
                    issues.Add($"Cannot express merged note id '{mergedId}' as an ALS NoteId attribute.");
                }

                break;
            case EntityKind.AutomationEvent:
                {
                    var eventId = mergedId.LocalId[(mergedId.LocalId.LastIndexOf(':') + 1)..];
                    AddAttributeEdit(element, rawXml, "Id", eventId, edits);
                    break;
                }

            default:
                break;
        }
    }

    private static void AddAttributeEdit(
        XmlElementNode element,
        string rawXml,
        string attributeName,
        string value,
        List<(int Start, int Length, string Replacement)> edits)
    {
        var splice = PatchSupport.SetAttributeSplice("als:fragment", rawXml, element, attributeName, value);
        if (splice is not null)
        {
            edits.Add((splice.Start, splice.Length, splice.Replacement));
        }
    }

    private static string AdjustNextNoteIds(string text)
    {
        var document = LosslessXmlParser.Parse(text, "als:fragment");
        var edits = new List<(int Start, int Length, string Replacement)>();
        foreach (var clip in AlsXmlIndex.Descendants(document.Root))
        {
            if (clip.Name is not ("MidiClip" or "AudioClip"))
            {
                continue;
            }

            var notes = AlsXmlIndex.FirstChild(clip, "Notes");
            if (notes is null)
            {
                continue;
            }

            var maxNoteId = 0;
            foreach (var note in AlsXmlIndex.Descendants(clip))
            {
                if (string.Equals(note.Name, "MidiNoteEvent", StringComparison.Ordinal)
                    && int.TryParse(note.GetAttribute("NoteId"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var noteId)
                    && noteId >= maxNoteId)
                {
                    maxNoteId = noteId + 1;
                }
            }

            if (maxNoteId <= 0)
            {
                continue;
            }

            var nextId = AlsXmlIndex.FirstChild(notes, "NoteIdGenerator") is { } generator
                ? AlsXmlIndex.FirstChild(generator, "NextId")
                : null;
            if (nextId is null)
            {
                continue;
            }

            var current = nextId.GetAttribute("Value");
            if (int.TryParse(current, NumberStyles.Integer, CultureInfo.InvariantCulture, out var currentValue)
                && currentValue > maxNoteId)
            {
                continue;
            }

            var splice = PatchSupport.SetAttributeSplice(
                "als:fragment",
                text,
                nextId,
                "Value",
                maxNoteId.ToString(CultureInfo.InvariantCulture));
            if (splice is not null)
            {
                edits.Add((splice.Start, splice.Length, splice.Replacement));
            }
        }

        return PatchSupport.ApplyEdits(text, edits);
    }

    private static bool TryBasicRawId(string localId, out string raw)
    {
        raw = string.Empty;
        if (!localId.StartsWith("als:", StringComparison.Ordinal)
            || localId.StartsWith("als:note:", StringComparison.Ordinal)
            || localId.StartsWith("als:env:", StringComparison.Ordinal)
            || localId.StartsWith("als:evt:", StringComparison.Ordinal))
        {
            return false;
        }

        raw = localId[4..];
        return raw.Length > 0;
    }
}