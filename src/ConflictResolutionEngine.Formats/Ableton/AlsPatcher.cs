using System.Globalization;
using ConflictResolutionEngine.Core.Abstractions;
using ConflictResolutionEngine.Core.Model;
using ConflictResolutionEngine.Formats.Patching;
using ConflictResolutionEngine.Native.Codecs;
using ConflictResolutionEngine.Native.Text;

namespace ConflictResolutionEngine.Formats.Ableton;

/// <summary>
/// Applies merge operations to an ALS document as lossless XML <see cref="TextSplice"/> edits.
/// Structural changes rebuild the affected container element's children in merged order (using
/// donor subtree text with rewritten ids for imports and donor/base text for wholesale replacements);
/// field/plugin-state changes become attribute or element-value splices. No operation is silently
/// dropped: anything that cannot be expressed is reported as a <see cref="PatchIssue"/>.
/// </summary>
public static class AlsPatcher
{
    private enum Category
    {
        Track,
        Scene,
        Locator,
        Envelope,
        Device,
        Clip,
        Note,
        Event,
    }

    public static NativePatchResult Apply(AlsDocument ours, NativePatchContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(ours);
        ArgumentNullException.ThrowIfNull(context);
        cancellationToken.ThrowIfCancellationRequested();
        var issues = new List<PatchIssue>();
        if (context.Operations.Count == 0)
        {
            return new NativePatchResult(ours, issues);
        }

        var xml = ours.Xml;
        var originalText = xml.Text;
        var replaceOps = new Dictionary<EntityId, ReplaceNativeSubtreeOperation>();
        var addOps = new Dictionary<EntityId, AddEntityOperation>();
        var pitchChangedClips = new HashSet<EntityId>();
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
                case SetFieldOperation set when string.Equals(set.Field, "note.pitch", StringComparison.Ordinal):
                    if (FindParentClip(context, set.Entity) is { } clipId)
                    {
                        pitchChangedClips.Add(clipId);
                    }

                    break;
                default:
                    break;
            }
        }

        var currentGraph = context.OursGraph;
        var applied = new HashSet<(EntityId Parent, Category Category)>();
        var replacedApplied = new HashSet<EntityId>();
        var guard = 0;
        while (guard++ < 10_000)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var task = FindTask(context, currentGraph, applied, replaceOps, replacedApplied, pitchChangedClips);
            if (task is null)
            {
                break;
            }

            applied.Add((task.Parent, task.Category));
            if (task.Category == Category.Note)
            {
                pitchChangedClips.Remove(task.Parent);
            }

            var splices = BuildTaskSplices(
                xml,
                ours,
                context,
                currentGraph,
                task,
                replaceOps,
                addOps,
                issues);
            if (splices.Count == 0)
            {
                continue;
            }

            var previous = xml;
            xml = xml.Apply(splices);
            if (!ReferenceEquals(previous, xml))
            {
                currentGraph = AlsLifter.Lift(xml, new LiftOptions(false), cancellationToken);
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
                "als.patch.structural-loop",
                "Structural patching did not converge.",
                null));
        }

        var fieldSplices = BuildFieldSplices(
            xml,
            ours,
            context,
            currentGraph,
            issues,
            cancellationToken);
        if (fieldSplices.Count > 0)
        {
            xml = xml.Apply(fieldSplices);
        }

        return ReferenceEquals(xml, ours.Xml)
            ? new NativePatchResult(ours, issues)
            : new NativePatchResult(new AlsDocument(xml, ours.Header), issues);
    }

    private sealed record StructuralTask(EntityId Parent, Category Category, IReadOnlyList<EntityId> Desired);

    private static StructuralTask? FindTask(
        NativePatchContext context,
        ProjectGraph currentGraph,
        HashSet<(EntityId Parent, Category Category)> applied,
        Dictionary<EntityId, ReplaceNativeSubtreeOperation> replaceOps,
        HashSet<EntityId> replacedApplied,
        HashSet<EntityId> pitchChangedClips)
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
                var pendingPitch = category == Category.Note && pitchChangedClips.Contains(parent.Id);
                if (SequenceEqual(current, desired) && !pendingReplace && !pendingPitch)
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
            EntityKind.Track => [Category.Envelope, Category.Device, Category.Clip],
            EntityKind.Clip => [Category.Note],
            EntityKind.AutomationEnvelope => [Category.Event],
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
            (EntityKind.Track, EntityKind.AutomationEnvelope) => Category.Envelope,
            (EntityKind.Track, EntityKind.Device) => Category.Device,
            (EntityKind.Track, EntityKind.Clip) => Category.Clip,
            (EntityKind.Clip, EntityKind.MidiNote) => Category.Note,
            (EntityKind.AutomationEnvelope, EntityKind.AutomationEvent) => Category.Event,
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
        LosslessXmlDocument xml,
        AlsDocument ours,
        NativePatchContext context,
        ProjectGraph currentGraph,
        StructuralTask task,
        IReadOnlyDictionary<EntityId, ReplaceNativeSubtreeOperation> replaceOps,
        IReadOnlyDictionary<EntityId, AddEntityOperation> addOps,
        List<PatchIssue> issues)
    {
        var text = xml.Text;
        var streamId = xml.StreamId;
        var indentUnit = PatchSupport.IndentUnitFromDocument(text, xml.Root);
        var newLine = PatchSupport.DetectNewLine(text);
        var parentElement = TryFindEntityElement(xml, currentGraph, task.Parent);
        if (parentElement is null)
        {
            issues.Add(new PatchIssue(
                PatchIssueSeverity.Error,
                "als.patch.parent-missing",
                $"Parent entity '{task.Parent}' has no resolvable element.",
                task.Parent));
            return [];
        }

        if (task.Category == Category.Note)
        {
            return BuildNoteTaskSplices(xml, context, task, parentElement, indentUnit, newLine, issues);
        }

        var container = ResolveContainer(parentElement, task.Category);
        if (container is null)
        {
            if (task.Desired.Count > 0)
            {
                issues.Add(new PatchIssue(
                    PatchIssueSeverity.Error,
                    "als.patch.container-missing",
                    $"{task.Category} container for '{task.Parent}' is missing.",
                    task.Parent));
            }

            return [];
        }

        var desiredRaw = new List<string>(task.Desired.Count);
        foreach (var childId in task.Desired)
        {
            var raw = ResolveDesiredRaw(xml, text, ours, context, currentGraph, childId, replaceOps, addOps, issues);
            if (raw is null)
            {
                return [];
            }

            desiredRaw.Add(raw);
        }

        var currentSlots = container.ChildElements.Where(element => IsSlot(task.Category, element)).ToList();
        return PatchSupport.ReplaceXmlChildren(streamId, text, container, currentSlots, desiredRaw, indentUnit, newLine)
            .ToList();
    }

    private static List<TextSplice> BuildNoteTaskSplices(
        LosslessXmlDocument xml,
        NativePatchContext context,
        StructuralTask task,
        XmlElementNode clipElement,
        string indentUnit,
        string newLine,
        List<PatchIssue> issues)
    {
        var text = xml.Text;
        var streamId = xml.StreamId;
        var rebuilt = AlsMidiNoteRelocator.Rebuild(context.MergedGraph, task.Parent);
        foreach (var message in rebuilt.Issues)
        {
            issues.Add(new PatchIssue(PatchIssueSeverity.Error, "als.patch.note", message, task.Parent));
        }

        var notes = AlsXmlIndex.FirstChild(clipElement, "Notes");
        if (notes is null)
        {
            var nextIdText = rebuilt.NextNoteId.ToString(CultureInfo.InvariantCulture);
            var rawNotes = "<Notes><KeyTracks>"
                + string.Join(string.Empty, rebuilt.KeyTracks)
                + "</KeyTracks><NoteIdGenerator><NextId Value=\""
                + nextIdText
                + "\"/></NoteIdGenerator></Notes>";
            return PatchSupport.AppendXmlChildren(streamId, text, clipElement, [rawNotes], indentUnit, newLine).ToList();
        }

        var keyTracks = AlsXmlIndex.FirstChild(notes, "KeyTracks");
        if (keyTracks is null)
        {
            issues.Add(new PatchIssue(
                PatchIssueSeverity.Error,
                "als.patch.notes-missing",
                $"Clip '{task.Parent}' has a Notes element without KeyTracks.",
                task.Parent));
            return [];
        }

        var currentSlots = keyTracks.ChildElements
            .Where(element => string.Equals(element.Name, "KeyTrack", StringComparison.Ordinal))
            .ToList();
        var splices = PatchSupport.ReplaceXmlChildren(
            streamId,
            text,
            keyTracks,
            currentSlots,
            rebuilt.KeyTracks,
            indentUnit,
            newLine).ToList();
        var nextId = AlsXmlIndex.FirstChild(notes, "NoteIdGenerator") is { } generator
            ? AlsXmlIndex.FirstChild(generator, "NextId")
            : null;
        if (nextId is not null)
        {
            var current = nextId.GetAttribute("Value");
            var needsRaise = !int.TryParse(current, NumberStyles.Integer, CultureInfo.InvariantCulture, out var currentValue)
                || currentValue < rebuilt.NextNoteId;
            if (needsRaise)
            {
                var splice = PatchSupport.SetAttributeSplice(
                    streamId,
                    text,
                    nextId,
                    "Value",
                    rebuilt.NextNoteId.ToString(CultureInfo.InvariantCulture));
                if (splice is not null)
                {
                    splices.Add(splice);
                }
            }
        }

        return splices;
    }

    private static string? ResolveDesiredRaw(
        LosslessXmlDocument xml,
        string text,
        AlsDocument ours,
        NativePatchContext context,
        ProjectGraph currentGraph,
        EntityId id,
        IReadOnlyDictionary<EntityId, ReplaceNativeSubtreeOperation> replaceOps,
        IReadOnlyDictionary<EntityId, AddEntityOperation> addOps,
        List<PatchIssue> issues)
    {
        if (replaceOps.TryGetValue(id, out var replace))
        {
            var donorGraph = PatchSupport.GraphForSide(context, replace.Donor);
            var donorDocument = PatchSupport.DocumentForSide(ours, context, replace.Donor);
            return DonorElementRaw(donorGraph, donorDocument, id, issues, id);
        }

        if (addOps.TryGetValue(id, out var add))
        {
            var donorGraph = PatchSupport.GraphForSide(context, add.Donor);
            var donorDocument = PatchSupport.DocumentForSide(ours, context, add.Donor);
            var snapshotRootId = add.Snapshot.Entity.Id;
            var raw = DonorElementRaw(donorGraph, donorDocument, snapshotRootId, issues, id);
            if (raw is null)
            {
                return null;
            }

            var map = PatchSupport.BuildSnapshotMap(add, context.MergedGraph);
            var remapIssues = new List<string>();
            var remapped = AlsReferenceRemapper.RemapFragment(raw, map, donorGraph, snapshotRootId, remapIssues);
            foreach (var message in remapIssues)
            {
                issues.Add(new PatchIssue(PatchIssueSeverity.Error, "als.patch.remap", message, id));
            }

            return remapped;
        }

        if (currentGraph.TryGetEntity(id, out var current) && current?.Locator is { } locator)
        {
            return Slice(text, locator, issues, id);
        }

        if (context.OursGraph.TryGetEntity(id, out var oursEntity) && oursEntity?.Locator is { } oursLocator)
        {
            return Slice(text, oursLocator, issues, id);
        }

        issues.Add(new PatchIssue(
            PatchIssueSeverity.Error,
            "als.patch.missing-element",
            $"No native element source is available for entity '{id}'.",
            id));
        return null;
    }

    private static string? DonorElementRaw(
        ProjectGraph donorGraph,
        NativeDocument? donorDocument,
        EntityId donorId,
        List<PatchIssue> issues,
        EntityId targetId)
    {
        if (donorDocument is null
            || !donorGraph.TryGetEntity(donorId, out var entity)
            || entity?.Locator is not { } locator)
        {
            issues.Add(new PatchIssue(
                PatchIssueSeverity.Error,
                "als.patch.donor-missing",
                $"Donor document/entity for '{donorId}' is unavailable.",
                targetId));
            return null;
        }

        var donorText = PatchSupport.GetStreamText(donorDocument, locator.StreamId);
        if (donorText is null)
        {
            issues.Add(new PatchIssue(
                PatchIssueSeverity.Error,
                "als.patch.donor-stream",
                $"Donor stream '{locator.StreamId}' is unavailable.",
                targetId));
            return null;
        }

        return Slice(donorText, locator, issues, targetId);
    }

    private static string? Slice(string text, NativeLocator locator, List<PatchIssue> issues, EntityId targetId)
    {
        if (locator.Start < 0 || locator.Length < 0 || locator.Start > text.Length - locator.Length)
        {
            issues.Add(new PatchIssue(
                PatchIssueSeverity.Error,
                "als.patch.locator-range",
                $"Locator range [{locator.Start}, {locator.Start + locator.Length}) is outside the stream.",
                targetId));
            return null;
        }

        return text.Substring(locator.Start, locator.Length);
    }

    private static XmlElementNode? ResolveContainer(XmlElementNode parentElement, Category category)
    {
        return category switch
        {
            Category.Track => AlsXmlIndex.FirstChild(parentElement, "Tracks"),
            Category.Scene => AlsXmlIndex.FirstChild(parentElement, "Scenes"),
            Category.Locator => AlsXmlIndex.FirstChild(parentElement, "Locators"),
            Category.Envelope => FindEnvelopesContainer(parentElement),
            Category.Device => AlsXmlIndex.FirstDescendant(parentElement, "Devices"),
            Category.Clip => FindEventsContainer(parentElement),
            Category.Event => FindEventsContainer(parentElement),
            _ => null,
        };
    }

    private static XmlElementNode? FindEnvelopesContainer(XmlElementNode parentElement)
    {
        var automationEnvelopes = AlsXmlIndex.FirstChild(parentElement, "AutomationEnvelopes");
        return automationEnvelopes is not null
            ? AlsXmlIndex.FirstChild(automationEnvelopes, "Envelopes")
            : AlsXmlIndex.FirstDescendant(parentElement, "Envelopes");
    }

    private static XmlElementNode? FindEventsContainer(XmlElementNode parentElement)
    {
        foreach (var descendant in AlsXmlIndex.Descendants(parentElement))
        {
            if (string.Equals(descendant.Name, "ArrangerAutomation", StringComparison.Ordinal))
            {
                var events = AlsXmlIndex.FirstChild(descendant, "Events");
                if (events is not null)
                {
                    return events;
                }
            }
        }

        return AlsXmlIndex.FirstDescendant(parentElement, "Events");
    }

    private static bool IsSlot(Category category, XmlElementNode element)
    {
        return category switch
        {
            Category.Track => element.Name.EndsWith("Track", StringComparison.Ordinal)
                && !string.Equals(element.Name, "MainTrack", StringComparison.Ordinal)
                && !string.Equals(element.Name, "MasterTrack", StringComparison.Ordinal),
            Category.Scene => string.Equals(element.Name, "Scene", StringComparison.Ordinal),
            Category.Locator => string.Equals(element.Name, "Locator", StringComparison.Ordinal),
            Category.Envelope => string.Equals(element.Name, "AutomationEnvelope", StringComparison.Ordinal),
            Category.Device => true,
            Category.Clip => element.Name is "MidiClip" or "AudioClip",
            Category.Event => element.Name is "FloatEvent" or "EnumEvent" or "BoolEvent",
            _ => false,
        };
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

        if (!string.Equals(locator.StreamId, xml.StreamId, StringComparison.Ordinal))
        {
            return null;
        }

        return xml.TryFindByIndexPath(locator.NodePath);
    }

    private static List<TextSplice> BuildFieldSplices(
        LosslessXmlDocument xml,
        AlsDocument ours,
        NativePatchContext context,
        ProjectGraph currentGraph,
        List<PatchIssue> issues,
        CancellationToken cancellationToken)
    {
        var splices = new List<TextSplice>();
        foreach (var operation in context.Operations)
        {
            cancellationToken.ThrowIfCancellationRequested();
            switch (operation)
            {
                case SetPluginStateOperation pluginState:
                    {
                        var bytes = PatchSupport.BytesForAssignment(pluginState.Assignment, pluginState.Device, context);
                        AddPluginStateSplice(xml, currentGraph, pluginState.Device, bytes, splices, issues);
                        break;
                    }

                case SetFieldOperation set:
                    {
                        if (IsPluginStateField(set))
                        {
                            var bytes = PatchSupport.BytesForBlobOperation(set, set.Entity, context);
                            AddPluginStateSplice(xml, currentGraph, set.Entity, bytes, splices, issues);
                            break;
                        }

                        AddFieldSplice(xml, currentGraph, set, splices, issues);
                        break;
                    }

                default:
                    break;
            }
        }

        return splices;
    }

    private static bool IsPluginStateField(SetFieldOperation operation)
    {
        return string.Equals(operation.Field, "plugin.state", StringComparison.Ordinal)
            || operation.Value is BlobFieldValue { MediaType: "plugin-state" };
    }

    private static void AddPluginStateSplice(
        LosslessXmlDocument xml,
        ProjectGraph currentGraph,
        EntityId device,
        byte[]? bytes,
        List<TextSplice> splices,
        List<PatchIssue> issues)
    {
        if (bytes is null)
        {
            issues.Add(new PatchIssue(
                PatchIssueSeverity.Error,
                "als.patch.plugin-state",
                $"No plugin-state bytes are available for device '{device}'.",
                device));
            return;
        }

        var deviceElement = TryFindEntityElement(xml, currentGraph, device);
        if (deviceElement is null)
        {
            issues.Add(new PatchIssue(
                PatchIssueSeverity.Error,
                "als.patch.locator-missing",
                $"Device '{device}' has no resolvable element.",
                device));
            return;
        }

        var stateElement = FindDescendant(deviceElement, "ProcessorState");
        if (stateElement is null)
        {
            issues.Add(new PatchIssue(
                PatchIssueSeverity.Error,
                "als.patch.locator-missing",
                $"Device '{device}' has no ProcessorState element.",
                device));
            return;
        }

        var rawText = AlsFieldLocatorResolver.GetTextContent(stateElement);
        byte[]? currentBytes;
        try
        {
            currentBytes = HexLinesCodec.Decode(rawText);
        }
        catch (FormatException)
        {
            currentBytes = null;
        }

        if (currentBytes is not null && currentBytes.AsSpan().SequenceEqual(bytes))
        {
            return;
        }

        var wrap = MeasureWrap(rawText);
        var encoded = HexLinesCodec.Encode(bytes, wrap, string.Empty);
        var eol = rawText.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        encoded = encoded.Replace("\n", eol, StringComparison.Ordinal);
        var text = xml.Text;
        TextSplice splice;
        if (stateElement.IsSelfClosing)
        {
            splice = new TextSplice(
                xml.StreamId,
                stateElement.End - 2,
                2,
                ">" + encoded + "</" + stateElement.Name + ">");
        }
        else
        {
            var current = text.Substring(stateElement.ContentStart, stateElement.ContentEnd - stateElement.ContentStart);
            if (string.Equals(current, encoded, StringComparison.Ordinal))
            {
                return;
            }

            splice = new TextSplice(
                xml.StreamId,
                stateElement.ContentStart,
                stateElement.ContentEnd - stateElement.ContentStart,
                encoded);
        }

        AddUnique(splices, splice);
    }

    private static int MeasureWrap(string rawText)
    {
        if (string.IsNullOrWhiteSpace(rawText))
        {
            return HexLinesCodec.DefaultWrapChars;
        }

        foreach (var line in rawText.Split('\n'))
        {
            var trimmed = line.Trim();
            if (trimmed.Length >= 2 && (trimmed.Length & 1) == 0)
            {
                return trimmed.Length;
            }

            if (trimmed.Length > 0)
            {
                break;
            }
        }

        return HexLinesCodec.DefaultWrapChars;
    }

    private static void AddFieldSplice(
        LosslessXmlDocument xml,
        ProjectGraph currentGraph,
        SetFieldOperation operation,
        List<TextSplice> splices,
        List<PatchIssue> issues)
    {
        if (!currentGraph.TryGetEntity(operation.Entity, out var entity) || entity is null)
        {
            issues.Add(new PatchIssue(
                PatchIssueSeverity.Error,
                "als.patch.entity-missing",
                $"Entity '{operation.Entity}' is not present in the document.",
                operation.Entity));
            return;
        }

        if (entity.Kind == EntityKind.MidiNote && string.Equals(operation.Field, "note.pitch", StringComparison.Ordinal))
        {
            return;
        }

        var entityElement = TryFindEntityElement(xml, currentGraph, operation.Entity);
        if (entityElement is null)
        {
            issues.Add(new PatchIssue(
                PatchIssueSeverity.Error,
                "als.patch.locator-missing",
                $"Entity '{operation.Entity}' has no resolvable element.",
                operation.Entity));
            return;
        }

        var locator = ResolveFieldLocator(entity.Kind, operation.Field);
        if (locator is null)
        {
            issues.Add(new PatchIssue(
                PatchIssueSeverity.Error,
                "als.patch.unknown-field",
                $"Field '{operation.Field}' on {entity.Kind} has no native locator.",
                operation.Entity));
            return;
        }

        var target = AlsFieldLocatorResolver.ResolveElement(entityElement, xml.Root, locator.Path);
        if (target is null)
        {
            issues.Add(new PatchIssue(
                PatchIssueSeverity.Error,
                "als.patch.locator-missing",
                $"Locator path '{locator.Path}' for field '{operation.Field}' did not resolve.",
                operation.Entity));
            return;
        }

        var valueText = PatchSupport.FormatValue(operation.Value);
        if (locator.Kind == AlsLocatorKind.TextElement)
        {
            var escaped = XmlTextWriter.EscapeText(valueText);
            var text = xml.Text;
            if (target.IsSelfClosing)
            {
                AddUnique(splices, new TextSplice(
                    xml.StreamId,
                    target.End - 2,
                    2,
                    ">" + escaped + "</" + target.Name + ">"));
            }
            else
            {
                var current = text.Substring(target.ContentStart, target.ContentEnd - target.ContentStart);
                if (!string.Equals(current, escaped, StringComparison.Ordinal))
                {
                    AddUnique(splices, new TextSplice(
                        xml.StreamId,
                        target.ContentStart,
                        target.ContentEnd - target.ContentStart,
                        escaped));
                }
            }

            return;
        }

        var attributeName = locator.AttributeName ?? "Value";
        var splice = PatchSupport.SetAttributeSplice(xml.StreamId, xml.Text, target, attributeName, valueText);
        if (splice is not null)
        {
            AddUnique(splices, splice);
        }
    }

    private static AlsFieldLocator? ResolveFieldLocator(EntityKind kind, string fieldName)
    {
        var locator = AlsSchema.GetFieldLocator(kind, fieldName);
        if (locator is not null)
        {
            return locator;
        }

        if (AlsSchema.IsDynamicParameterField(fieldName))
        {
            return AlsSchema.BuildParameterLocator(fieldName[AlsSchema.ParameterPrefix.Length..]);
        }

        if (AlsSchema.IsSendField(fieldName))
        {
            return AlsSchema.BuildSendLocator(fieldName[AlsSchema.SendPrefix.Length..]);
        }

        return null;
    }

    private static XmlElementNode? FindDescendant(XmlElementNode parent, string name)
    {
        foreach (var child in parent.ChildElements)
        {
            if (string.Equals(child.Name, name, StringComparison.Ordinal))
            {
                return child;
            }

            var nested = FindDescendant(child, name);
            if (nested is not null)
            {
                return nested;
            }
        }

        return null;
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