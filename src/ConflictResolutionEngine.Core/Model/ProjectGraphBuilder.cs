namespace ConflictResolutionEngine.Core.Model;

/// <summary>
/// Mutable builder for <see cref="ProjectGraph"/>. <see cref="Build"/> validates a single root,
/// parent/child symmetry, duplicate children, cycles, reachability and reference integrity, throwing
/// <see cref="InvalidOperationException"/> naming the offending entity.
/// </summary>
public sealed class ProjectGraphBuilder
{
    private readonly Dictionary<EntityId, MutableEntity> _entities = [];
    private readonly HashSet<EntityId> _externalReferences = [];
    private readonly List<GraphAdvisory> _advisories = [];
    private SourceFingerprint? _source;
    private EntityId? _explicitRootId;

    public ProjectGraphBuilder(
        string formatId,
        string formatVersion = "",
        int adapterVersion = 1,
        SourceFingerprint? source = null)
    {
        if (string.IsNullOrWhiteSpace(formatId))
        {
            throw new ArgumentException("Format id is required.", nameof(formatId));
        }

        FormatId = formatId;
        FormatVersion = formatVersion ?? string.Empty;
        AdapterVersion = adapterVersion;
        _source = source;
    }

    public string FormatId { get; }

    public string FormatVersion { get; }

    public int AdapterVersion { get; }

    public ProjectGraphBuilder AddEntity(
        EntityId id,
        EntityKind kind,
        EntityId? parent = null,
        string? name = null,
        NativeLocator? locator = null,
        ContentHash? nativeDigest = null,
        bool isOpaque = false)
    {
        if (_entities.ContainsKey(id))
        {
            throw new InvalidOperationException($"Entity '{id}' is already registered.");
        }

        _entities.Add(
            id,
            new MutableEntity(id, kind, parent, name, locator, nativeDigest ?? ContentHash.Of(ReadOnlySpan<byte>.Empty), isOpaque));
        return this;
    }

    public ProjectGraphBuilder AddEntity(ProjectEntity entity)
    {
        ArgumentNullException.ThrowIfNull(entity);
        if (_entities.ContainsKey(entity.Id))
        {
            throw new InvalidOperationException($"Entity '{entity.Id}' is already registered.");
        }

        _entities.Add(entity.Id, FromEntity(entity));
        return this;
    }

    public ProjectGraphBuilder SetField(EntityId entityId, string fieldName, FieldValue value)
    {
        ArgumentNullException.ThrowIfNull(fieldName);
        ArgumentNullException.ThrowIfNull(value);
        var entity = GetEntity(entityId);
        entity.Fields[fieldName] = value;
        return this;
    }

    public ProjectGraphBuilder AddChild(EntityId parentId, EntityId childId, int? index = null)
    {
        var parent = GetEntity(parentId);
        if (!_entities.ContainsKey(childId))
        {
            throw new InvalidOperationException($"Cannot add child '{childId}' to '{parentId}': child entity does not exist.");
        }

        if (parent.Children.Contains(childId))
        {
            throw new InvalidOperationException($"Entity '{parentId}' already lists child '{childId}'.");
        }

        if (index is { } position)
        {
            if (position < 0 || position > parent.Children.Count)
            {
                throw new ArgumentOutOfRangeException(nameof(index), position, $"Child index must be between 0 and {parent.Children.Count}.");
            }

            parent.Children.Insert(position, childId);
        }
        else
        {
            parent.Children.Add(childId);
        }

        return this;
    }

    public ProjectGraphBuilder MoveChild(EntityId parentId, EntityId childId, int newIndex)
    {
        var parent = GetEntity(parentId);
        var oldIndex = parent.Children.IndexOf(childId);
        if (oldIndex < 0)
        {
            throw new InvalidOperationException($"Entity '{parentId}' does not list child '{childId}'.");
        }

        if (newIndex < 0 || newIndex >= parent.Children.Count)
        {
            throw new ArgumentOutOfRangeException(nameof(newIndex), newIndex, $"Child index must be between 0 and {parent.Children.Count - 1}.");
        }

        parent.Children.RemoveAt(oldIndex);
        parent.Children.Insert(newIndex, childId);
        return this;
    }
    public ProjectGraphBuilder WithEntity(ProjectEntity entity)
    {
        ArgumentNullException.ThrowIfNull(entity);
        if (!_entities.ContainsKey(entity.Id))
        {
            throw new InvalidOperationException($"Entity '{entity.Id}' is not registered.");
        }

        _entities[entity.Id] = FromEntity(entity);
        return this;
    }

    public ProjectGraphBuilder WithRoot(EntityId rootId)
    {
        _explicitRootId = rootId;
        return this;
    }

    public ProjectGraphBuilder WithSource(SourceFingerprint source)
    {
        ArgumentNullException.ThrowIfNull(source);
        _source = source;
        return this;
    }

    public ProjectGraphBuilder AddAdvisory(GraphAdvisory advisory)
    {
        ArgumentNullException.ThrowIfNull(advisory);
        _advisories.Add(advisory);
        return this;
    }

    public ProjectGraphBuilder AddExternalReference(EntityId reference)
    {
        _externalReferences.Add(reference);
        return this;
    }

    public ProjectGraph Build()
    {
        ValidateStructure();
        var rootId = ResolveRoot();
        var entities = new Dictionary<EntityId, ProjectEntity>(_entities.Count);
        foreach (var pair in _entities)
        {
            entities.Add(pair.Key, pair.Value.ToImmutable());
        }

        var paths = ProjectGraph.RebuildPaths(entities, rootId);
        return new ProjectGraph(
            FormatId,
            FormatVersion,
            AdapterVersion,
            rootId,
            entities,
            paths,
            _source,
            null,
            _advisories.ToArray(),
            new HashSet<EntityId>(_externalReferences));
    }

    private static MutableEntity FromEntity(ProjectEntity entity)
    {
        var mutable = new MutableEntity(
            entity.Id,
            entity.Kind,
            entity.Parent,
            entity.Name,
            entity.Locator,
            entity.NativeDigest,
            entity.IsOpaque);
        foreach (var childId in entity.Children)
        {
            mutable.Children.Add(childId);
        }

        foreach (var pair in entity.Fields)
        {
            mutable.Fields[pair.Key] = pair.Value;
        }

        return mutable;
    }

    private MutableEntity GetEntity(EntityId id)
    {
        return _entities.TryGetValue(id, out var entity)
            ? entity
            : throw new InvalidOperationException($"Entity '{id}' is not registered.");
    }
    private void ValidateStructure()
    {
        foreach (var entity in _entities.Values)
        {
            if (entity.Parent is { } parentId)
            {
                if (!_entities.TryGetValue(parentId, out var parent))
                {
                    throw new InvalidOperationException($"Entity '{entity.Id}' references missing parent '{parentId}'.");
                }

                if (!parent.Children.Contains(entity.Id))
                {
                    throw new InvalidOperationException($"Parent '{parentId}' does not list child '{entity.Id}'.");
                }
            }

            var seenChildren = new HashSet<EntityId>();
            foreach (var childId in entity.Children)
            {
                if (!seenChildren.Add(childId))
                {
                    throw new InvalidOperationException($"Entity '{entity.Id}' lists duplicate child '{childId}'.");
                }

                if (!_entities.TryGetValue(childId, out var child))
                {
                    throw new InvalidOperationException($"Entity '{entity.Id}' references missing child '{childId}'.");
                }

                if (child.Parent != entity.Id)
                {
                    var declared = child.Parent?.ToString() ?? "<none>";
                    throw new InvalidOperationException(
                        $"Child '{childId}' of '{entity.Id}' declares parent '{declared}'.");
                }
            }

            foreach (var pair in entity.Fields)
            {
                if (pair.Value is ReferenceFieldValue reference
                    && !_entities.ContainsKey(reference.Target)
                    && !_externalReferences.Contains(reference.Target))
                {
                    throw new InvalidOperationException(
                        $"Entity '{entity.Id}' field '{pair.Key}' references missing entity '{reference.Target}'.");
                }
            }
        }
    }

    private EntityId ResolveRoot()
    {
        var roots = new List<EntityId>();
        foreach (var entity in _entities.Values)
        {
            if (entity.Parent is null)
            {
                roots.Add(entity.Id);
            }
        }

        if (roots.Count != 1)
        {
            var listed = roots.Count == 0 ? "<none>" : string.Join(", ", roots);
            throw new InvalidOperationException($"Project graph must have exactly one root entity; found {roots.Count}: {listed}.");
        }

        var rootId = roots[0];
        if (_explicitRootId is { } explicitRoot && explicitRoot != rootId)
        {
            throw new InvalidOperationException($"Explicit root '{explicitRoot}' is not the graph root '{rootId}'.");
        }

        return rootId;
    }
    private sealed class MutableEntity
    {
        public MutableEntity(
            EntityId id,
            EntityKind kind,
            EntityId? parent,
            string? name,
            NativeLocator? locator,
            ContentHash nativeDigest,
            bool isOpaque)
        {
            Id = id;
            Kind = kind;
            Parent = parent;
            Name = name;
            Locator = locator;
            NativeDigest = nativeDigest;
            IsOpaque = isOpaque;
        }

        public EntityId Id { get; }

        public EntityKind Kind { get; }

        public EntityId? Parent { get; }

        public string? Name { get; }

        public NativeLocator? Locator { get; }

        public ContentHash NativeDigest { get; }

        public bool IsOpaque { get; }

        public List<EntityId> Children { get; } = [];

        public Dictionary<string, FieldValue> Fields { get; } = new(StringComparer.Ordinal);

        public ProjectEntity ToImmutable()
        {
            return new ProjectEntity(
                Id,
                Kind,
                Parent,
                Name,
                Children.ToArray(),
                new Dictionary<string, FieldValue>(Fields, StringComparer.Ordinal),
                Locator,
                NativeDigest,
                IsOpaque);
        }
    }
}
