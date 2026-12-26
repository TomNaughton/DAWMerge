using System.Globalization;
using ConflictResolutionEngine.Core.Abstractions;
using ConflictResolutionEngine.Core.Model;
using ConflictResolutionEngine.Native.Text;

namespace ConflictResolutionEngine.Formats.DawProject;

/// <summary>
/// Lifts a decoded DAWproject archive into the format-independent <see cref="ProjectGraph"/>:
/// project/transport fields, nested tracks with channels and mixer fields, builtin instruments and
/// plugin devices (opaque state blobs read from ZIP entries), typed parameters and their automation
/// points, clips with notes/audio/warps, scenes and markers. Anything not lifted stays protected by
/// <see cref="DawProjectNativeDigest"/>.
/// </summary>
public static class DawProjectLifter
{
    public static ProjectGraph Lift(ZipProjectDocument document, LiftOptions options, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(options);
        cancellationToken.ThrowIfCancellationRequested();
        return new Lifter(document, options.ComputeNativeDigests).Run(cancellationToken);
    }

    private sealed class Lifter
    {
        private const string IdentityFallbackCode = "dp.identity.fallback";
        private const string StateExternalCode = "dp.state.external";
        private const string SceneOpaqueCode = "dp.scene.opaque";
        private const string DeviceUnknownCode = "dp.device.unknown";

        private static readonly EntityId SessionId = new(EntityKind.Session, DawProjectSchema.SessionEntityId);
        private static readonly string[] PointElementNames =
            ["RealPoint", "BoolPoint", "EnumPoint", "IntegerPoint", "TimeSignaturePoint", "Point"];

        private readonly ZipProjectDocument _document;
        private readonly bool _computeDigests;
        private readonly XmlElementNode _root;
        private readonly DawProjectXmlIndex _index;
        private readonly List<LiftedEntity> _entities = [];
        private readonly Dictionary<EntityId, LiftedEntity> _byId = [];
        private readonly Dictionary<string, LiftedEntity> _tracksByRawId = new(StringComparer.Ordinal);
        private readonly HashSet<XmlElementNode> _liftedElements = [];
        private readonly List<GraphAdvisory> _advisories = [];
        private readonly string _formatVersion;
        private int _trackOrdinal;
        private int _clipOrdinal;

        public Lifter(ZipProjectDocument document, bool computeDigests)
        {
            _document = document;
            _computeDigests = computeDigests;
            var entry = document.TryGetEntry(ZipProjectDocument.ProjectXmlEntryName);
            if (entry?.Xml is null)
            {
                throw new FormatException("DAWproject archive has no project.xml entry.");
            }

            _root = entry.Xml.Root;
            if (!string.Equals(_root.Name, "Project", StringComparison.Ordinal))
            {
                throw new FormatException($"DAWproject root must be <Project>, found <{_root.Name}>.");
            }

            _index = new DawProjectXmlIndex(_root);
            _formatVersion = _root.GetAttribute("version") ?? string.Empty;
        }

        public ProjectGraph Run(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var session = new LiftedEntity(SessionId, EntityKind.Session, null, null, _root, isOpaque: false);
            Register(session);
            LiftFields(session, EntityKind.Session, cancellationToken);
            LiftStructure(session, cancellationToken);
            LiftArrangementClips(cancellationToken);
            LiftScenes(session, cancellationToken);
            LiftMarkers(session, cancellationToken);
            SortChildren();
            ComputeDigests();
            return Build(session);
        }

        private void LiftFields(LiftedEntity entity, EntityKind kind, CancellationToken cancellationToken)
        {
            foreach (var fieldName in DawProjectSchema.FieldOrder(kind))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (DawProjectSchema.TryReadField(_index, _document, entity.Element, kind, fieldName, out var value, out _)
                    && value is not null)
                {
                    entity.SetField(fieldName, value);
                }
            }

            if (kind == EntityKind.Clip)
            {
                foreach (var warpField in DawProjectSchema.EnumerateWarpFieldNames(entity.Element))
                {
                    if (DawProjectSchema.TryReadField(_index, _document, entity.Element, kind, warpField, out var warpValue, out _)
                        && warpValue is not null)
                    {
                        entity.SetField(warpField, warpValue);
                    }
                }
            }
        }

        private void SortChildren()
        {
            foreach (var entity in _entities)
            {
                entity.Children.Sort((left, right) =>
                    _byId[left].Element.Start.CompareTo(_byId[right].Element.Start));
            }
        }

        private void LiftStructure(LiftedEntity session, CancellationToken cancellationToken)
        {
            var structure = DawProjectSchema.Child(_root, "Structure");
            if (structure is null)
            {
                return;
            }

            foreach (var child in structure.ChildElements)
            {
                if (string.Equals(child.Name, "Track", StringComparison.Ordinal))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var trackId = LiftTrack(child, session, cancellationToken);
                    session.AddChild(trackId);
                }
            }
        }

        private EntityId LiftTrack(XmlElementNode trackElement, LiftedEntity parent, CancellationToken cancellationToken)
        {
            var ordinal = _trackOrdinal++;
            var rawId = trackElement.GetAttribute("id");
            var name = trackElement.GetAttribute("name");
            EntityId id;
            var missingId = string.IsNullOrEmpty(rawId);
            if (!missingId)
            {
                id = new EntityId(EntityKind.Track, "dp:" + rawId);
            }
            else
            {
                var hash = NaturalKey(_index.PathOf(trackElement) + "|" + ordinal.ToString(CultureInfo.InvariantCulture));
                id = new EntityId(EntityKind.Track, "~n:track:" + hash);
                AddAdvisory(IdentityFallbackCode, $"Track '{name ?? "<unnamed>"}' has no id; using natural key '{id.LocalId}'.", id);
            }

            var track = new LiftedEntity(id, EntityKind.Track, parent.Id, name, trackElement, isOpaque: missingId);
            Register(track);
            LiftFields(track, EntityKind.Track, cancellationToken);

            if (!missingId)
            {
                _tracksByRawId[rawId!] = track;
            }

            var deviceOrdinal = 0;
            var parameterOrdinal = new Dictionary<EntityId, int>();
            var channel = DawProjectSchema.Child(trackElement, "Channel");
            var devices = channel is null ? null : DawProjectSchema.Child(channel, "Devices");
            if (devices is not null)
            {
                foreach (var deviceElement in devices.ChildElements)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var deviceId = LiftDevice(deviceElement, track, deviceOrdinal++, parameterOrdinal, cancellationToken);
                    track.AddChild(deviceId);
                }
            }

            foreach (var child in trackElement.ChildElements)
            {
                if (string.Equals(child.Name, "Track", StringComparison.Ordinal))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var nestedId = LiftTrack(child, track, cancellationToken);
                    track.AddChild(nestedId);
                }
            }

            return id;
        }

        private EntityId LiftDevice(
            XmlElementNode deviceElement,
            LiftedEntity track,
            int ordinal,
            Dictionary<EntityId, int> parameterOrdinal,
            CancellationToken cancellationToken)
        {
            var kindName = deviceElement.Name;
            var rawId = deviceElement.GetAttribute("id");
            var isPlugin = DawProjectSchema.IsPluginElement(kindName);
            var isBuiltin = DawProjectSchema.IsBuiltinDeviceElement(kindName);
            var isKnown = isPlugin || isBuiltin;
            var missingId = string.IsNullOrEmpty(rawId);
            EntityId id;
            if (!missingId)
            {
                id = new EntityId(EntityKind.Device, "dp:" + rawId);
            }
            else
            {
                var seed = kindName + "|" + track.Id.LocalId + "|" + ordinal.ToString(CultureInfo.InvariantCulture);
                id = new EntityId(EntityKind.Device, "~n:device:" + NaturalKey(seed));
                AddAdvisory(IdentityFallbackCode, $"Device '{kindName}' has no id; using natural key '{id.LocalId}'.", id);
            }

            var name = deviceElement.GetAttribute("deviceName") ?? deviceElement.GetAttribute("name");
            var device = new LiftedEntity(id, EntityKind.Device, track.Id, name, deviceElement, isOpaque: missingId || !isKnown);
            Register(device);
            if (!isKnown)
            {
                AddAdvisory(DeviceUnknownCode, $"Device element '<{kindName}>' is not a known DAWproject device type.", id);
                return id;
            }

            LiftFields(device, EntityKind.Device, cancellationToken);
            if (isPlugin)
            {
                var extraction = DawProjectPluginStateExtractor.Extract(deviceElement, _document);
                if (extraction is { IsOpaque: true })
                {
                    device.IsOpaque = true;
                    AddAdvisory(
                        StateExternalCode,
                        extraction.Reason ?? "plugin state is opaque",
                        id);
                }
            }

            var parameters = DawProjectSchema.Child(deviceElement, "Parameters");
            if (parameters is not null)
            {
                foreach (var parameterElement in parameters.ChildElements)
                {
                    if (!DawProjectSchema.IsParameterElement(parameterElement.Name))
                    {
                        continue;
                    }

                    cancellationToken.ThrowIfCancellationRequested();
                    parameterOrdinal.TryGetValue(id, out var parameterIndex);
                    parameterOrdinal[id] = parameterIndex + 1;
                    var parameterId = LiftParameter(parameterElement, device, parameterIndex, cancellationToken);
                    device.AddChild(parameterId);
                }
            }

            return id;
        }

        private EntityId LiftParameter(
            XmlElementNode parameterElement,
            LiftedEntity device,
            int ordinal,
            CancellationToken cancellationToken)
        {
            var rawId = parameterElement.GetAttribute("id");
            var missingId = string.IsNullOrEmpty(rawId);
            EntityId id;
            if (!missingId)
            {
                id = new EntityId(EntityKind.DeviceParameter, "dp:" + rawId);
            }
            else
            {
                var seed = parameterElement.Name + "|" + device.Id.LocalId + "|" + ordinal.ToString(CultureInfo.InvariantCulture);
                id = new EntityId(EntityKind.DeviceParameter, "~n:parameter:" + NaturalKey(seed));
                AddAdvisory(
                    IdentityFallbackCode,
                    $"Parameter '{parameterElement.GetAttribute("name") ?? parameterElement.Name}' has no id; using natural key '{id.LocalId}'.",
                    id);
            }

            var name = parameterElement.GetAttribute("name");
            var parameter = new LiftedEntity(id, EntityKind.DeviceParameter, device.Id, name, parameterElement, isOpaque: missingId);
            Register(parameter);
            LiftFields(parameter, EntityKind.DeviceParameter, cancellationToken);
            LiftPoints(parameterElement, parameter, cancellationToken);
            return id;
        }

        private void LiftPoints(XmlElementNode parameterElement, LiftedEntity parameter, CancellationToken cancellationToken)
        {
            var points = DawProjectSchema.Child(parameterElement, "Points");
            if (points is null)
            {
                return;
            }

            var usedIds = new HashSet<EntityId>();
            var ordinal = 0;
            foreach (var point in points.ChildElements)
            {
                if (!IsPointElement(point.Name))
                {
                    continue;
                }

                var timeRaw = point.GetAttribute("time");
                if (string.IsNullOrEmpty(timeRaw))
                {
                    ordinal++;
                    continue;
                }

                cancellationToken.ThrowIfCancellationRequested();
                var timeKey = CanonicalTime(timeRaw);
                var baseLocal = parameter.Id.LocalId + ":pt:" + timeKey;
                var id = new EntityId(EntityKind.AutomationEvent, baseLocal);
                if (!usedIds.Add(id))
                {
                    id = new EntityId(
                        EntityKind.AutomationEvent,
                        baseLocal + ":" + ordinal.ToString(CultureInfo.InvariantCulture));
                    usedIds.Add(id);
                }

                var automationEvent = new LiftedEntity(id, EntityKind.AutomationEvent, parameter.Id, null, point, isOpaque: false);
                Register(automationEvent);
                LiftFields(automationEvent, EntityKind.AutomationEvent, cancellationToken);
                parameter.AddChild(id);
                ordinal++;
            }
        }

        private void LiftArrangementClips(CancellationToken cancellationToken)
        {
            var arrangement = DawProjectSchema.Child(_root, "Arrangement");
            if (arrangement is null)
            {
                return;
            }

            foreach (var lanes in DawProjectXmlIndex.Descendants(arrangement))
            {
                if (!string.Equals(lanes.Name, "Lanes", StringComparison.Ordinal))
                {
                    continue;
                }

                var rawTrack = lanes.GetAttribute("track");
                if (string.IsNullOrEmpty(rawTrack) || !_tracksByRawId.TryGetValue(rawTrack, out var track))
                {
                    continue;
                }

                foreach (var clipElement in CollectClipElements(lanes))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var clipId = LiftClip(clipElement, track, cancellationToken);
                    track.AddChild(clipId);
                }
            }
        }

        private static List<XmlElementNode> CollectClipElements(XmlElementNode root)
        {
            var clips = new List<XmlElementNode>();
            Collect(root, clips);
            return clips;

            static void Collect(XmlElementNode parent, List<XmlElementNode> target)
            {
                foreach (var child in parent.ChildElements)
                {
                    if (string.Equals(child.Name, "Clip", StringComparison.Ordinal))
                    {
                        target.Add(child);
                    }

                    Collect(child, target);
                }
            }
        }

        private EntityId LiftClip(XmlElementNode clipElement, LiftedEntity track, CancellationToken cancellationToken)
        {
            var ordinal = _clipOrdinal++;
            var rawId = clipElement.GetAttribute("id");
            var name = clipElement.GetAttribute("name");
            EntityId id;
            var missingId = string.IsNullOrEmpty(rawId);
            if (!missingId)
            {
                id = new EntityId(EntityKind.Clip, "dp:" + rawId);
            }
            else
            {
                var time = clipElement.GetAttribute("time") ?? string.Empty;
                var seed = track.Id.LocalId + "|" + time + "|" + ordinal.ToString(CultureInfo.InvariantCulture);
                id = new EntityId(EntityKind.Clip, "~n:clip:" + track.Id.LocalId + ":" + NaturalKey(seed));
                AddAdvisory(IdentityFallbackCode, $"Clip '{name ?? "<unnamed>"}' has no id; using natural key '{id.LocalId}'.", id);
            }

            var clip = new LiftedEntity(id, EntityKind.Clip, track.Id, name, clipElement, isOpaque: missingId);
            Register(clip);
            LiftFields(clip, EntityKind.Clip, cancellationToken);
            LiftNotes(clipElement, clip, cancellationToken);
            return id;
        }

        private void LiftNotes(XmlElementNode clipElement, LiftedEntity clip, CancellationToken cancellationToken)
        {
            var notes = DawProjectSchema.Child(clipElement, "Notes");
            if (notes is null)
            {
                return;
            }

            var usedIds = new HashSet<EntityId>();
            var ordinal = 0;
            foreach (var noteElement in notes.ChildElements)
            {
                if (!string.Equals(noteElement.Name, "Note", StringComparison.Ordinal))
                {
                    continue;
                }

                cancellationToken.ThrowIfCancellationRequested();
                var channel = noteElement.GetAttribute("channel") ?? string.Empty;
                var key = noteElement.GetAttribute("key") ?? string.Empty;
                var time = noteElement.GetAttribute("time") ?? string.Empty;
                var duration = noteElement.GetAttribute("duration") ?? string.Empty;
                var vel = noteElement.GetAttribute("vel") ?? string.Empty;
                var seed = channel + "|" + key + "|" + time + "|" + duration + "|" + vel;
                var baseLocal = "~n:note:" + clip.Id.LocalId + ":" + NaturalKey(seed);
                var id = new EntityId(EntityKind.MidiNote, baseLocal);
                if (!usedIds.Add(id))
                {
                    id = new EntityId(EntityKind.MidiNote, baseLocal + ":" + ordinal.ToString(CultureInfo.InvariantCulture));
                    usedIds.Add(id);
                }

                var note = new LiftedEntity(id, EntityKind.MidiNote, clip.Id, null, noteElement, isOpaque: false);
                Register(note);
                LiftFields(note, EntityKind.MidiNote, cancellationToken);
                clip.AddChild(id);
                ordinal++;
            }
        }

        private void LiftScenes(LiftedEntity session, CancellationToken cancellationToken)
        {
            var scenes = DawProjectSchema.Child(_root, "Scenes");
            if (scenes is null)
            {
                return;
            }

            var ordinal = 0;
            foreach (var sceneElement in scenes.ChildElements)
            {
                if (!string.Equals(sceneElement.Name, "Scene", StringComparison.Ordinal))
                {
                    continue;
                }

                cancellationToken.ThrowIfCancellationRequested();
                var rawId = sceneElement.GetAttribute("id");
                var name = sceneElement.GetAttribute("name");
                var missingId = string.IsNullOrEmpty(rawId);
                EntityId id;
                if (!missingId)
                {
                    id = new EntityId(EntityKind.Scene, "dp:" + rawId);
                }
                else
                {
                    var seed = (name ?? string.Empty) + "|" + ordinal.ToString(CultureInfo.InvariantCulture);
                    id = new EntityId(EntityKind.Scene, "~n:scene:" + NaturalKey(seed));
                    AddAdvisory(IdentityFallbackCode, $"Scene '{name ?? "<unnamed>"}' has no id; using natural key '{id.LocalId}'.", id);
                }

                var hasNestedContent = sceneElement.ChildElements.Any();
                var entity = new LiftedEntity(id, EntityKind.Scene, session.Id, name, sceneElement, isOpaque: missingId || hasNestedContent);
                Register(entity);
                LiftFields(entity, EntityKind.Scene, cancellationToken);
                if (hasNestedContent)
                {
                    AddAdvisory(SceneOpaqueCode, $"Scene '{name ?? id.LocalId}' contains nested content covered only by the scene digest.", id);
                }

                session.AddChild(id);
                ordinal++;
            }
        }

        private void LiftMarkers(LiftedEntity session, CancellationToken cancellationToken)
        {
            var container = FindMarkersContainer();
            if (container is null)
            {
                return;
            }

            var usedIds = new HashSet<EntityId>();
            var ordinal = 0;
            foreach (var markerElement in container.ChildElements)
            {
                if (!string.Equals(markerElement.Name, "Marker", StringComparison.Ordinal))
                {
                    continue;
                }

                cancellationToken.ThrowIfCancellationRequested();
                var rawId = markerElement.GetAttribute("id");
                var name = markerElement.GetAttribute("name");
                var time = markerElement.GetAttribute("time");
                var missingId = string.IsNullOrEmpty(rawId);
                EntityId id;
                if (!missingId)
                {
                    id = new EntityId(EntityKind.Locator, "dp:" + rawId);
                }
                else
                {
                    var baseLocal = "~n:marker:" + NaturalKey((name ?? string.Empty) + "|" + (time ?? string.Empty));
                    id = new EntityId(EntityKind.Locator, baseLocal);
                    if (!usedIds.Add(id))
                    {
                        id = new EntityId(
                            EntityKind.Locator,
                            baseLocal + ":" + ordinal.ToString(CultureInfo.InvariantCulture));
                        usedIds.Add(id);
                    }

                    AddAdvisory(IdentityFallbackCode, $"Marker '{name ?? "<unnamed>"}' has no id; using natural key '{id.LocalId}'.", id);
                }

                var entity = new LiftedEntity(id, EntityKind.Locator, session.Id, name, markerElement, isOpaque: missingId);
                Register(entity);
                LiftFields(entity, EntityKind.Locator, cancellationToken);
                session.AddChild(id);
                ordinal++;
            }
        }

        private XmlElementNode? FindMarkersContainer()
        {
            foreach (var element in DawProjectXmlIndex.Descendants(_root))
            {
                if (string.Equals(element.Name, "Markers", StringComparison.Ordinal)
                    || string.Equals(element.Name, "markers", StringComparison.Ordinal))
                {
                    return element;
                }
            }

            return null;
        }

        private void ComputeDigests()
        {
            foreach (var entity in _entities)
            {
                if (!_computeDigests)
                {
                    entity.Digest = ContentHash.Of(ReadOnlySpan<byte>.Empty);
                    continue;
                }

                var dropCosmetic = entity.Kind
                    is EntityKind.Track or EntityKind.Device or EntityKind.Clip or EntityKind.Scene;
                entity.Digest = DawProjectNativeDigest.Compute(entity.Element, _liftedElements, dropCosmetic);
            }
        }

        private ProjectGraph Build(LiftedEntity session)
        {
            var builder = new ProjectGraphBuilder(DawProjectSchema.FormatId, _formatVersion, DawProjectSchema.AdapterVersion)
                .WithRoot(session.Id);
            foreach (var entity in _entities)
            {
                builder.AddEntity(
                    entity.Id,
                    entity.Kind,
                    entity.Parent,
                    entity.Name,
                    CreateLocator(entity),
                    entity.Digest,
                    entity.IsOpaque);
            }

            foreach (var entity in _entities)
            {
                foreach (var pair in entity.Fields)
                {
                    builder.SetField(entity.Id, pair.Key, pair.Value);
                }

                foreach (var child in entity.Children)
                {
                    builder.AddChild(entity.Id, child);
                }
            }

            foreach (var advisory in _advisories)
            {
                builder.AddAdvisory(advisory);
            }

            return builder.Build();
        }

        private void Register(LiftedEntity entity)
        {
            if (_byId.ContainsKey(entity.Id))
            {
                throw new FormatException($"Duplicate DAWproject entity id '{entity.Id}'.");
            }

            _entities.Add(entity);
            _byId.Add(entity.Id, entity);
            _liftedElements.Add(entity.Element);
        }

        private NativeLocator CreateLocator(LiftedEntity entity)
        {
            return new NativeLocator(
                ZipProjectDocument.ProjectXmlStreamId,
                _index.PathOf(entity.Element),
                null,
                entity.Element.Start,
                entity.Element.Length);
        }

        private void AddAdvisory(string code, string message, EntityId? entity)
        {
            _advisories.Add(new GraphAdvisory(code, message, entity));
        }

        private static string NaturalKey(string seed)
        {
            return ContentHash.OfString(seed).ShortHex;
        }

        private static string CanonicalTime(string raw)
        {
            return double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
                ? value.ToString("R", CultureInfo.InvariantCulture)
                : raw.Trim();
        }

        private static bool IsPointElement(string elementName)
        {
            foreach (var candidate in PointElementNames)
            {
                if (string.Equals(candidate, elementName, StringComparison.Ordinal))
                {
                    return true;
                }
            }

            return false;
        }

        private sealed class LiftedEntity
        {
            public LiftedEntity(
                EntityId id,
                EntityKind kind,
                EntityId? parent,
                string? name,
                XmlElementNode element,
                bool isOpaque)
            {
                Id = id;
                Kind = kind;
                Parent = parent;
                Name = name;
                Element = element;
                IsOpaque = isOpaque;
            }

            public EntityId Id { get; }

            public EntityKind Kind { get; }

            public EntityId? Parent { get; }

            public string? Name { get; }

            public XmlElementNode Element { get; }

            public bool IsOpaque { get; set; }

            public List<KeyValuePair<string, FieldValue>> Fields { get; } = [];

            public List<EntityId> Children { get; } = [];

            public ContentHash Digest { get; set; }

            public void SetField(string name, FieldValue value)
            {
                for (var index = 0; index < Fields.Count; index++)
                {
                    if (string.Equals(Fields[index].Key, name, StringComparison.Ordinal))
                    {
                        Fields[index] = new KeyValuePair<string, FieldValue>(name, value);
                        return;
                    }
                }

                Fields.Add(new KeyValuePair<string, FieldValue>(name, value));
            }

            public void AddChild(EntityId child)
            {
                Children.Add(child);
            }
        }
    }
}
