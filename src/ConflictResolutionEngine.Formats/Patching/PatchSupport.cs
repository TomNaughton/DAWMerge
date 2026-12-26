using System.Globalization;
using System.Text;
using ConflictResolutionEngine.Core.Abstractions;
using ConflictResolutionEngine.Core.Model;
using ConflictResolutionEngine.Native.Codecs;
using ConflictResolutionEngine.Native.Text;

namespace ConflictResolutionEngine.Formats.Patching;

/// <summary>
/// Shared helpers for the format patchers: snapshot id mapping, stream access, blob byte
/// resolution, field-value text formatting and lossless XML edit arithmetic. Patchers never touch
/// the filesystem; every change becomes a <see cref="TextSplice"/> (or a ZIP entry replacement).
/// </summary>
internal static class PatchSupport
{
    public static string? GetStreamText(NativeDocument? document, string streamId)
    {
        if (document is null)
        {
            return null;
        }

        foreach (var stream in document.Streams)
        {
            if (string.Equals(stream.Id, streamId, StringComparison.Ordinal))
            {
                return stream.Text;
            }
        }

        return null;
    }

    public static NativeDocument? DocumentForSide(NativeDocument ours, NativePatchContext context, DonorSide? side)
    {
        return side switch
        {
            DonorSide.Ours => ours,
            DonorSide.Theirs => context.TheirsDocument,
            _ => context.BaseDocument,
        };
    }

    public static ProjectGraph GraphForSide(NativePatchContext context, DonorSide? side)
    {
        return side switch
        {
            DonorSide.Ours => context.OursGraph,
            DonorSide.Theirs => context.TheirsGraph,
            _ => context.BaseGraph,
        };
    }

    /// <summary>
    /// Maps every donor entity id inside an addition snapshot to its final merged id by walking the
    /// snapshot alongside the merged subtree (children correspond pairwise in order).
    /// </summary>
    public static IReadOnlyDictionary<EntityId, EntityId> BuildSnapshotMap(
        AddEntityOperation operation,
        ProjectGraph mergedGraph)
    {
        ArgumentNullException.ThrowIfNull(operation);
        ArgumentNullException.ThrowIfNull(mergedGraph);
        var map = new Dictionary<EntityId, EntityId> { [operation.Snapshot.Entity.Id] = operation.Entity };
        if (mergedGraph.TryGetEntity(operation.Entity, out var mergedRoot) && mergedRoot is not null)
        {
            WalkSnapshot(operation.Snapshot, mergedRoot, mergedGraph, map);
        }

        return map;
    }

    private static void WalkSnapshot(
        EntitySnapshot snapshot,
        ProjectEntity merged,
        ProjectGraph mergedGraph,
        Dictionary<EntityId, EntityId> map)
    {
        for (var index = 0; index < snapshot.Children.Count && index < merged.Children.Count; index++)
        {
            var childSnapshot = snapshot.Children[index];
            var childMergedId = merged.Children[index];
            map[childSnapshot.Entity.Id] = childMergedId;
            if (mergedGraph.TryGetEntity(childMergedId, out var childMerged) && childMerged is not null)
            {
                WalkSnapshot(childSnapshot, childMerged, mergedGraph, map);
            }
        }
    }

    /// <summary>Best-effort donor→merged id remap dictionary exposed to patchers via the context.</summary>
    public static IReadOnlyDictionary<EntityId, EntityId> BuildIdRemap(
        IReadOnlyList<MergeOperation> operations,
        ProjectGraph mergedGraph)
    {
        var remap = new Dictionary<EntityId, EntityId>();
        foreach (var operation in operations)
        {
            if (operation is not AddEntityOperation add)
            {
                continue;
            }

            foreach (var pair in BuildSnapshotMap(add, mergedGraph))
            {
                remap.TryAdd(pair.Key, pair.Value);
            }
        }

        return remap;
    }

    /// <summary>
    /// True when an addition comes from our own side and the entity already exists in the target
    /// document under the final merged id (nothing to insert; no re-encode churn).
    /// </summary>
    public static bool IsAddAlreadyPresent(AddEntityOperation operation, ProjectGraph oursGraph)
    {
        ArgumentNullException.ThrowIfNull(operation);
        ArgumentNullException.ThrowIfNull(oursGraph);
        return operation.Donor == DonorSide.Ours
            && operation.Entity == operation.Snapshot.Entity.Id
            && oursGraph.Entities.ContainsKey(operation.Entity);
    }

    public static string FormatValue(FieldValue? value)
    {
        return value switch
        {
            null => string.Empty,
            NullFieldValue => string.Empty,
            TextFieldValue text => text.Value,
            BoolFieldValue boolean => boolean.Value ? "true" : "false",
            NumberFieldValue number => string.IsNullOrEmpty(number.Raw)
                ? number.Value.ToString("R", CultureInfo.InvariantCulture)
                : number.Raw,
            EnumFieldValue enumeration => enumeration.Code.ToString(CultureInfo.InvariantCulture),
            ReferenceFieldValue reference => reference.Target.LocalId,
            BlobFieldValue blob => blob.RawText ?? string.Empty,
            _ => string.Empty,
        };
    }

    public static byte[]? ResolveBlobBytes(BlobFieldValue? blob)
    {
        if (blob is null)
        {
            return null;
        }

        if (blob.Bytes is not null)
        {
            return [.. blob.Bytes];
        }

        if (blob.RawText is null)
        {
            return null;
        }

        switch (blob.NativeEncoding.ToLowerInvariant())
        {
            case "hex":
                try
                {
                    return HexLinesCodec.Decode(blob.RawText);
                }
                catch (FormatException)
                {
                    return null;
                }

            case "base64":
                try
                {
                    return Base64LinesCodec.Decode(blob.RawText);
                }
                catch (FormatException)
                {
                    return null;
                }

            case "utf8":
            case "text":
                return Encoding.UTF8.GetBytes(blob.RawText);
            default:
                return null;
        }
    }

    public static byte[]? FindGraphBlobBytes(
        ProjectGraph graph,
        EntityId entity,
        ContentHash? hash = null,
        string field = "plugin.state")
    {
        if (!graph.TryGetEntity(entity, out var device) || device is null)
        {
            return null;
        }

        if (!device.Fields.TryGetValue(field, out var value) || value is not BlobFieldValue blob)
        {
            return null;
        }

        if (hash is { } expected && blob.Hash != expected)
        {
            return null;
        }

        return ResolveBlobBytes(blob);
    }

    public static byte[]? BytesForAssignment(PluginStateAssignment assignment, EntityId device, NativePatchContext context)
    {
        ArgumentNullException.ThrowIfNull(assignment);
        ArgumentNullException.ThrowIfNull(context);
        return assignment switch
        {
            MergedPluginStateAssignment merged => merged.Bytes,
            TakeSidePluginStateAssignment take => FindGraphBlobBytes(GraphForSide(context, take.Side), device),
            _ => null,
        };
    }

    public static byte[]? BytesForBlobOperation(SetFieldOperation operation, EntityId device, NativePatchContext context)
    {
        ArgumentNullException.ThrowIfNull(operation);
        ArgumentNullException.ThrowIfNull(context);
        if (operation.Value is not BlobFieldValue blob)
        {
            return null;
        }

        var bytes = ResolveBlobBytes(blob);
        if (bytes is not null)
        {
            return bytes;
        }

        var hash = blob.Hash;
        return FindGraphBlobBytes(context.OursGraph, device, hash)
            ?? FindGraphBlobBytes(context.TheirsGraph, device, hash)
            ?? FindGraphBlobBytes(context.BaseGraph, device, hash);
    }

    public static string DetectNewLine(string text)
    {
        return text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
    }

    public static int LineStartOf(string text, int offset)
    {
        var index = Math.Clamp(offset, 0, text.Length);
        while (index > 0 && text[index - 1] != '\n')
        {
            index--;
        }

        return index;
    }

    public static int LineEndAfter(string text, int offset)
    {
        var newline = text.IndexOf('\n', Math.Clamp(offset, 0, text.Length));
        return newline < 0 ? text.Length : newline + 1;
    }

    public static string LeadingWhitespaceOfLine(string text, int offset)
    {
        var lineStart = LineStartOf(text, offset);
        var end = Math.Clamp(offset, 0, text.Length);
        var index = lineStart;
        while (index < end && text[index] is ' ' or '\t')
        {
            index++;
        }

        return index == end ? text[lineStart..end] : text[lineStart..index];
    }

    public static bool IsWhitespaceRange(string text, int start, int end)
    {
        if (start < 0 || end > text.Length || start > end)
        {
            return false;
        }

        for (var index = start; index < end; index++)
        {
            if (text[index] is not (' ' or '\t' or '\r' or '\n'))
            {
                return false;
            }
        }

        return true;
    }

    public static string IndentUnitFromDocument(string text, XmlElementNode root)
    {
        foreach (var child in root.ChildElements)
        {
            var indent = LeadingWhitespaceOfLine(text, child.Start);
            if (indent.Length > 0)
            {
                return indent;
            }
        }

        return "  ";
    }

    public static string ReindentElement(string raw, string indentUnit, string baseIndent, string newLine)
    {
        return XmlTextWriter.Reindent(raw, indentUnit, baseIndent, newLine);
    }

    private static int FindStartTagEnd(string text, int start)
    {
        if (start < 0 || start >= text.Length || text[start] != '<')
        {
            return -1;
        }

        char? quote = null;
        for (var index = start + 1; index < text.Length; index++)
        {
            var character = text[index];
            if (quote is not null)
            {
                if (character == quote)
                {
                    quote = null;
                }

                continue;
            }

            if (character is '"' or '\'')
            {
                quote = character;
                continue;
            }

            if (character == '>')
            {
                return index;
            }
        }

        return -1;
    }

    /// <summary>
    /// Returns the splice that sets (or inserts) an XML attribute on <paramref name="element"/>.
    /// <c>null</c> when the attribute already holds the escaped value.
    /// </summary>
    public static TextSplice? SetAttributeSplice(
        string streamId,
        string text,
        XmlElementNode element,
        string attributeName,
        string value)
    {
        ArgumentNullException.ThrowIfNull(streamId);
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(element);
        ArgumentNullException.ThrowIfNull(attributeName);
        var escaped = XmlTextWriter.EscapeAttribute(value);
        var existing = element.FindAttribute(attributeName);
        if (existing is not null)
        {
            var current = text.Substring(existing.ValueStart, existing.ValueLength);
            if (string.Equals(current, escaped, StringComparison.Ordinal))
            {
                return null;
            }

            return new TextSplice(streamId, existing.ValueStart, existing.ValueLength, escaped);
        }

        var startTagEnd = FindStartTagEnd(text, element.Start);
        if (startTagEnd < 0)
        {
            return null;
        }

        var insertAt = element.IsSelfClosing ? startTagEnd - 1 : startTagEnd;
        return new TextSplice(
            streamId,
            insertAt,
            0,
            " " + attributeName + "=\"" + escaped + "\"");
    }

    /// <summary>
    /// Replaces the container's direct children (<paramref name="currentSlots"/>) with re-indented
    /// <paramref name="desiredRawElements"/> in order. Slot counts may differ (add/remove/reorder).
    /// </summary>
    public static IReadOnlyList<TextSplice> ReplaceXmlChildren(
        string streamId,
        string text,
        XmlElementNode container,
        IReadOnlyList<XmlElementNode> currentSlots,
        IReadOnlyList<string> desiredRawElements,
        string indentUnit,
        string newLine)
    {
        ArgumentNullException.ThrowIfNull(container);
        ArgumentNullException.ThrowIfNull(currentSlots);
        ArgumentNullException.ThrowIfNull(desiredRawElements);
        var parentIndent = LeadingWhitespaceOfLine(text, container.Start);
        var childIndent = currentSlots.Count > 0
            ? LeadingWhitespaceOfLine(text, currentSlots[0].Start)
            : parentIndent + indentUnit;
        if (childIndent.Length < parentIndent.Length)
        {
            childIndent = parentIndent + indentUnit;
        }

        var serialized = new List<string>(desiredRawElements.Count);
        foreach (var raw in desiredRawElements)
        {
            serialized.Add(ReindentElement(raw, indentUnit, childIndent, newLine));
        }

        if (currentSlots.Count == 0)
        {
            return AppendChildren(streamId, text, container, serialized, newLine, parentIndent);
        }

        var first = currentSlots[0];
        var last = currentSlots[^1];
        var lineStart = LineStartOf(text, first.Start);
        var startAtLine = lineStart >= container.ContentStart && IsWhitespaceRange(text, lineStart, first.Start);
        var start = startAtLine ? lineStart : first.Start;
        var end = LineEndAfter(text, last.End);
        if (!IsWhitespaceRange(text, last.End, Math.Max(last.End, end - 1)))
        {
            end = last.End;
            if (end < text.Length && text[end] == '\r')
            {
                end++;
            }

            if (end < text.Length && text[end] == '\n')
            {
                end++;
            }
        }

        if (serialized.Count == 0)
        {
            return [new TextSplice(streamId, start, end - start, string.Empty)];
        }

        var joined = string.Join(newLine, serialized);
        if (!startAtLine)
        {
            joined = joined[Math.Min(childIndent.Length, joined.Length)..];
        }

        return [new TextSplice(streamId, start, end - start, joined + newLine)];
    }

    /// <summary>Appends one or more raw XML child elements at the end of <paramref name="container"/>.</summary>
    public static IReadOnlyList<TextSplice> AppendXmlChildren(
        string streamId,
        string text,
        XmlElementNode container,
        IReadOnlyList<string> desiredRawElements,
        string indentUnit,
        string newLine)
    {
        ArgumentNullException.ThrowIfNull(container);
        ArgumentNullException.ThrowIfNull(desiredRawElements);
        var parentIndent = LeadingWhitespaceOfLine(text, container.Start);
        var firstChild = container.ChildElements.FirstOrDefault();
        var childIndent = firstChild is not null
            ? LeadingWhitespaceOfLine(text, firstChild.Start)
            : parentIndent + indentUnit;
        if (childIndent.Length <= parentIndent.Length)
        {
            childIndent = parentIndent + indentUnit;
        }

        var serialized = desiredRawElements
            .Select(raw => ReindentElement(raw, indentUnit, childIndent, newLine))
            .ToList();
        return AppendChildren(streamId, text, container, serialized, newLine, parentIndent);
    }

    private static IReadOnlyList<TextSplice> AppendChildren(
        string streamId,
        string text,
        XmlElementNode container,
        IReadOnlyList<string> serialized,
        string newLine,
        string parentIndent)
    {
        var joined = string.Join(newLine, serialized);
        if (container.IsSelfClosing)
        {
            var insertAt = container.End - 2;
            return
            [
                new TextSplice(
                    streamId,
                    insertAt,
                    2,
                    ">" + newLine + joined + newLine + parentIndent + "</" + container.Name + ">"),
            ];
        }

        if (IsWhitespaceRange(text, container.ContentStart, container.ContentEnd))
        {
            return
            [
                new TextSplice(
                    streamId,
                    container.ContentStart,
                    container.ContentEnd - container.ContentStart,
                    newLine + joined + newLine + parentIndent),
            ];
        }

        return [new TextSplice(streamId, container.ContentEnd, 0, newLine + joined + newLine + parentIndent)];
    }

    /// <summary>Applies already-validated non-overlapping (start, length, replacement) edits to a string.</summary>
    public static string ApplyEdits(string text, IReadOnlyList<(int Start, int Length, string Replacement)> edits)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(edits);
        if (edits.Count == 0)
        {
            return text;
        }

        var ordered = edits.OrderBy(edit => edit.Start).ThenBy(edit => edit.Start + edit.Length).ToArray();
        var builder = new StringBuilder(text.Length + 64);
        var cursor = 0;
        foreach (var edit in ordered)
        {
            if (edit.Start < cursor)
            {
                continue;
            }

            builder.Append(text, cursor, edit.Start - cursor);
            builder.Append(edit.Replacement);
            cursor = edit.Start + edit.Length;
        }

        builder.Append(text, cursor, text.Length - cursor);
        return builder.ToString();
    }
}