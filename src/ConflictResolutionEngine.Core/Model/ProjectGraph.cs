using System.Globalization;
using System.Text;

namespace ConflictResolutionEngine.Core.Model;

/// <summary>
/// Identifies the native file a graph was lifted from.
/// </summary>
public sealed record SourceFingerprint(
    ContentHash Hash,
    long ByteLength,
    string FileName,
    string ContainerKind);

/// <summary>
/// Format-independent entity graph: the single vocabulary every adapter produces and the merge
/// engine consumes. All dictionaries are ordinal.
/// </summary>
public sealed record ProjectGraph(
    string FormatId,
    string FormatVersion,
    int AdapterVersion,
    EntityId RootId,
    IReadOnlyDictionary<EntityId, ProjectEntity> Entities,
    IReadOnlyDictionary<EntityId, EntityPath> Paths,
    SourceFingerprint? Source,
    TimelineProjection? Timeline,
    IReadOnlyList<GraphAdvisory> Advisories,
    IReadOnlySet<EntityId> ExternalReferences)
{
    public ProjectEntity Entity(EntityId id)
    {
        return Entities.TryGetValue(id, out var entity)
            ? entity
            : throw new KeyNotFoundException($"Entity '{id}' was not found in project graph '{FormatId}'.");
    }

    public bool TryGetEntity(EntityId id, out ProjectEntity? entity)
    {
        return Entities.TryGetValue(id, out entity);
    }

    public IReadOnlyList<ProjectEntity> ChildrenOf(EntityId id)
    {
        var entity = Entity(id);
        var children = new List<ProjectEntity>(entity.Children.Count);
        foreach (var childId in entity.Children)
        {
            children.Add(Entity(childId));
        }

        return children;
    }

    /// <summary>Depth-first pre-order descendants of <paramref name="id"/>, excluding the entity itself.</summary>
    public IEnumerable<ProjectEntity> Descendants(EntityId id)
    {
        var entity = Entity(id);
        foreach (var childId in entity.Children)
        {
            var child = Entity(childId);
            yield return child;
            foreach (var descendant in Descendants(childId))
            {
                yield return descendant;
            }
        }
    }

    public EntityPath PathOf(EntityId id)
    {
        return Paths.TryGetValue(id, out var path)
            ? path
            : throw new KeyNotFoundException($"Entity '{id}' has no path in project graph '{FormatId}'.");
    }

    /// <summary>
    /// Human-readable path: every segment as <c>kind[localId]</c> plus the entity name in quotes when known.
    /// </summary>
    public string DisplayPath(EntityId id)
    {
        var segments = PathOf(id).Segments;
        var builder = new StringBuilder();
        foreach (var segment in segments)
        {
            if (builder.Length > 0)
            {
                builder.Append('/');
            }

            builder.Append(FormatSegment(segment));
            if (Entities.TryGetValue(segment, out var entity) && !string.IsNullOrEmpty(entity.Name))
            {
                builder.Append(' ');
                builder.Append('"');
                builder.Append(entity.Name.Replace("\"", "\\\"", StringComparison.Ordinal));
                builder.Append('"');
            }
        }

        return builder.ToString();
    }

    /// <summary>Every field of every entity in deterministic root-to-leaf order.</summary>
    public IEnumerable<(ProjectEntity Entity, string FieldName, FieldValue Value)> EnumerateFields()
    {
        return EnumerateFieldsFrom(RootId);
    }
    public ProjectGraph WithEntity(ProjectEntity entity)
    {
        ArgumentNullException.ThrowIfNull(entity);
        if (!Entities.ContainsKey(entity.Id))
        {
            throw new InvalidOperationException($"Entity '{entity.Id}' does not exist in project graph '{FormatId}'.");
        }

        var entities = new Dictionary<EntityId, ProjectEntity>(Entities)
        {
            [entity.Id] = entity,
        };
        return this with { Entities = entities, Paths = RebuildPaths(entities, RootId) };
    }

    public ProjectGraph WithEntities(IEnumerable<ProjectEntity> entities)
    {
        ArgumentNullException.ThrowIfNull(entities);
        var updated = new Dictionary<EntityId, ProjectEntity>(Entities);
        foreach (var entity in entities)
        {
            ArgumentNullException.ThrowIfNull(entity);
            updated[entity.Id] = entity;
        }

        return this with { Entities = updated, Paths = RebuildPaths(updated, RootId) };
    }

    public ProjectGraph WithTimeline(TimelineProjection? timeline)
    {
        return this with { Timeline = timeline };
    }

    public ProjectGraph WithSource(SourceFingerprint? source)
    {
        return this with { Source = source };
    }

    public ProjectGraph WithAdvisories(IReadOnlyList<GraphAdvisory> advisories)
    {
        ArgumentNullException.ThrowIfNull(advisories);
        return this with { Advisories = advisories };
    }

    internal static IReadOnlyDictionary<EntityId, EntityPath> RebuildPaths(
        IReadOnlyDictionary<EntityId, ProjectEntity> entities,
        EntityId rootId)
    {
        if (!entities.ContainsKey(rootId))
        {
            throw new InvalidOperationException($"Root entity '{rootId}' does not exist.");
        }

        var paths = new Dictionary<EntityId, EntityPath>();
        Visit(rootId, new EntityPath(null, rootId), entities, paths);
        if (paths.Count != entities.Count)
        {
            var unreachable = entities.Keys.First(id => !paths.ContainsKey(id));
            throw new InvalidOperationException($"Entity '{unreachable}' is not reachable from root '{rootId}'.");
        }

        return paths;
    }

    private static void Visit(
        EntityId id,
        EntityPath path,
        IReadOnlyDictionary<EntityId, ProjectEntity> entities,
        Dictionary<EntityId, EntityPath> paths)
    {
        if (paths.ContainsKey(id))
        {
            throw new InvalidOperationException($"Entity '{id}' is reachable more than once (cycle or shared child).");
        }

        if (!entities.TryGetValue(id, out var entity))
        {
            throw new InvalidOperationException($"Entity '{id}' does not exist in the project graph.");
        }

        paths.Add(id, path);
        foreach (var childId in entity.Children)
        {
            Visit(childId, new EntityPath(path, childId), entities, paths);
        }
    }

    private IEnumerable<(ProjectEntity Entity, string FieldName, FieldValue Value)> EnumerateFieldsFrom(EntityId id)
    {
        var entity = Entity(id);
        foreach (var pair in entity.Fields)
        {
            yield return (entity, pair.Key, pair.Value);
        }

        foreach (var childId in entity.Children)
        {
            foreach (var item in EnumerateFieldsFrom(childId))
            {
                yield return item;
            }
        }
    }

    private static string FormatSegment(EntityId id)
    {
        var kind = id.Kind switch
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
            _ => id.Kind.ToString(),
        };
        return string.Create(CultureInfo.InvariantCulture, $"{kind}[{id.LocalId}]");
    }
}
