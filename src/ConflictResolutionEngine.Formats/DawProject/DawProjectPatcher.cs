using System.Globalization;
using System.Text;
using ConflictResolutionEngine.Core.Abstractions;
using ConflictResolutionEngine.Core.Model;
using ConflictResolutionEngine.Formats.Patching;
using ConflictResolutionEngine.Native.Text;

namespace ConflictResolutionEngine.Formats.DawProject;

/// <summary>
/// Applies merge operations to a DAWproject archive: <c>project.xml</c> edits are lossless text
/// splices that rebuild the affected container children in merged order (with donor text remapped
/// to the allocated ids) and set field attribute values; plugin state lives in ZIP entries which
/// are replaced or added. Anything that cannot be expressed becomes an explicit patch issue.
/// </summary>
public static class DawProjectPatcher
{
    private enum Category
    {
        Track,
        Scene,
        Locator,
        Device,
        NestedTrack,
        Clip,
        Parameter,
        Event,
        Note,
    }

    private sealed record StateEntryOperation(string Path, byte[] Bytes, bool Replace);

    public static NativePatchResult Apply(ZipProjectDocument ours, NativePatchContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(ours);
        ArgumentNullException.ThrowIfNull(context);
        cancellationToken.ThrowIfCancellationRequested();
        var issues = new List<PatchIssue>();
        if (context.Operations.Count == 0)
        {
            return new NativePatchResult(ours, issues);
        }

        var zip = ours;
        var replaceOps = new Dictionary<EntityId, ReplaceNativeSubtreeOperation>();
        var addOps = new Dictionary<EntityId, AddEntityOperation>();
        var pendingNoteClips = new HashSet<EntityId>();
        foreach (var operation in context.Operations)
        {
            switch (operation)
            {
                case ReplaceNativeSubtreeOperation replace:
                    replaceOps[replace.Entity] = replace;
                    break;
                case AddEntityOperation add when !PatchSupport.IsAddAlreadyPresent(add, context.OursGraph):
                    addOps[add.Entity] = add;
                    break;
                case SetFieldOperation set when set.Field.StartsWith("note.", StringComparison.Ordinal):
                    if (FindParentClip(context, set.Entity) is { } clipId)
                    {
                        pendingNoteClips.Add(clipId);
                    }

                    break;
                default:
                    break;
            }
        }

        var stateOps = new List<StateEntryOperation>();
        var currentGraph = context.OursGraph;
        var applied = new HashSet<(EntityId Parent, Category Category)>();
        var replacedApplied = new HashSet<EntityId>();
        var guard = 0;
        while (guard++ < 10_000)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var task = FindTask(context, currentGraph, applied, replaceOps, replacedApplied, pendingNoteClips);
            if (task is null)
            {
                break;
            }

            applied.Add((task.Parent, task.Category));
            if (task.Category == Category.Note)
            {
                pendingNoteClips.Remove(task.Parent);
            }

            var splices = BuildTaskSplices(
                zip,
                ours,
                context,
                currentGraph,
                task,
                replaceOps,
                addOps,
                stateOps,
                issues);
            if (splices.Count == 0)
            {
                continue;
            }

            var previous = zip;
            zip = zip.Apply(splices);
            if (!ReferenceEquals(previous, zip))
            {
                currentGraph = DawProjectLifter.Lift(zip, new LiftOptions(false), cancellationToken);
            }

            foreach (var childId in task.Desired)
            {
                if (replaceOps.ContainsKey(childId))
                {
                    replacedApplied.Add(childId);
                }
            }
        }

        if (guard >= 10_000)
        {
            issues.Add(new PatchIssue(
                PatchIssueSeverity.Error,
                "dp.patch.structural-loop",
                "Structural patching did not converge.",
                null));
        }

        var fieldSplices = BuildFieldSplices(
            zip,
            context,
            currentGraph,
            stateOps,
            issues,
            cancellationToken);
        if (fieldSplices.Count > 0)
        {
            zip = zip.Apply(fieldSplices);
        }

        zip = ApplyStateEntries(zip, stateOps, issues);
        return ReferenceEquals(zip, ours)
            ? new NativePatchResult(ours, issues)
            : new NativePatchResult(zip, issues);
    }

    private sealed record StructuralTask(EntityId Parent, Category Category, IReadOnlyList<EntityId> Desired);

    private static StructuralTask? FindTask(
        NativePatchContext context,
        ProjectGraph currentGraph,
        HashSet<(EntityId Parent, Category Category)> applied,
        Dictionary<EntityId, ReplaceNativeSubtreeOperation> replaceOps,
        HashSet<EntityId> replacedApplied,
        HashSet<EntityId> pendingNoteClips)
    {
        var mergedGraph = context.MergedGraph;
        foreach (var parent in PreOrder(mergedGraph))
        {
            var categories = CategoriesFor(parent.Kind);
            if (categories.Count == 0)
            {
                continue;
            }

            if (!currentGraph.TryGetEntity(parent.Id, out var currentParent) || currentParent is null)
            {
                continue;
            }

            foreach (var category in categories)
            {
                if (applied.Contains((parent.Id, category)))
                {
                    continue;
                }

                var desired = FilterChildren(mergedGraph, parent.Children, parent.Kind, category);
                var current = FilterChildren(currentGraph, currentParent.Children, parent.Kind, category);
                var pendingReplace = desired.Any(id => replaceOps.ContainsKey(id) && !replacedApplied.Contains(id));
                var pendingNote = category == Category.Note && pendingNoteClips.Contains(parent.Id);
                if (SequenceEqual(current, desired) && !pendingReplace && !pendingNote)
                {
                    continue;
                }

                return new StructuralTask(parent.Id, category, desired);
            }
        }

        return null;
    }

    private static List<EntityId> FilterChildren(
        ProjectGraph graph,
        IReadOnlyList<EntityId> children,
        EntityKind parentKind,
        Category category)
    {
        var result = new List<EntityId>();
        foreach (var childId in children)
        {
            if (graph.TryGetEntity(childId, out var entity)
                && entity is not null
                && CategoryOf(entity.Kind, parentKind) == category)
            {
                result.Add(childId);
            }
        }

        return result;
    }

    private static bool SequenceEqual(List<EntityId> left, List<EntityId> right)
    {
        if (left.Count != right.Count)
        {
            return false;
        }

        for (var index = 0; index < left.Count; index++)
        {
            if (left[index] != right[index])
            {
                return false;
            }
        }

        return true;
    }

    private static IReadOnlyList<Category> CategoriesFor(EntityKind parentKind)
    {
        return parentKind switch
        {
            EntityKind.Session => [Category.Track, Category.Scene, Category.Locator],
            EntityKind.Track => [Category.Device, Category.NestedTrack, Category.Clip],
            EntityKind.Device => [Category.Parameter],
            EntityKind.DeviceParameter => [Category.Event],
            EntityKind.Clip => [Category.Note],
            _ => [],
        };
    }

    private static Category? CategoryOf(EntityKind childKind, EntityKind parentKind)
    {
        return (parentKind, childKind) switch
        {
            (EntityKind.Session, EntityKind.Track) => Category.Track,
            (EntityKind.Session, EntityKind.Scene) => Category.Scene,
            (EntityKind.Session, EntityKind.Locator) => Category.Locator,
            (EntityKind.Track, EntityKind.Device) => Category.Device,
            (EntityKind.Track, EntityKind.Track) => Category.NestedTrack,
            (EntityKind.Track, EntityKind.Clip) => Category.Clip,
            (EntityKind.Device, EntityKind.DeviceParameter) => Category.Parameter,
            (EntityKind.DeviceParameter, EntityKind.AutomationEvent) => Category.Event,
            (EntityKind.Clip, EntityKind.MidiNote) => Category.Note,
            _ => null,
        };
    }

    private static IEnumerable<ProjectEntity> PreOrder(ProjectGraph graph)
    {
        var seen = new HashSet<EntityId>();
        return Visit(graph.RootId);

        IEnumerable<ProjectEntity> Visit(EntityId id)
        {
            if (!seen.Add(id) || !graph.TryGetEntity(id, out var entity) || entity is null)
            {
                yield break;
            }

            yield return entity;
            foreach (var childId in entity.Children)
            {
                foreach (var descendant in Visit(childId))
                {
                    yield return descendant;
                }
            }
        }
    }

    private static EntityId? FindParentClip(NativePatchContext context, EntityId noteId)
    {
        foreach (var graph in new[] { context.MergedGraph, context.OursGraph, context.TheirsGraph, context.BaseGraph })
        {
            if (graph.TryGetEntity(noteId, out var note)
                && note?.Parent is { } parentId
                && graph.TryGetEntity(parentId, out var parent)
                && parent?.Kind == EntityKind.Clip)
            {
                return parentId;
            }
        }

        return null;
    }

    private static List<TextSplice> BuildTaskSplices(
        ZipProjectDocument zip,
        ZipProjectDocument ours,
        NativePatchContext context,
        ProjectGraph currentGraph,
        StructuralTask task,
        IReadOnlyDictionary<EntityId, ReplaceNativeSubtreeOperation> replaceOps,
        IReadOnlyDictionary<EntityId, AddEntityOperation> addOps,
        List<StateEntryOperation> stateOps,
        List<PatchIssue> issues)
    {
        var entry = zip.TryGetEntry(ZipProjectDocument.ProjectXmlEntryName);
        if (entry?.Xml is null)
        {
            issues.Add(new PatchIssue(
                PatchIssueSeverity.Error,
                "dp.patch.project-xml-missing",
                "project.xml is missing from the archive.",
                null));
            return [];
        }

        var xml = entry.Xml;
        var text = xml.Text;
        var indentUnit = PatchSupport.IndentUnitFromDocument(text, xml.Root);
        var newLine = PatchSupport.DetectNewLine(text);
        var parentElement = TryFindEntityElement(xml, currentGraph, task.Parent);
        if (parentElement is null)
        {
            issues.Add(new PatchIssue(
                PatchIssueSeverity.Error,
                "dp.patch.parent-missing",
                $"Parent entity '{task.Parent}' has no resolvable element.",
                task.Parent));
            return [];
        }

        if (task.Category == Category.Note)
        {
            return BuildNoteSplices(xml, context, task, parentElement, indentUnit, newLine);
        }

        if (task.Category == Category.Clip)
        {
            var laneClips = FindLaneClips(xml, currentGraph, task.Parent);
            if (laneClips is null)
            {
                if (task.Desired.Count == 0)
                {
                    return [];
                }

                var desiredClipRaw = ResolveDesiredList(
                    xml,
                    zip,
                    ours,
                    context,
                    currentGraph,
                    task.Desired,
                    replaceOps,
                    addOps,
                    stateOps,
                    issues);
                if (desiredClipRaw is null)
                {
                    return [];
                }

                return AppendNewLane(xml, currentGraph, task.Parent, desiredClipRaw, indentUnit, newLine, issues);
            }
        }

        var container = ResolveContainer(xml, task, parentElement);
        if (container is null)
        {
            if (task.Desired.Count > 0)
            {
                issues.Add(new PatchIssue(
                    PatchIssueSeverity.Error,
                    "dp.patch.container-missing",
                    $"{task.Category} container for '{task.Parent}' is missing.",
                    task.Parent));
            }

            return [];
        }

        var desiredRaw = ResolveDesiredList(
            xml,
            zip,
            ours,
            context,
            currentGraph,
            task.Desired,
            replaceOps,
            addOps,
            stateOps,
            issues);
        if (desiredRaw is null)
        {
            return [];
        }

        var currentSlots = container.ChildElements.Where(element => IsSlot(task.Category, element)).ToList();
        return PatchSupport.ReplaceXmlChildren(
            xml.StreamId,
            text,
            container,
            currentSlots,
            desiredRaw,
            indentUnit,
            newLine).ToList();
    }

    private static XmlElementNode? ResolveContainer(
        LosslessXmlDocument xml,
        StructuralTask task,
        XmlElementNode parentElement)
    {
        return task.Category switch
        {
            Category.Track => DawProjectSchema.Child(parentElement, "Structure"),
            Category.Scene => DawProjectSchema.Child(parentElement, "Scenes"),
            Category.Locator => FindMarkersContainer(xml.Root),
            Category.Device => DeviceContainer(parentElement),
            Category.NestedTrack => parentElement,
            Category.Parameter => DawProjectSchema.Child(parentElement, "Parameters"),
            Category.Event => DawProjectSchema.Child(parentElement, "Points"),
            _ => null,
        };
    }

    private static XmlElementNode? DeviceContainer(XmlElementNode trackElement)
    {
        var channel = DawProjectSchema.Child(trackElement, "Channel");
        return channel is null ? null : DawProjectSchema.Child(channel, "Devices");
    }

    private static XmlElementNode? FindMarkersContainer(XmlElementNode root)
    {
        foreach (var element in DawProjectXmlIndex.Descendants(root))
        {
            if (string.Equals(element.Name, "Markers", StringComparison.Ordinal)
                || string.Equals(element.Name, "markers", StringComparison.Ordinal))
            {
                return element;
            }
        }

        return null;
    }

    private static XmlElementNode? FindLaneClips(LosslessXmlDocument xml, ProjectGraph currentGraph, EntityId trackId)
    {
        if (!currentGraph.TryGetEntity(trackId, out var track)
            || track?.Id.LocalId is not { } localId
            || !localId.StartsWith("dp:", StringComparison.Ordinal))
        {
            return null;
        }

        var rawId = localId[3..];
        foreach (var element in DawProjectXmlIndex.Descendants(xml.Root))
        {
            if (string.Equals(element.Name, "Lanes", StringComparison.Ordinal)
                && string.Equals(element.GetAttribute("track"), rawId, StringComparison.Ordinal))
            {
                return DawProjectSchema.Child(element, "Clips");
            }
        }

        return null;
    }

    private static bool IsSlot(Category category, XmlElementNode element)
    {
        return category switch
        {
            Category.Track => string.Equals(element.Name, "Track", StringComparison.Ordinal),
            Category.Scene => string.Equals(element.Name, "Scene", StringComparison.Ordinal),
            Category.Locator => string.Equals(element.Name, "Marker", StringComparison.Ordinal),
            Category.Device => true,
            Category.NestedTrack => string.Equals(element.Name, "Track", StringComparison.Ordinal),
            Category.Clip => string.Equals(element.Name, "Clip", StringComparison.Ordinal),
            Category.Parameter => DawProjectSchema.IsParameterElement(element.Name),
            Category.Event => IsPointElement(element.Name),
            Category.Note => string.Equals(element.Name, "Note", StringComparison.Ordinal),
            _ => false,
        };
    }

    private static bool IsPointElement(string name)
    {
        return name is "RealPoint" or "BoolPoint" or "EnumPoint" or "IntegerPoint" or "TimeSignaturePoint" or "Point";
    }

    private static XmlElementNode? TryFindEntityElement(
        LosslessXmlDocument xml,
        ProjectGraph graph,
        EntityId id)
    {
        if (!graph.TryGetEntity(id, out var entity) || entity?.Locator is not { } locator)
        {
            return null;
        }

        return string.Equals(locator.StreamId, xml.StreamId, StringComparison.Ordinal)
            ? xml.TryFindByIndexPath(locator.NodePath)
            : null;
    }

    private static List<string>? ResolveDesiredList(
        LosslessXmlDocument xml,
        ZipProjectDocument zip,
        ZipProjectDocument ours,
        NativePatchContext context,
        ProjectGraph currentGraph,
        IReadOnlyList<EntityId> desired,
        IReadOnlyDictionary<EntityId, ReplaceNativeSubtreeOperation> replaceOps,
        IReadOnlyDictionary<EntityId, AddEntityOperation> addOps,
        List<StateEntryOperation> stateOps,
        List<PatchIssue> issues)
    {
        var result = new List<string>(desired.Count);
        var oursXmlText = ours.TryGetEntry(ZipProjectDocument.ProjectXmlEntryName)?.Xml?.Text;
        foreach (var childId in desired)
        {
            if (replaceOps.TryGetValue(childId, out var replace))
            {
                var donorGraph = PatchSupport.GraphForSide(context, replace.Donor);
                var donorDocument = PatchSupport.DocumentForSide(ours, context, replace.Donor);
                var raw = DonorElementRaw(donorGraph, donorDocument, childId, issues, childId);
                if (raw is null)
                {
                    return null;
                }

                CollectStateEntriesForReplace(zip, donorGraph, donorDocument, childId, stateOps, issues);
                result.Add(raw);
                continue;
            }

            if (addOps.TryGetValue(childId, out var add))
            {
                var donorGraph = PatchSupport.GraphForSide(context, add.Donor);
                var donorDocument = PatchSupport.DocumentForSide(ours, context, add.Donor);
                var snapshotRootId = add.Snapshot.Entity.Id;
                var raw = DonorElementRaw(donorGraph, donorDocument, snapshotRootId, issues, childId);
                if (raw is null)
                {
                    return null;
                }

                var map = PatchSupport.BuildSnapshotMap(add, context.MergedGraph);
                var remapped = DawProjectReferenceRemapper.RemapFragment(raw, map, donorGraph, snapshotRootId);
                CollectStateEntriesForSnapshot(zip, donorGraph, donorDocument, add.Snapshot, stateOps, issues, childId);
                result.Add(remapped);
                continue;
            }

            if (currentGraph.TryGetEntity(childId, out var current)
                && current?.Locator is { } locator
                && TrySlice(xml.Text, locator, out var currentRaw))
            {
                result.Add(currentRaw);
                continue;
            }

            if (oursXmlText is not null
                && context.OursGraph.TryGetEntity(childId, out var oursEntity)
                && oursEntity?.Locator is { } oursLocator
                && TrySlice(oursXmlText, oursLocator, out var oursRaw))
            {
                result.Add(oursRaw);
                continue;
            }

            issues.Add(new PatchIssue(
                PatchIssueSeverity.Error,
                "dp.patch.missing-element",
                $"No native element source is available for entity '{childId}'.",
                childId));
            return null;
        }

        return result;
    }

    private static bool TrySlice(string text, NativeLocator locator, out string raw)
    {
        if (locator.Start < 0 || locator.Length < 0 || locator.Start > text.Length - locator.Length)
        {
            raw = string.Empty;
            return false;
        }

        raw = text.Substring(locator.Start, locator.Length);
        return true;
    }

    private static string? DonorElementRaw(
        ProjectGraph donorGraph,
        NativeDocument? donorDocument,
        EntityId donorId,
        List<PatchIssue> issues,
        EntityId targetId)
    {
        if (donorDocument is not ZipProjectDocument donorZip
            || !donorGraph.TryGetEntity(donorId, out var entity)
            || entity?.Locator is not { } locator)
        {
            issues.Add(new PatchIssue(
                PatchIssueSeverity.Error,
                "dp.patch.donor-missing",
                $"Donor document/entity for '{donorId}' is unavailable.",
                targetId));
            return null;
        }

        var donorText = donorZip.TryGetEntry(ZipProjectDocument.ProjectXmlEntryName)?.Xml?.Text;
        if (donorText is null || !TrySlice(donorText, locator, out var raw))
        {
            issues.Add(new PatchIssue(
                PatchIssueSeverity.Error,
                "dp.patch.donor-stream",
                $"Donor project.xml text for '{donorId}' is unavailable.",
                targetId));
            return null;
        }

        return raw;
    }

    private static void CollectStateEntriesForReplace(
        ZipProjectDocument oursZip,
        ProjectGraph donorGraph,
        NativeDocument? donorDocument,
        EntityId donorEntityId,
        List<StateEntryOperation> stateOps,
        List<PatchIssue> issues)
    {
        if (!donorGraph.TryGetEntity(donorEntityId, out var donorEntity) || donorEntity is null)
        {
            return;
        }

        if (donorEntity.Kind == EntityKind.Device)
        {
            AddDonorDeviceStateEntry(oursZip, donorGraph, donorDocument, donorEntityId, replaceMode: true, stateOps, issues);
        }

        foreach (var descendant in donorGraph.Descendants(donorEntityId))
        {
            if (descendant.Kind == EntityKind.Device)
            {
                AddDonorDeviceStateEntry(oursZip, donorGraph, donorDocument, descendant.Id, replaceMode: true, stateOps, issues);
            }
        }
    }

    private static void CollectStateEntriesForSnapshot(
        ZipProjectDocument oursZip,
        ProjectGraph donorGraph,
        NativeDocument? donorDocument,
        EntitySnapshot snapshot,
        List<StateEntryOperation> stateOps,
        List<PatchIssue> issues,
        EntityId targetId)
    {
        _ = targetId;
        if (snapshot.Entity.Kind == EntityKind.Device)
        {
            AddDonorDeviceStateEntry(oursZip, donorGraph, donorDocument, snapshot.Entity.Id, replaceMode: false, stateOps, issues);
        }

        foreach (var child in snapshot.Children)
        {
            CollectStateEntriesForSnapshot(oursZip, donorGraph, donorDocument, child, stateOps, issues, targetId);
        }
    }

    private static void AddDonorDeviceStateEntry(
        ZipProjectDocument oursZip,
        ProjectGraph donorGraph,
        NativeDocument? donorDocument,
        EntityId donorDeviceId,
        bool replaceMode,
        List<StateEntryOperation> stateOps,
        List<PatchIssue> issues)
    {
        if (donorDocument is not ZipProjectDocument donorZip
            || !donorGraph.TryGetEntity(donorDeviceId, out var device)
            || device is null
            || !device.Fields.TryGetValue("plugin.statePath", out var pathValue)
            || pathValue is not TextFieldValue { Value: var path }
            || string.IsNullOrEmpty(path))
        {
            return;
        }

        var donorEntry = donorZip.TryGetEntry(path);
        if (donorEntry is null)
        {
            return;
        }

        var bytes = EntryBytes(donorEntry);
        var oursEntry = oursZip.TryGetEntry(path);
        if (oursEntry is not null)
        {
            var oursBytes = EntryBytes(oursEntry);
            if (oursBytes.AsSpan().SequenceEqual(bytes))
            {
                return;
            }

            if (!replaceMode)
            {
                issues.Add(new PatchIssue(
                    PatchIssueSeverity.Error,
                    "dp.patch.state-entry-conflict",
                    $"State entry '{path}' already exists with different content.",
                    donorDeviceId));
                return;
            }

            AddStateOperation(stateOps, path, bytes, replace: true);
            return;
        }

        AddStateOperation(stateOps, path, bytes, replace: false);
    }

    private static byte[] EntryBytes(ZipEntryDocument entry)
    {
        return entry.IsText
            ? Encoding.UTF8.GetBytes(entry.Text ?? string.Empty)
            : entry.Bytes ?? [];
    }

    private static void AddStateOperation(List<StateEntryOperation> stateOps, string path, byte[] bytes, bool replace)
    {
        for (var index = 0; index < stateOps.Count; index++)
        {
            if (!string.Equals(stateOps[index].Path, path, StringComparison.Ordinal))
            {
                continue;
            }

            if (stateOps[index].Bytes.AsSpan().SequenceEqual(bytes))
            {
                return;
            }

            stateOps[index] = new StateEntryOperation(path, bytes, stateOps[index].Replace || replace);
            return;
        }

        stateOps.Add(new StateEntryOperation(path, bytes, replace));
    }

    private static List<TextSplice> AppendNewLane(
        LosslessXmlDocument xml,
        ProjectGraph currentGraph,
        EntityId trackId,
        List<string> desiredClipRaw,
        string indentUnit,
        string newLine,
        List<PatchIssue> issues)
    {
        if (!currentGraph.TryGetEntity(trackId, out var track)
            || track?.Id.LocalId is not { } localId
            || !localId.StartsWith("dp:", StringComparison.Ordinal))
        {
            issues.Add(new PatchIssue(
                PatchIssueSeverity.Error,
                "dp.patch.track-id",
                $"Track '{trackId}' has no DAWproject id.",
                trackId));
            return [];
        }

        var arrangement = DawProjectSchema.Child(xml.Root, "Arrangement");
        if (arrangement is null)
        {
            issues.Add(new PatchIssue(
                PatchIssueSeverity.Error,
                "dp.patch.container-missing",
                "Arrangement element is missing.",
                trackId));
            return [];
        }

        var rawId = localId[3..];
        var lane = "<Lanes id=\"lanes-"
            + XmlTextWriter.EscapeAttribute(rawId)
            + "\" track=\""
            + XmlTextWriter.EscapeAttribute(rawId)
            + "\"><Clips id=\"clips-"
            + XmlTextWriter.EscapeAttribute(rawId)
            + "\">"
            + string.Concat(desiredClipRaw)
            + "</Clips></Lanes>";
        return PatchSupport.AppendXmlChildren(xml.StreamId, xml.Text, arrangement, [lane], indentUnit, newLine)
            .ToList();
    }

    private static List<TextSplice> BuildNoteSplices(
        LosslessXmlDocument xml,
        NativePatchContext context,
        StructuralTask task,
        XmlElementNode clipElement,
        string indentUnit,
        string newLine)
    {
        var notesRaw = new List<string>();
        if (context.MergedGraph.TryGetEntity(task.Parent, out var clip) && clip is not null)
        {
            foreach (var childId in clip.Children)
            {
                if (!context.MergedGraph.TryGetEntity(childId, out var note)
                    || note is null
                    || note.Kind != EntityKind.MidiNote)
                {
                    continue;
                }

                notesRaw.Add(BuildNoteElement(note));
            }
        }

        var text = xml.Text;
        var notesElement = DawProjectSchema.Child(clipElement, "Notes");
        if (notesElement is null)
        {
            if (notesRaw.Count == 0)
            {
                return [];
            }

            var wrapper = "<Notes>" + string.Concat(notesRaw) + "</Notes>";
            return PatchSupport.AppendXmlChildren(xml.StreamId, text, clipElement, [wrapper], indentUnit, newLine)
                .ToList();
        }

        var slots = notesElement.ChildElements
            .Where(element => string.Equals(element.Name, "Note", StringComparison.Ordinal))
            .ToList();
        return PatchSupport.ReplaceXmlChildren(
            xml.StreamId,
            text,
            notesElement,
            slots,
            notesRaw,
            indentUnit,
            newLine).ToList();
    }

    private static string BuildNoteElement(ProjectEntity note)
    {
        var builder = new StringBuilder("<Note");
        AppendNoteAttribute(builder, note, "note.time", "time");
        AppendNoteAttribute(builder, note, "note.duration", "duration");
        AppendNoteAttribute(builder, note, "note.channel", "channel");
        AppendNoteAttribute(builder, note, "note.key", "key");
        AppendNoteAttribute(builder, note, "note.vel", "vel");
        AppendNoteAttribute(builder, note, "note.rel", "rel");
        builder.Append("/>");
        return builder.ToString();
    }

    private static void AppendNoteAttribute(StringBuilder builder, ProjectEntity note, string field, string attribute)
    {
        if (!note.Fields.TryGetValue(field, out var value))
        {
            return;
        }

        builder.Append(' ')
            .Append(attribute)
            .Append("=\"")
            .Append(XmlTextWriter.EscapeAttribute(PatchSupport.FormatValue(value)))
            .Append('"');
    }

    private static List<TextSplice> BuildFieldSplices(
        ZipProjectDocument zip,
        NativePatchContext context,
        ProjectGraph currentGraph,
        List<StateEntryOperation> stateOps,
        List<PatchIssue> issues,
        CancellationToken cancellationToken)
    {
        var splices = new List<TextSplice>();
        var entry = zip.TryGetEntry(ZipProjectDocument.ProjectXmlEntryName);
        if (entry?.Xml is null)
        {
            return splices;
        }

        var xml = entry.Xml;
        foreach (var operation in context.Operations)
        {
            cancellationToken.ThrowIfCancellationRequested();
            switch (operation)
            {
                case SetPluginStateOperation pluginState:
                    {
                        var bytes = BytesForAssignmentDp(pluginState.Assignment, pluginState.Device, context, zip);
                        AddPluginStateEntry(zip, context, pluginState.Device, bytes, stateOps, issues);
                        break;
                    }

                case SetFieldOperation set when string.Equals(set.Field, "plugin.state", StringComparison.Ordinal)
                    || set.Value is BlobFieldValue { MediaType: "plugin-state" }:
                    {
                        var bytes = BytesForBlobOperationDp(set, context, zip);
                        AddPluginStateEntry(zip, context, set.Entity, bytes, stateOps, issues);
                        break;
                    }

                case SetFieldOperation set:
                    {
                        if (set.Field.StartsWith("note.", StringComparison.Ordinal)
                            && currentGraph.TryGetEntity(set.Entity, out var entity)
                            && entity?.Kind == EntityKind.MidiNote)
                        {
                            break;
                        }

                        AddFieldSpliceDp(xml, context, currentGraph, set, splices, issues);
                        break;
                    }

                default:
                    break;
            }
        }

        return splices;
    }

    private static void AddPluginStateEntry(
        ZipProjectDocument zip,
        NativePatchContext context,
        EntityId device,
        byte[]? bytes,
        List<StateEntryOperation> stateOps,
        List<PatchIssue> issues)
    {
        if (bytes is null)
        {
            issues.Add(new PatchIssue(
                PatchIssueSeverity.Error,
                "dp.patch.plugin-state",
                $"No plugin-state bytes are available for device '{device}'.",
                device));
            return;
        }

        var path = ResolveStatePath(context, device);
        if (string.IsNullOrEmpty(path))
        {
            issues.Add(new PatchIssue(
                PatchIssueSeverity.Error,
                "dp.patch.state-path",
                $"Device '{device}' has no plugin state path.",
                device));
            return;
        }

        var exists = zip.TryGetEntry(path) is not null;
        AddStateOperation(stateOps, path, bytes, replace: exists);
    }

    private static string? ResolveStatePath(NativePatchContext context, EntityId device)
    {
        foreach (var graph in new[] { context.MergedGraph, context.OursGraph })
        {
            if (graph.TryGetEntity(device, out var entity)
                && entity?.Fields.TryGetValue("plugin.statePath", out var value) == true
                && value is TextFieldValue text
                && !string.IsNullOrEmpty(text.Value))
            {
                return text.Value;
            }
        }

        return null;
    }

    private static byte[]? BytesForBlobOperationDp(
        SetFieldOperation operation,
        NativePatchContext context,
        ZipProjectDocument oursZip)
    {
        if (operation.Value is not BlobFieldValue blob)
        {
            return null;
        }

        var bytes = PatchSupport.ResolveBlobBytes(blob);
        if (bytes is not null)
        {
            return bytes;
        }

        foreach (var (graph, document) in new (ProjectGraph Graph, NativeDocument? Document)[]
        {
            (context.OursGraph, oursZip),
            (context.TheirsGraph, context.TheirsDocument),
            (context.BaseGraph, context.BaseDocument),
        })
        {
            var candidate = EntryBytesForHash(graph, document, operation.Entity, blob.Hash);
            if (candidate is not null)
            {
                return candidate;
            }
        }

        return null;
    }

    private static byte[]? BytesForAssignmentDp(
        PluginStateAssignment assignment,
        EntityId device,
        NativePatchContext context,
        ZipProjectDocument oursZip)
    {
        return assignment switch
        {
            MergedPluginStateAssignment merged => merged.Bytes,
            TakeSidePluginStateAssignment take => SideStateBytes(context, oursZip, take.Side, device),
            _ => null,
        };
    }

    private static byte[]? SideStateBytes(
        NativePatchContext context,
        ZipProjectDocument oursZip,
        DonorSide side,
        EntityId device)
    {
        var graph = PatchSupport.GraphForSide(context, side);
        var document = side == DonorSide.Ours ? oursZip : PatchSupport.DocumentForSide(oursZip, context, side);
        if (!graph.TryGetEntity(device, out var entity)
            || entity is null
            || !entity.Fields.TryGetValue("plugin.statePath", out var pathValue)
            || pathValue is not TextFieldValue text
            || string.IsNullOrEmpty(text.Value)
            || document is not ZipProjectDocument zip)
        {
            return null;
        }

        var entry = zip.TryGetEntry(text.Value);
        return entry is null ? null : EntryBytes(entry);
    }

    private static byte[]? EntryBytesForHash(
        ProjectGraph graph,
        NativeDocument? document,
        EntityId device,
        ContentHash hash)
    {
        if (document is not ZipProjectDocument zip
            || !graph.TryGetEntity(device, out var entity)
            || entity is null
            || !entity.Fields.TryGetValue("plugin.state", out var blobValue)
            || blobValue is not BlobFieldValue blob
            || blob.Hash != hash
            || !entity.Fields.TryGetValue("plugin.statePath", out var pathValue)
            || pathValue is not TextFieldValue text
            || string.IsNullOrEmpty(text.Value))
        {
            return null;
        }

        var entry = zip.TryGetEntry(text.Value);
        return entry is null ? null : EntryBytes(entry);
    }

    private static ZipProjectDocument ApplyStateEntries(
        ZipProjectDocument zip,
        List<StateEntryOperation> stateOps,
        List<PatchIssue> issues)
    {
        foreach (var operation in stateOps)
        {
            var existing = zip.TryGetEntry(operation.Path);
            if (existing is not null)
            {
                var currentBytes = EntryBytes(existing);
                if (currentBytes.AsSpan().SequenceEqual(operation.Bytes))
                {
                    continue;
                }

                zip = zip.ReplaceEntryBytes(operation.Path, operation.Bytes);
                continue;
            }

            if (operation.Replace)
            {
                issues.Add(new PatchIssue(
                    PatchIssueSeverity.Error,
                    "dp.patch.state-entry-missing",
                    $"State entry '{operation.Path}' is missing from the archive.",
                    null));
                continue;
            }

            zip = zip.AddEntry(operation.Path, operation.Bytes);
        }

        return zip;
    }

    private static void AddFieldSpliceDp(
        LosslessXmlDocument xml,
        NativePatchContext context,
        ProjectGraph currentGraph,
        SetFieldOperation operation,
        List<TextSplice> splices,
        List<PatchIssue> issues)
    {
        _ = context;
        if (!currentGraph.TryGetEntity(operation.Entity, out var entity) || entity is null)
        {
            issues.Add(new PatchIssue(
                PatchIssueSeverity.Error,
                "dp.patch.entity-missing",
                $"Entity '{operation.Entity}' is not present in the document.",
                operation.Entity));
            return;
        }

        var element = TryFindEntityElement(xml, currentGraph, operation.Entity);
        if (element is null)
        {
            issues.Add(new PatchIssue(
                PatchIssueSeverity.Error,
                "dp.patch.locator-missing",
                $"Entity '{operation.Entity}' has no resolvable element.",
                operation.Entity));
            return;
        }

        var value = PatchSupport.FormatValue(operation.Value);
        var handled = entity.Kind switch
        {
            EntityKind.Session => ApplySessionField(xml, element, operation.Field, value, splices),
            EntityKind.Track => ApplyTrackField(xml, element, operation.Field, value, splices),
            EntityKind.Device => ApplyDeviceField(xml, element, operation.Field, value, splices),
            EntityKind.DeviceParameter => ApplyParameterField(xml, element, operation.Field, value, splices),
            EntityKind.AutomationEvent => ApplyEventField(xml, element, operation.Field, value, splices),
            EntityKind.Clip => ApplyClipField(xml, element, operation.Field, value, splices),
            EntityKind.Scene => ApplySceneField(xml, element, operation.Field, value, splices),
            EntityKind.Locator => ApplyMarkerField(xml, element, operation.Field, value, splices),
            EntityKind.MidiNote => true,
            _ => false,
        };
        if (handled)
        {
            return;
        }

        if (IsDerivedField(entity.Kind, operation.Field))
        {
            var unchanged = entity.Fields.TryGetValue(operation.Field, out var currentValue)
                && string.Equals(PatchSupport.FormatValue(currentValue), value, StringComparison.Ordinal);
            if (!unchanged)
            {
                issues.Add(new PatchIssue(
                    PatchIssueSeverity.Error,
                    "dp.patch.derived-field",
                    $"Field '{operation.Field}' on {entity.Kind} is derived and cannot be patched.",
                    operation.Entity));
            }

            return;
        }

        issues.Add(new PatchIssue(
            PatchIssueSeverity.Error,
            "dp.patch.unknown-field",
            $"Field '{operation.Field}' on {entity.Kind} has no native mapping.",
            operation.Entity));
    }

    private static bool IsDerivedField(EntityKind kind, string field)
    {
        return (kind, field) switch
        {
            (EntityKind.Device, "device.kind") => true,
            (EntityKind.Device, "plugin.format") => true,
            (EntityKind.Clip, "clip.contentType") => true,
            (EntityKind.Clip, "warp.count") => true,
            _ => false,
        };
    }

    private static bool ApplySessionField(
        LosslessXmlDocument xml,
        XmlElementNode root,
        string field,
        string value,
        List<TextSplice> splices)
    {
        var transport = DawProjectSchema.Child(root, "Transport");
        switch (field)
        {
            case "version":
                return SetAttr(xml, root, "version", value, splices);
            case "applicationName":
                return SetAttr(xml, DawProjectSchema.Child(root, "Application"), "name", value, splices);
            case "applicationVersion":
                return SetAttr(xml, DawProjectSchema.Child(root, "Application"), "version", value, splices);
            case "tempo":
                return SetAttr(xml, DawProjectSchema.Child(transport, "Tempo"), "value", value, splices);
            case "timeSignatureUnit":
                return SetAttr(xml, DawProjectSchema.Child(transport, "TimeSignature"), "timeSignatureUnit", value, splices);
            case "timeSignature":
                {
                    var signature = DawProjectSchema.Child(transport, "TimeSignature");
                    var parts = value.Split('/');
                    if (signature is null || parts.Length != 2)
                    {
                        return false;
                    }

                    SetAttr(xml, signature, "numerator", parts[0], splices);
                    SetAttr(xml, signature, "denominator", parts[1], splices);
                    return true;
                }

            default:
                return false;
        }
    }

    private static bool ApplyTrackField(
        LosslessXmlDocument xml,
        XmlElementNode track,
        string field,
        string value,
        List<TextSplice> splices)
    {
        var channel = DawProjectSchema.Child(track, "Channel");
        switch (field)
        {
            case "name":
                return SetAttr(xml, track, "name", value, splices);
            case "contentType":
                return SetAttr(xml, track, "contentType", value, splices);
            case "loaded":
                return SetAttr(xml, track, "loaded", value, splices);
            case "color":
                return SetAttr(xml, track, "color", value, splices);
            case "role":
                return SetAttr(xml, channel, "role", value, splices);
            case "mixer.volume":
                return SetAttr(xml, DawProjectSchema.Child(channel, "Volume"), "value", value, splices);
            case "mixer.pan":
                return SetAttr(xml, DawProjectSchema.Child(channel, "Pan"), "value", value, splices);
            case "mixer.mute":
                return SetAttr(xml, DawProjectSchema.Child(channel, "Mute"), "value", value, splices);
            case "mixer.solo":
                {
                    var solo = DawProjectSchema.Child(channel, "Solo");
                    return solo is not null
                        ? SetAttr(xml, solo, "value", value, splices)
                        : SetAttr(xml, channel, "solo", value, splices);
                }

            default:
                return false;
        }
    }

    private static bool ApplyDeviceField(
        LosslessXmlDocument xml,
        XmlElementNode device,
        string field,
        string value,
        List<TextSplice> splices)
    {
        switch (field)
        {
            case "device.name":
                {
                    var attribute = device.FindAttribute("deviceName") is not null ? "deviceName" : "name";
                    if (device.FindAttribute(attribute) is null && device.FindAttribute("deviceName") is null)
                    {
                        attribute = "deviceName";
                    }

                    return SetAttr(xml, device, attribute, value, splices);
                }

            case "device.role":
                return SetAttr(xml, device, "deviceRole", value, splices);
            case "color":
                return SetAttr(xml, device, "color", value, splices);
            case "plugin.version":
                return SetAttr(xml, device, "pluginVersion", value, splices);
            case "plugin.statePath":
                return SetAttr(xml, DawProjectSchema.Child(device, "State"), "path", value, splices);
            case "plugin.state":
                return true;
            default:
                return false;
        }
    }

    private static bool ApplyParameterField(
        LosslessXmlDocument xml,
        XmlElementNode parameter,
        string field,
        string value,
        List<TextSplice> splices)
    {
        switch (field)
        {
            case "value":
                return SetAttr(xml, parameter, "value", value, splices);
            case "unit":
                return SetAttr(xml, parameter, "unit", value, splices);
            case "min":
                return SetAttr(xml, parameter, "min", value, splices);
            case "max":
                return SetAttr(xml, parameter, "max", value, splices);
            case "name":
                return SetAttr(xml, parameter, "name", value, splices);
            case "enumValues":
                {
                    var attribute = parameter.FindAttribute("labels") is not null ? "labels" : "count";
                    return SetAttr(xml, parameter, attribute, value, splices);
                }

            default:
                return false;
        }
    }

    private static bool ApplyEventField(
        LosslessXmlDocument xml,
        XmlElementNode point,
        string field,
        string value,
        List<TextSplice> splices)
    {
        return field switch
        {
            "time" => SetAttr(xml, point, "time", value, splices),
            "value" => SetAttr(xml, point, "value", value, splices),
            "interpolation" => SetAttr(xml, point, "interpolation", value, splices),
            _ => false,
        };
    }

    private static bool ApplyClipField(
        LosslessXmlDocument xml,
        XmlElementNode clip,
        string field,
        string value,
        List<TextSplice> splices)
    {
        if (field.StartsWith("warp[", StringComparison.Ordinal))
        {
            return ApplyWarpField(xml, clip, field, value, splices);
        }

        switch (field)
        {
            case "clip.time":
                return SetAttr(xml, clip, "time", value, splices);
            case "clip.duration":
                return SetAttr(xml, clip, "duration", value, splices);
            case "clip.playStart":
                return SetAttr(xml, clip, "playStart", value, splices);
            case "clip.loopStart":
                return SetAttr(xml, clip, "loopStart", value, splices);
            case "clip.loopEnd":
                return SetAttr(xml, clip, "loopEnd", value, splices);
            case "clip.name":
                return SetAttr(xml, clip, "name", value, splices);
            case "clip.fadeInTime":
                return SetAttr(xml, clip, "fadeInTime", value, splices);
            case "clip.fadeOutTime":
                return SetAttr(xml, clip, "fadeOutTime", value, splices);
            case "color":
                return SetAttr(xml, clip, "color", value, splices);
            case "audio.algorithm":
                return SetAttr(xml, DawProjectSchema.ClipAudioElement(clip), "algorithm", value, splices, optional: true);
            case "audio.channels":
                return SetAttr(xml, DawProjectSchema.ClipAudioElement(clip), "channels", value, splices);
            case "audio.duration":
                return SetAttr(xml, DawProjectSchema.ClipAudioElement(clip), "duration", value, splices);
            case "audio.sampleRate":
                return SetAttr(xml, DawProjectSchema.ClipAudioElement(clip), "sampleRate", value, splices);
            case "audio.filePath":
                return SetAttr(
                    xml,
                    DawProjectSchema.Child(DawProjectSchema.ClipAudioElement(clip), "File"),
                    "path",
                    value,
                    splices);
            default:
                return false;
        }
    }

    private static bool ApplyWarpField(
        LosslessXmlDocument xml,
        XmlElementNode clip,
        string field,
        string value,
        List<TextSplice> splices)
    {
        var openBracket = field.IndexOf('[', StringComparison.Ordinal);
        var closeBracket = field.IndexOf(']', StringComparison.Ordinal);
        if (openBracket <= 0
            || closeBracket <= openBracket + 1
            || !int.TryParse(
                field[(openBracket + 1)..closeBracket],
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out var index))
        {
            return false;
        }

        var warps = DawProjectSchema.Child(clip, "Warps");
        if (warps is null)
        {
            return false;
        }

        var warpElements = warps.ChildElements
            .Where(element => string.Equals(element.Name, "Warp", StringComparison.Ordinal))
            .ToList();
        if (index < 0 || index >= warpElements.Count)
        {
            return false;
        }

        if (field.EndsWith(".time", StringComparison.Ordinal))
        {
            return SetAttr(xml, warpElements[index], "time", value, splices);
        }

        if (field.EndsWith(".contentTime", StringComparison.Ordinal))
        {
            return SetAttr(xml, warpElements[index], "contentTime", value, splices);
        }

        return false;
    }

    private static bool ApplySceneField(
        LosslessXmlDocument xml,
        XmlElementNode scene,
        string field,
        string value,
        List<TextSplice> splices)
    {
        return field switch
        {
            "name" => SetAttr(xml, scene, "name", value, splices),
            "color" => SetAttr(xml, scene, "color", value, splices),
            _ => false,
        };
    }

    private static bool ApplyMarkerField(
        LosslessXmlDocument xml,
        XmlElementNode marker,
        string field,
        string value,
        List<TextSplice> splices)
    {
        return field switch
        {
            "marker.name" => SetAttr(xml, marker, "name", value, splices),
            "marker.time" => SetAttr(xml, marker, "time", value, splices),
            _ => false,
        };
    }

    private static bool SetAttr(
        LosslessXmlDocument xml,
        XmlElementNode? element,
        string attributeName,
        string value,
        List<TextSplice> splices,
        bool optional = false)
    {
        if (element is null)
        {
            return optional;
        }

        if (optional && element.FindAttribute(attributeName) is null)
        {
            return true;
        }

        var splice = PatchSupport.SetAttributeSplice(xml.StreamId, xml.Text, element, attributeName, value);
        if (splice is not null)
        {
            AddUnique(splices, splice);
        }

        return true;
    }

    private static void AddUnique(List<TextSplice> splices, TextSplice splice)
    {
        foreach (var existing in splices)
        {
            if (existing.Start == splice.Start && existing.Length == splice.Length && existing.End == splice.End)
            {
                return;
            }
        }

        splices.Add(splice);
    }
}