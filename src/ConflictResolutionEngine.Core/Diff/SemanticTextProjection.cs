using System.Globalization;
using System.Text;
using ConflictResolutionEngine.Core.Model;

namespace ConflictResolutionEngine.Core.Diff;

/// <summary>
/// Stable line-oriented text projection of a project graph: one line per field in graph/native
/// order. Consumed by <c>dawmerge diff</c> and Git textconv, so it never contains timestamps and
/// line endings are always <c>\n</c>.
/// </summary>
public static class SemanticTextProjection
{
    public static string Format(ProjectGraph graph, DiffOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(graph);
        _ = options ?? DiffOptions.Default;
        var builder = new StringBuilder();
        var order = new List<EntityId>(graph.Entities.Count);
        Visit(graph, graph.RootId, order, new HashSet<EntityId>());
        foreach (var id in order)
        {
            var entity = graph.Entity(id);
            if (entity.Fields.Count == 0)
            {
                continue;
            }

            var path = FormatEntityPath(graph, id);
            foreach (var field in entity.Fields)
            {
                var value = FieldValueDisplay.Format(field.Value) ?? "null";
                builder.Append(path)
                    .Append(" | ")
                    .Append(field.Key)
                    .Append(" = ")
                    .Append(SingleLine(value))
                    .Append('\n');
            }
        }

        return builder.ToString();
    }

    private static void Visit(ProjectGraph graph, EntityId id, List<EntityId> order, HashSet<EntityId> seen)
    {
        if (!seen.Add(id) || !graph.TryGetEntity(id, out var entity) || entity is null)
        {
            return;
        }

        order.Add(id);
        foreach (var child in entity.Children)
        {
            Visit(graph, child, order, seen);
        }
    }

    private static string FormatEntityPath(ProjectGraph graph, EntityId id)
    {
        var segments = graph.PathOf(id).Segments;
        var start = segments.Count > 1 && segments[0] == graph.RootId ? 1 : 0;
        var builder = new StringBuilder();
        for (var index = start; index < segments.Count; index++)
        {
            if (builder.Length > 0)
            {
                builder.Append('/');
            }

            var segment = segments[index];
            builder.Append(FormatKind(segment.Kind))
                .Append('[')
                .Append(segment.LocalId)
                .Append(']');
            var entity = graph.Entity(segment);
            if (!string.IsNullOrEmpty(entity.Name))
            {
                builder.Append(" \"")
                    .Append(SingleLine(entity.Name.Replace("\"", "\\\"", StringComparison.Ordinal)))
                    .Append('"');
            }
        }

        return builder.ToString();
    }

    private static string FormatKind(EntityKind kind)
    {
        return kind switch
        {
            EntityKind.Session => "session",
            EntityKind.Track => "track",
            EntityKind.Device => "device",
            EntityKind.DeviceParameter => "parameter",
            EntityKind.Clip => "clip",
            EntityKind.MidiNote => "note",
            EntityKind.AutomationEnvelope => "envelope",
            EntityKind.AutomationEvent => "event",
            EntityKind.Scene => "scene",
            EntityKind.Locator => "locator",
            EntityKind.MediaRef => "media",
            _ => kind.ToString().ToLowerInvariant(),
        };
    }

    private static string SingleLine(string text)
    {
        if (text.IndexOfAny(['\r', '\n']) < 0)
        {
            return text;
        }

        return text.Replace("\r\n", " ", StringComparison.Ordinal)
            .Replace('\r', ' ')
            .Replace('\n', ' ');
    }
}
