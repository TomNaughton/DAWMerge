using System.Globalization;
using System.Text;
using ConflictResolutionEngine.Core.Abstractions;
using ConflictResolutionEngine.Core.Model;
using ConflictResolutionEngine.Formats.Patching;
using ConflictResolutionEngine.Native.Text;

namespace ConflictResolutionEngine.Formats.Reaper;

/// <summary>
/// Applies merge operations to a REAPER chunk document as lossless <see cref="TextSplice"/> edits:
/// chunk slots (tracks, nested tracks, items, FX slots, envelopes, envelope points, MIDI event
/// lines) are rebuilt in merged order, importing donor chunk text with derived GUIDs for colliding
/// ids, and semantic field edits replace the exact <see cref="RppSpan"/> of the native parameter
/// (with bit-field and tempo-envelope awareness). Unsupported edits become explicit patch issues.
/// </summary>
public static class RppPatcher
{
    private enum Category
    {
        SessionTrack,
        NestedTrack,
        Device,
        Clip,
        Envelope,
        Note,
        Event,
    }

    public static NativePatchResult Apply(LosslessChunkDocument ours, NativePatchContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(ours);
        ArgumentNullException.ThrowIfNull(context);
        cancellationToken.ThrowIfCancellationRequested();
        var issues = new List<PatchIssue>();
        if (context.Operations.Count == 0)
        {
            return new NativePatchResult(ours, issues);
        }

        var doc = ours;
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
                doc,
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

            var previous = doc;
            doc = doc.Apply(splices);
            if (!ReferenceEquals(previous, doc))
            {
                currentGraph = RppLifter.Lift(doc, new LiftOptions(false), cancellationToken);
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
                "rpp.patch.structural-loop",
                "Structural patching did not converge.",
                null));
        }

        var fieldSplices = BuildFieldSplices(doc, context, currentGraph, issues, cancellationToken);
        if (fieldSplices.Count > 0)
        {
            doc = doc.Apply(fieldSplices);
        }

        return ReferenceEquals(doc, ours)
            ? new NativePatchResult(ours, issues)
            : new NativePatchResult(doc, issues);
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
            EntityKind.Session => [Category.SessionTrack],
            EntityKind.Track => [Category.Device, Category.NestedTrack, Category.Clip, Category.Envelope],
            EntityKind.Clip => [Category.Note],
            EntityKind.AutomationEnvelope => [Category.Event],
            _ => [],
        };
    }

    private static Category? CategoryOf(EntityKind childKind, EntityKind parentKind)
    {
        return (parentKind, childKind) switch
        {
            (EntityKind.Session, EntityKind.Track) => Category.SessionTrack,
            (EntityKind.Track, EntityKind.Track) => Category.NestedTrack,
            (EntityKind.Track, EntityKind.Device) => Category.Device,
            (EntityKind.Track, EntityKind.Clip) => Category.Clip,
            (EntityKind.Track, EntityKind.AutomationEnvelope) => Category.Envelope,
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

    private sealed record ChunkSlot(int Start, int End, int PluginStart);

    private static List<TextSplice> BuildTaskSplices(
        LosslessChunkDocument doc,
        LosslessChunkDocument ours,
        NativePatchContext context,
        ProjectGraph currentGraph,
        StructuralTask task,
        IReadOnlyDictionary<EntityId, ReplaceNativeSubtreeOperation> replaceOps,
        IReadOnlyDictionary<EntityId, AddEntityOperation> addOps,
        List<PatchIssue> issues)
    {
        var text = doc.Text;
        var eol = PatchSupport.DetectNewLine(text);
        var parentNode = ResolveNode(doc, currentGraph, task.Parent);
        if (parentNode is not RppChunkNode parentChunk)
        {
            issues.Add(new PatchIssue(
                PatchIssueSeverity.Error,
                "rpp.patch.parent-missing",
                $"Parent entity '{task.Parent}' has no resolvable chunk.",
                task.Parent));
            return [];
        }

        if (task.Category == Category.Note)
        {
            return BuildNoteSplices(doc, context, currentGraph, task, parentChunk, issues);
        }

        if (task.Category == Category.Event)
        {
            var eventSlots = parentChunk.Children
                .OfType<RppStructNode>()
                .Where(static node => string.Equals(node.Token, "PT", StringComparison.Ordinal))
                .Select(static node => new ChunkSlot(node.Start, node.End, node.Start))
                .ToList();
            return BuildChunkSlotsSplice(
                doc,
                ours,
                text,
                context,
                currentGraph,
                task,
                parentChunk,
                eventSlots,
                replaceOps,
                addOps,
                issues,
                eol,
                deviceSlots: false);
        }

        if (task.Category == Category.Device)
        {
            var fxChain = RppSchema.FindChildChunk(parentChunk, "FXCHAIN", null);
            if (fxChain is null)
            {
                if (task.Desired.Count > 0)
                {
                    issues.Add(new PatchIssue(
                        PatchIssueSeverity.Error,
                        "rpp.patch.fxchain-missing",
                        $"Track '{task.Parent}' has no FXCHAIN chunk.",
                        task.Parent));
                }

                return [];
            }

            var deviceSlots = ExtractFxSlots(fxChain, text);
            return BuildChunkSlotsSplice(
                doc,
                ours,
                text,
                context,
                currentGraph,
                task,
                fxChain,
                deviceSlots,
                replaceOps,
                addOps,
                issues,
                eol,
                deviceSlots: true);
        }

        var tokenSlots = parentChunk.Children
            .Where(node => node is RppChunkNode chunk && IsChunkSlot(task.Category, chunk.Token))
            .Select(static node => new ChunkSlot(node.Start, node.End, node.Start))
            .ToList();
        return BuildChunkSlotsSplice(
            doc,
            ours,
            text,
            context,
            currentGraph,
            task,
            parentChunk,
            tokenSlots,
            replaceOps,
            addOps,
            issues,
            eol,
            deviceSlots: false);
    }

    private static bool IsChunkSlot(Category category, string token)
    {
        return category switch
        {
            Category.SessionTrack => string.Equals(token, "TRACK", StringComparison.Ordinal),
            Category.NestedTrack => string.Equals(token, "TRACK", StringComparison.Ordinal),
            Category.Clip => string.Equals(token, "ITEM", StringComparison.Ordinal),
            Category.Envelope => RppSchema.IsEnvelopeChunkToken(token),
            _ => false,
        };
    }

    private static RppNode? ResolveNode(LosslessChunkDocument doc, ProjectGraph graph, EntityId id)
    {
        if (!graph.TryGetEntity(id, out var entity) || entity?.Locator is not { } locator)
        {
            return null;
        }

        return string.Equals(locator.StreamId, doc.StreamId, StringComparison.Ordinal)
            ? doc.TryFindByPath(locator.NodePath)
            : null;
    }

    private static int ClosingLineStart(string text, RppChunkNode chunk)
    {
        var index = chunk.End;
        while (index > chunk.Start && text[index - 1] is '\n' or '\r')
        {
            index--;
        }

        return PatchSupport.LineStartOf(text, index);
    }

    private static string HeaderIndent(string text, RppNode node)
    {
        return PatchSupport.LeadingWhitespaceOfLine(text, node.Start);
    }

    private static string ReindentChunkRaw(string raw, string targetIndent, string eol)
    {
        var normalized = raw.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        var lines = normalized.Split('\n');
        var length = lines.Length;
        if (length > 0 && lines[^1].Length == 0)
        {
            length--;
        }

        var donorBase = length > 0 ? LeadingWhitespace(lines[0]) : string.Empty;
        var builder = new StringBuilder(raw.Length + 16);
        for (var index = 0; index < length; index++)
        {
            var line = lines[index];
            if (line.Trim().Length == 0)
            {
                builder.Append(eol);
                continue;
            }

            if (line.StartsWith(donorBase, StringComparison.Ordinal))
            {
                builder.Append(targetIndent).Append(line, donorBase.Length, line.Length - donorBase.Length);
            }
            else
            {
                builder.Append(targetIndent).Append(line);
            }

            builder.Append(eol);
        }

        return builder.ToString();
    }

    private static string LeadingWhitespace(string line)
    {
        var index = 0;
        while (index < line.Length && line[index] is ' ' or '\t')
        {
            index++;
        }

        return line[..index];
    }

    private static List<TextSplice> BuildChunkSlotsSplice(
        LosslessChunkDocument doc,
        LosslessChunkDocument ours,
        string text,
        NativePatchContext context,
        ProjectGraph currentGraph,
        StructuralTask task,
        RppChunkNode containerChunk,
        List<ChunkSlot> slots,
        IReadOnlyDictionary<EntityId, ReplaceNativeSubtreeOperation> replaceOps,
        IReadOnlyDictionary<EntityId, AddEntityOperation> addOps,
        List<PatchIssue> issues,
        string eol,
        bool deviceSlots)
    {
        var appendOffset = ClosingLineStart(text, containerChunk);
        var appendIndent = HeaderIndent(text, containerChunk) + "  ";
        var targetIndent = slots.Count > 0 ? PatchSupport.LeadingWhitespaceOfLine(text, slots[0].Start) : appendIndent;
        var desiredRaw = new List<string>(task.Desired.Count);
        foreach (var childId in task.Desired)
        {
            if (replaceOps.TryGetValue(childId, out var replace))
            {
                var donorGraph = PatchSupport.GraphForSide(context, replace.Donor);
                var donorDocument = PatchSupport.DocumentForSide(ours, context, replace.Donor);
                var raw = DonorChunkRaw(context, ours, donorGraph, donorDocument, childId, deviceSlots, issues, childId);
                if (raw is null)
                {
                    return [];
                }

                desiredRaw.Add(ReindentChunkRaw(raw, targetIndent, eol));
                continue;
            }

            if (addOps.TryGetValue(childId, out var add))
            {
                var donorGraph = PatchSupport.GraphForSide(context, add.Donor);
                var donorDocument = PatchSupport.DocumentForSide(ours, context, add.Donor);
                var snapshotRootId = add.Snapshot.Entity.Id;
                var raw = DonorChunkRaw(context, ours, donorGraph, donorDocument, snapshotRootId, deviceSlots, issues, childId);
                if (raw is null)
                {
                    return [];
                }

                var map = PatchSupport.BuildSnapshotMap(add, context.MergedGraph);
                desiredRaw.Add(ReindentChunkRaw(RemapGuids(raw, map), targetIndent, eol));
                continue;
            }

            if (currentGraph.TryGetEntity(childId, out var current) && current?.Locator is { } locator)
            {
                if (deviceSlots)
                {
                    var slot = slots.FirstOrDefault(item => item.PluginStart == locator.Start);
                    if (slot is not null)
                    {
                        desiredRaw.Add(text.Substring(slot.Start, slot.End - slot.Start));
                        continue;
                    }
                }

                if (TrySlice(text, locator, out var raw))
                {
                    desiredRaw.Add(raw);
                    continue;
                }
            }

            if (context.OursGraph.TryGetEntity(childId, out var oursEntity) && oursEntity?.Locator is { } oursLocator
                && TrySlice(ours.Text, oursLocator, out var oursRaw))
            {
                desiredRaw.Add(oursRaw);
                continue;
            }

            issues.Add(new PatchIssue(
                PatchIssueSeverity.Error,
                "rpp.patch.missing-element",
                $"No native chunk source is available for entity '{childId}'.",
                childId));
            return [];
        }

        return ReplaceChunkSlots(doc.StreamId, slots, desiredRaw, appendOffset);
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

    private static List<TextSplice> ReplaceChunkSlots(
        string streamId,
        IReadOnlyList<ChunkSlot> slots,
        List<string> desiredRaw,
        int appendOffset)
    {
        var splices = new List<TextSplice>();
        var replaced = Math.Min(slots.Count, desiredRaw.Count);
        for (var index = 0; index < replaced; index++)
        {
            var slot = slots[index];
            splices.Add(new TextSplice(streamId, slot.Start, slot.End - slot.Start, desiredRaw[index]));
        }

        for (var index = replaced; index < slots.Count; index++)
        {
            var slot = slots[index];
            splices.Add(new TextSplice(streamId, slot.Start, slot.End - slot.Start, string.Empty));
        }

        if (desiredRaw.Count > slots.Count)
        {
            var builder = new StringBuilder();
            for (var index = slots.Count; index < desiredRaw.Count; index++)
            {
                builder.Append(desiredRaw[index]);
            }

            var insertAt = slots.Count > 0 ? slots[^1].End : appendOffset;
            splices.Add(new TextSplice(streamId, insertAt, 0, builder.ToString()));
        }

        return splices;
    }

    private static List<ChunkSlot> ExtractFxSlots(RppChunkNode fxChain, string text)
    {
        var slots = new List<ChunkSlot>();
        var prefix = new List<RppNode>();
        var children = fxChain.Children;
        var index = 0;
        while (index < children.Count)
        {
            var node = children[index];
            if (node is RppChunkNode chunk && !string.Equals(chunk.Token, "PARMENV", StringComparison.Ordinal))
            {
                var next = index + 1;
                RppNode last = chunk;
                while (next < children.Count)
                {
                    var candidate = children[next];
                    if (candidate is RppStructNode trailingStruct && RppSchema.IsFxTrailingControlToken(trailingStruct.Token))
                    {
                        last = candidate;
                        next++;
                        continue;
                    }

                    if (candidate is RppChunkNode trailingChunk
                        && string.Equals(trailingChunk.Token, "PARMENV", StringComparison.Ordinal))
                    {
                        last = candidate;
                        next++;
                        continue;
                    }

                    break;
                }

                RppNode startNode = chunk;
                for (var position = prefix.Count - 1; position >= 0; position--)
                {
                    if (prefix[position] is RppStructNode structure && !RppNoiseFields.IsNoise(structure.Token))
                    {
                        startNode = structure;
                        break;
                    }
                }

                slots.Add(new ChunkSlot(startNode.Start, last.End, chunk.Start));
                prefix.Clear();
                index = next;
                continue;
            }

            prefix.Add(node);
            index++;
        }

        return slots;
    }

    private static string? DonorChunkRaw(
        NativePatchContext context,
        LosslessChunkDocument ours,
        ProjectGraph donorGraph,
        NativeDocument? donorDocument,
        EntityId donorId,
        bool deviceSlots,
        List<PatchIssue> issues,
        EntityId targetId)
    {
        _ = context;
        _ = ours;
        if (donorDocument is not LosslessChunkDocument donorChunkDocument
            || !donorGraph.TryGetEntity(donorId, out var entity)
            || entity?.Locator is not { } locator)
        {
            issues.Add(new PatchIssue(
                PatchIssueSeverity.Error,
                "rpp.patch.donor-missing",
                $"Donor document/entity for '{donorId}' is unavailable.",
                targetId));
            return null;
        }

        var donorText = PatchSupport.GetStreamText(donorDocument, locator.StreamId);
        if (donorText is null)
        {
            issues.Add(new PatchIssue(
                PatchIssueSeverity.Error,
                "rpp.patch.donor-stream",
                $"Donor stream '{locator.StreamId}' is unavailable.",
                targetId));
            return null;
        }

        if (deviceSlots && donorChunkDocument.TryFindByPath(locator.NodePath) is RppChunkNode pluginChunk)
        {
            var parent = FindParentChunk(donorChunkDocument, pluginChunk);
            if (parent is not null && string.Equals(parent.Token, "FXCHAIN", StringComparison.Ordinal))
            {
                var slot = ExtractFxSlots(parent, donorText)
                    .FirstOrDefault(item => item.PluginStart == pluginChunk.Start);
                if (slot is not null)
                {
                    return donorText.Substring(slot.Start, slot.End - slot.Start);
                }
            }
        }

        if (!TrySlice(donorText, locator, out var raw))
        {
            issues.Add(new PatchIssue(
                PatchIssueSeverity.Error,
                "rpp.patch.locator-range",
                $"Donor locator range for '{donorId}' is outside the stream.",
                targetId));
            return null;
        }

        return raw;
    }

    private static RppChunkNode? FindParentChunk(LosslessChunkDocument document, RppChunkNode target)
    {
        foreach (var node in document.Nodes)
        {
            if (node is RppChunkNode chunk)
            {
                var found = SearchParent(chunk, target);
                if (found is not null)
                {
                    return found;
                }
            }
        }

        return null;
    }

    private static RppChunkNode? SearchParent(RppChunkNode candidate, RppChunkNode target)
    {
        foreach (var child in candidate.ChildChunks)
        {
            if (ReferenceEquals(child, target))
            {
                return candidate;
            }

            var nested = SearchParent(child, target);
            if (nested is not null)
            {
                return nested;
            }
        }

        return null;
    }

    private static string RemapGuids(string raw, IReadOnlyDictionary<EntityId, EntityId> snapshotMap)
    {
        var result = raw;
        foreach (var pair in snapshotMap)
        {
            var donorGuid = GuidOf(pair.Key);
            var mergedGuid = GuidOf(pair.Value);
            if (donorGuid is null
                || mergedGuid is null
                || string.Equals(donorGuid, mergedGuid, StringComparison.Ordinal))
            {
                continue;
            }

            result = result.Replace(donorGuid, mergedGuid, StringComparison.Ordinal);
        }

        return result;
    }

    private static string? GuidOf(EntityId id)
    {
        var localId = id.LocalId;
        if (localId.StartsWith("rpp:track:", StringComparison.Ordinal))
        {
            return localId["rpp:track:".Length..];
        }

        if (localId.StartsWith("rpp:fx:", StringComparison.Ordinal))
        {
            return localId["rpp:fx:".Length..];
        }

        if (localId.StartsWith("rpp:item:", StringComparison.Ordinal))
        {
            return localId["rpp:item:".Length..];
        }

        return null;
    }

    private static List<TextSplice> BuildNoteSplices(
        LosslessChunkDocument doc,
        NativePatchContext context,
        ProjectGraph currentGraph,
        StructuralTask task,
        RppChunkNode itemChunk,
        List<PatchIssue> issues)
    {
        var source = RppSchema.FindChildChunk(itemChunk, "SOURCE", "MIDI");
        if (source is null)
        {
            issues.Add(new PatchIssue(
                PatchIssueSeverity.Error,
                "rpp.patch.midi-source-missing",
                $"Clip '{task.Parent}' has no MIDI source chunk.",
                task.Parent));
            return [];
        }

        var parsed = RppMidiCodec.ParseSource(source);
        var ppq = parsed.TicksPerQuarterNote > 0 ? parsed.TicksPerQuarterNote : 960;
        var tempo = 120.0;
        if (currentGraph.TryGetEntity(currentGraph.RootId, out var session)
            && session is not null
            && session.Fields.TryGetValue("tempo", out var tempoValue)
            && tempoValue is NumberFieldValue tempoNumber
            && tempoNumber.Value > 0.0)
        {
            tempo = tempoNumber.Value;
        }

        var secondsPerTick = 60.0 / (tempo * ppq);
        var events = new List<(long Ticks, int Order, int Pitch, int Channel, byte Status, byte Data1, byte Data2)>();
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

                var pitch = (int)Math.Round(ReadNumber(note, "note.pitch", 60.0), MidpointRounding.AwayFromZero);
                var velocity = (int)Math.Round(ReadNumber(note, "note.velocity", 100.0), MidpointRounding.AwayFromZero);
                var channel = (int)Math.Round(ReadNumber(note, "note.channel", 0.0), MidpointRounding.AwayFromZero);
                var startSeconds = ReadNumber(note, "note.startSeconds", 0.0);
                var durationSeconds = ReadNumber(note, "note.durationSeconds", 0.0);
                var onTicks = Math.Max(0L, (long)Math.Round(startSeconds / secondsPerTick, MidpointRounding.AwayFromZero));
                var durationTicks = Math.Max(0L, (long)Math.Round(durationSeconds / secondsPerTick, MidpointRounding.AwayFromZero));
                var offTicks = onTicks + durationTicks;
                var safeChannel = (byte)(channel & 0x0F);
                var safePitch = (byte)(pitch & 0x7F);
                var safeVelocity = (byte)(velocity & 0x7F);
                events.Add((onTicks, 0, pitch, safeChannel, (byte)(0x90 | safeChannel), safePitch, safeVelocity));
                events.Add((offTicks, 1, pitch, safeChannel, (byte)(0x80 | safeChannel), safePitch, 0));
            }
        }

        events.Sort(static (left, right) =>
        {
            var byTicks = left.Ticks.CompareTo(right.Ticks);
            if (byTicks != 0)
            {
                return byTicks;
            }

            var byOrder = left.Order.CompareTo(right.Order);
            if (byOrder != 0)
            {
                return byOrder;
            }

            var byPitch = left.Pitch.CompareTo(right.Pitch);
            return byPitch != 0 ? byPitch : left.Channel.CompareTo(right.Channel);
        });
        var lines = new List<string>(events.Count);
        var previous = 0L;
        foreach (var midiEvent in events)
        {
            var delta = midiEvent.Ticks - previous;
            previous = midiEvent.Ticks;
            lines.Add(string.Create(
                CultureInfo.InvariantCulture,
                $"E {delta} {midiEvent.Status:x2} {midiEvent.Data1:x2} {midiEvent.Data2:x2}"));
        }

        var text = doc.Text;
        var eol = PatchSupport.DetectNewLine(text);
        var existing = source.Children
            .OfType<RppStructNode>()
            .Where(static node => node.Token is "E" or "e")
            .ToList();
        if (existing.Count > 0)
        {
            var first = existing[0];
            var last = existing[^1];
            var indent = LeadingWhitespace(first.RawLine);
            var builder = new StringBuilder();
            foreach (var line in lines)
            {
                builder.Append(indent).Append(line).Append(eol);
            }

            var replacement = builder.ToString();
            var current = text.Substring(first.Start, last.End - first.Start);
            return string.Equals(current, replacement, StringComparison.Ordinal)
                ? []
                : [new TextSplice(doc.StreamId, first.Start, last.End - first.Start, replacement)];
        }

        if (lines.Count == 0)
        {
            return [];
        }

        var headerIndent = HeaderIndent(text, source);
        var insertIndent = source.Children.Count > 0
            ? PatchSupport.LeadingWhitespaceOfLine(text, source.Children[0].Start)
            : headerIndent + "  ";
        if (insertIndent.Length <= headerIndent.Length)
        {
            insertIndent = headerIndent + "  ";
        }

        var insertBuilder = new StringBuilder();
        foreach (var line in lines)
        {
            insertBuilder.Append(insertIndent).Append(line).Append(eol);
        }

        return
        [
            new TextSplice(doc.StreamId, ClosingLineStart(text, source), 0, insertBuilder.ToString()),
        ];
    }

    private static double ReadNumber(ProjectEntity entity, string fieldName, double fallback)
    {
        return entity.Fields.TryGetValue(fieldName, out var value) && value is NumberFieldValue number
            ? number.Value
            : fallback;
    }

    private static List<TextSplice> BuildFieldSplices(
        LosslessChunkDocument doc,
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
                        AddPluginStateSpliceRpp(doc, currentGraph, pluginState.Device, bytes, splices, issues);
                        break;
                    }

                case SetFieldOperation set when string.Equals(set.Field, "plugin.state", StringComparison.Ordinal)
                    || set.Value is BlobFieldValue { MediaType: "plugin-state" }:
                    {
                        var bytes = PatchSupport.BytesForBlobOperation(set, set.Entity, context);
                        AddPluginStateSpliceRpp(doc, currentGraph, set.Entity, bytes, splices, issues);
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

                        AddFieldSpliceRpp(doc, currentGraph, set, splices, issues);
                        break;
                    }

                default:
                    break;
            }
        }

        return splices;
    }

    private static void AddPluginStateSpliceRpp(
        LosslessChunkDocument doc,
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
                "rpp.patch.plugin-state",
                $"No plugin-state bytes are available for device '{device}'.",
                device));
            return;
        }

        if (ResolveNode(doc, currentGraph, device) is not RppChunkNode chunk)
        {
            issues.Add(new PatchIssue(
                PatchIssueSeverity.Error,
                "rpp.patch.locator-missing",
                $"Device '{device}' has no resolvable plugin chunk.",
                device));
            return;
        }

        var splice = RppPluginChunkCodec.RewriteBlob(chunk, bytes);
        var current = doc.Text.Substring(splice.Start, splice.Length);
        if (string.Equals(current, splice.Replacement, StringComparison.Ordinal))
        {
            return;
        }

        AddUnique(splices, splice);
    }

    private static string FormatRppParam(FieldValue? value, string currentRaw, RppFieldValueType valueType)
    {
        switch (value)
        {
            case BoolFieldValue boolean:
                return valueType == RppFieldValueType.Bool
                    ? boolean.Value ? "1" : "0"
                    : boolean.Value ? "true" : "false";
            case TextFieldValue text:
                return QuoteIfNeeded(text.Value, currentRaw);
            default:
                return PatchSupport.FormatValue(value);
        }
    }

    private static string QuoteIfNeeded(string value, string currentRaw)
    {
        var needsQuote = value.Length == 0
            || value.Any(char.IsWhiteSpace)
            || value.Contains('"', StringComparison.Ordinal);
        if (!needsQuote)
        {
            return value;
        }

        var quote = currentRaw.Length > 0 && currentRaw[0] == '`' ? '`' : '"';
        return quote + value + quote;
    }

    private static void AddFieldSpliceRpp(
        LosslessChunkDocument doc,
        ProjectGraph currentGraph,
        SetFieldOperation operation,
        List<TextSplice> splices,
        List<PatchIssue> issues)
    {
        if (!currentGraph.TryGetEntity(operation.Entity, out var entity) || entity?.Locator is not { } locator)
        {
            issues.Add(new PatchIssue(
                PatchIssueSeverity.Error,
                "rpp.patch.entity-missing",
                $"Entity '{operation.Entity}' is not present in the document.",
                operation.Entity));
            return;
        }

        if (string.Equals(operation.Field, "timeSignature", StringComparison.Ordinal))
        {
            AddTimeSignatureSplices(doc, operation, splices, issues);
            return;
        }

        var binding = RppSchema.GetFieldBinding(entity.Kind, operation.Field);
        if (binding is null)
        {
            issues.Add(new PatchIssue(
                PatchIssueSeverity.Error,
                "rpp.patch.unknown-field",
                $"Field '{operation.Field}' on {entity.Kind} has no schema binding.",
                operation.Entity));
            return;
        }

        if (binding.Kind == RppBindingKind.Derived || binding.Kind == RppBindingKind.MidiNote)
        {
            issues.Add(new PatchIssue(
                PatchIssueSeverity.Error,
                "rpp.patch.derived-field",
                $"Field '{operation.Field}' on {entity.Kind} is derived and has no native span.",
                operation.Entity));
            return;
        }

        if (binding.Kind == RppBindingKind.ChildStructBit)
        {
            if (doc.TryFindByPath(locator.NodePath) is not RppChunkNode bitChunk
                || binding.Token is null
                || bitChunk.FindStruct(binding.Token) is not { } structure
                || binding.ParamIndex < 0
                || binding.ParamIndex >= structure.ParamSpans.Count
                || !int.TryParse(
                    structure.Params[binding.ParamIndex],
                    NumberStyles.AllowLeadingSign,
                    CultureInfo.InvariantCulture,
                    out var currentValue))
            {
                issues.Add(new PatchIssue(
                    PatchIssueSeverity.Error,
                    "rpp.patch.locator-missing",
                    $"Bit field '{operation.Field}' on '{operation.Entity}' did not resolve.",
                    operation.Entity));
                return;
            }

            var flag = operation.Value is BoolFieldValue boolean && boolean.Value;
            var mask = 1 << binding.BitIndex;
            var updated = flag ? currentValue | mask : currentValue & ~mask;
            var span = structure.ParamSpans[binding.ParamIndex];
            var rawText = updated.ToString(CultureInfo.InvariantCulture);
            if (!string.Equals(doc.Text.Substring(span.Start, span.Length), rawText, StringComparison.Ordinal))
            {
                AddUnique(splices, new TextSplice(doc.StreamId, span.Start, span.Length, rawText));
            }

            return;
        }

        if (!RppSchema.TryResolveFieldSpan(doc, locator, entity.Kind, operation.Field, out var fieldSpan, out var error))
        {
            issues.Add(new PatchIssue(
                PatchIssueSeverity.Error,
                "rpp.patch.locator-missing",
                $"Field '{operation.Field}' on '{operation.Entity}' did not resolve: {error}.",
                operation.Entity));
            return;
        }

        var currentSlice = doc.Text.Substring(fieldSpan.Start, fieldSpan.Length);
        var newRaw = FormatRppParam(operation.Value, currentSlice, binding.ValueType);
        if (string.Equals(currentSlice, newRaw, StringComparison.Ordinal))
        {
            return;
        }

        AddUnique(splices, new TextSplice(doc.StreamId, fieldSpan.Start, fieldSpan.Length, newRaw));
    }

    private static void AddTimeSignatureSplices(
        LosslessChunkDocument doc,
        SetFieldOperation operation,
        List<TextSplice> splices,
        List<PatchIssue> issues)
    {
        var value = PatchSupport.FormatValue(operation.Value);
        var parts = value.Split('/');
        if (parts.Length != 2
            || !int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var numerator)
            || !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var denominator))
        {
            issues.Add(new PatchIssue(
                PatchIssueSeverity.Error,
                "rpp.patch.time-signature",
                $"Time signature '{value}' is not in numerator/denominator form.",
                operation.Entity));
            return;
        }

        var projectChunk = doc.Nodes.OfType<RppChunkNode>()
            .FirstOrDefault(static chunk => string.Equals(chunk.Token, "REAPER_PROJECT", StringComparison.Ordinal));
        var envelope = projectChunk is null ? null : RppSchema.FindChildChunk(projectChunk, "TEMPOENVEX", null);
        var point = envelope?.ChildStructs.FirstOrDefault(static item => string.Equals(item.Token, "PT", StringComparison.Ordinal));
        if (point is null || point.Params.Count < 5)
        {
            issues.Add(new PatchIssue(
                PatchIssueSeverity.Error,
                "rpp.patch.locator-missing",
                "Project tempo envelope has no PT point with time-signature parameters.",
                operation.Entity));
            return;
        }

        AddParamSpanSplice(doc, point, 3, numerator.ToString(CultureInfo.InvariantCulture), splices);
        AddParamSpanSplice(doc, point, 4, denominator.ToString(CultureInfo.InvariantCulture), splices);
    }

    private static void AddParamSpanSplice(
        LosslessChunkDocument doc,
        RppStructNode structure,
        int paramIndex,
        string newRaw,
        List<TextSplice> splices)
    {
        if (paramIndex < 0 || paramIndex >= structure.ParamSpans.Count)
        {
            return;
        }

        var span = structure.ParamSpans[paramIndex];
        var current = doc.Text.Substring(span.Start, span.Length);
        if (!string.Equals(current, newRaw, StringComparison.Ordinal))
        {
            AddUnique(splices, new TextSplice(doc.StreamId, span.Start, span.Length, newRaw));
        }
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