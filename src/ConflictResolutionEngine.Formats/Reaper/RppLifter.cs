using System.Globalization;
using ConflictResolutionEngine.Core.Abstractions;
using ConflictResolutionEngine.Core.Model;
using ConflictResolutionEngine.Native.Text;

namespace ConflictResolutionEngine.Formats.Reaper;

/// <summary>
/// Lifts a decoded REAPER <c>.rpp</c> chunk document into the format-independent
/// <see cref="ProjectGraph"/>: project fields, tracks (folder nesting via nested <c>&lt;TRACK&gt;</c>
/// chunks), FX slot devices with opaque base64 state blobs, items/takes, MIDI notes, and automation
/// envelopes/points. Anything not lifted stays protected by <see cref="RppNativeDigest"/>.
/// Seconds⇄beats conversions: REAPER item and envelope times are project seconds; MIDI event ticks
/// are converted to seconds with the project tempo (<c>TEMPO</c> or first <c>TEMPOENVEX</c> point)
/// and the <c>HASDATA</c> ticks-per-quarter value at lift time.
/// </summary>
public static class RppLifter
{
    public static ProjectGraph Lift(LosslessChunkDocument document, LiftOptions options, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(options);
        cancellationToken.ThrowIfCancellationRequested();
        return new Lifter(document, options.ComputeNativeDigests).Run(cancellationToken);
    }

    private sealed class Lifter
    {
        private const string IdentityFallbackCode = "rpp.identity.fallback";
        private const string SchemaMissingCode = "rpp.schema.missing";
        private const string MidiUnparsedCode = "rpp.midi.unparsed";

        private readonly LosslessChunkDocument _document;
        private readonly bool _computeDigests;
        private readonly RppChunkNode _project;
        private readonly Dictionary<RppNode, string> _paths = [];
        private readonly List<LiftedEntity> _entities = [];
        private readonly Dictionary<EntityId, LiftedEntity> _byId = [];
        private readonly Dictionary<EntityId, HashSet<RppNode>> _exclusions = [];
        private readonly List<GraphAdvisory> _advisories = [];
        private int _trackOrdinal;
        private double _tempo = 120.0;

        public Lifter(LosslessChunkDocument document, bool computeDigests)
        {
            _document = document;
            _computeDigests = computeDigests;
            _project = document.Nodes
                .OfType<RppChunkNode>()
                .FirstOrDefault(static chunk => string.Equals(chunk.Token, "REAPER_PROJECT", StringComparison.Ordinal))
                ?? throw new FormatException("RPP document does not contain a <REAPER_PROJECT> chunk.");
            IndexNodes(document.Nodes, string.Empty);
        }

        public ProjectGraph Run(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var sessionId = new EntityId(EntityKind.Session, RppSchema.SessionEntityId);
            var session = CreateEntity(sessionId, EntityKind.Session, null, _project, isOpaque: false);
            LiftChunkFields(session, _project, cancellationToken);
            foreach (var pair in session.Fields)
            {
                if (string.Equals(pair.Key, "tempo", StringComparison.Ordinal)
                    && pair.Value is NumberFieldValue tempo
                    && tempo.Value > 0.0)
                {
                    _tempo = tempo.Value;
                }
            }

            LiftProjectTracks(session, cancellationToken);
            ComputeDigests();
            return Build(session);
        }

        private void IndexNodes(IReadOnlyList<RppNode> nodes, string parentPath)
        {
            for (var index = 0; index < nodes.Count; index++)
            {
                var node = nodes[index];
                var path = parentPath.Length == 0
                    ? index.ToString(CultureInfo.InvariantCulture)
                    : string.Create(CultureInfo.InvariantCulture, $"{parentPath}/{index}");
                _paths[node] = path;
                if (node is RppChunkNode chunk)
                {
                    IndexNodes(chunk.Children, path);
                }
            }
        }

        private LiftedEntity CreateEntity(EntityId id, EntityKind kind, EntityId? parent, RppNode primary, bool isOpaque)
        {
            if (_byId.ContainsKey(id))
            {
                throw new FormatException($"Duplicate RPP entity id '{id}'.");
            }

            var entity = new LiftedEntity(id, kind, parent, primary, isOpaque);
            entity.DigestNodes.Add(primary);
            _entities.Add(entity);
            _byId.Add(id, entity);
            return entity;
        }

        private void AddExclusion(EntityId owner, RppNode node)
        {
            if (!_exclusions.TryGetValue(owner, out var excluded))
            {
                excluded = [];
                _exclusions.Add(owner, excluded);
            }

            excluded.Add(node);
        }

        private void AddExclusionRange(EntityId owner, IEnumerable<RppNode> nodes)
        {
            foreach (var node in nodes)
            {
                AddExclusion(owner, node);
            }
        }

        private void AddAdvisory(string code, string message, EntityId? entity)
        {
            _advisories.Add(new GraphAdvisory(code, message, entity));
        }

        private static void AppendChildren(LiftedEntity entity, List<(int Start, EntityId Id)> children)
        {
            children.Sort(static (left, right) => left.Start.CompareTo(right.Start));
            foreach (var child in children)
            {
                entity.Children.Add(child.Id);
            }
        }

        private static string NaturalKey(string kind, string name, int ordinal)
        {
            return ContentHash.OfString(string.Create(CultureInfo.InvariantCulture, $"{kind}|{name}|{ordinal}")).ShortHex;
        }

        private static string FormatDouble(double value)
        {
            return value.ToString("R", CultureInfo.InvariantCulture);
        }

        private static string CanonicalTime(string raw)
        {
            return double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
                ? value.ToString("R", CultureInfo.InvariantCulture)
                : raw.Trim();
        }

        private static string? ReadStructParamText(RppChunkNode chunk, string token, int index)
        {
            var structure = chunk.FindStruct(token);
            return structure is not null && structure.Params.Count > index ? structure.Params[index] : null;
        }

        private static string? ReadStructParamGuid(RppChunkNode chunk, string token)
        {
            return RppGuid.Normalize(ReadStructParamText(chunk, token, 0));
        }

        private static RppStructNode? FindLastStruct(IReadOnlyList<RppNode> nodes, string token)
        {
            for (var index = nodes.Count - 1; index >= 0; index--)
            {
                if (nodes[index] is RppStructNode structure && string.Equals(structure.Token, token, StringComparison.Ordinal))
                {
                    return structure;
                }
            }

            return null;
        }

        private void LiftChunkFields(LiftedEntity entity, RppChunkNode chunk, CancellationToken cancellationToken)
        {
            foreach (var fieldName in RppSchema.FieldOrder(entity.Kind))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var binding = RppSchema.GetFieldBinding(entity.Kind, fieldName);
                if (binding is null)
                {
                    continue;
                }

                switch (binding.Kind)
                {
                    case RppBindingKind.Derived:
                    case RppBindingKind.MidiNote:
                    case RppBindingKind.BlobPayload:
                    case RppBindingKind.SiblingStructParam:
                    case RppBindingKind.StructParam:
                        continue;
                    case RppBindingKind.FirstPointParam when string.Equals(fieldName, "timeSignature", StringComparison.Ordinal):
                        if (TryReadTimeSignature(chunk, out var signature))
                        {
                            entity.SetField(fieldName, new TextFieldValue(signature));
                        }

                        continue;
                }

                if (RppSchema.TryReadField(chunk, binding, out var value, out var error) && value is not null)
                {
                    entity.SetField(fieldName, value);
                }
                else if (!binding.Optional)
                {
                    AddAdvisory(SchemaMissingCode, $"Field '{fieldName}' on '{entity.Id}' could not be read: {error}.", entity.Id);
                }
            }
        }

        private static void LiftStructFields(LiftedEntity entity, RppStructNode structure)
        {
            foreach (var fieldName in RppSchema.FieldOrder(entity.Kind))
            {
                var binding = RppSchema.GetFieldBinding(entity.Kind, fieldName);
                if (binding is null || binding.Kind != RppBindingKind.StructParam)
                {
                    continue;
                }

                if (RppSchema.TryReadStructField(structure, binding, out var value, out _) && value is not null)
                {
                    entity.SetField(fieldName, value);
                }
            }
        }

        private static bool TryReadTimeSignature(RppChunkNode chunk, out string signature)
        {
            signature = string.Empty;
            var envelope = RppSchema.FindChildChunk(chunk, "TEMPOENVEX", null);
            var point = envelope?.ChildStructs.FirstOrDefault(static item => string.Equals(item.Token, "PT", StringComparison.Ordinal));
            if (point is null)
            {
                return false;
            }

            var numerator = point.Params.Count > 3 ? point.Params[3] : "4";
            var denominator = point.Params.Count > 4 ? point.Params[4] : "4";
            signature = numerator + "/" + denominator;
            return true;
        }

        private void LiftProjectTracks(LiftedEntity session, CancellationToken cancellationToken)
        {
            var children = new List<(int Start, EntityId Id)>();
            foreach (var trackChunk in _project.ChildChunks)
            {
                if (!string.Equals(trackChunk.Token, "TRACK", StringComparison.Ordinal))
                {
                    continue;
                }

                cancellationToken.ThrowIfCancellationRequested();
                var id = LiftTrack(trackChunk, session.Id, cancellationToken);
                children.Add((trackChunk.Start, id));
                AddExclusion(session.Id, trackChunk);
            }

            AppendChildren(session, children);
        }

        private EntityId LiftTrack(RppChunkNode trackChunk, EntityId parentId, CancellationToken cancellationToken)
        {
            var ordinal = _trackOrdinal++;
            var name = ReadStructParamText(trackChunk, "NAME", 0);
            var guid = trackChunk.HeaderParams.Count > 0 ? RppGuid.Normalize(trackChunk.HeaderParams[0]) : null;
            EntityId id;
            if (guid is not null)
            {
                id = new EntityId(EntityKind.Track, "rpp:track:" + guid);
            }
            else
            {
                var localId = "~n:track:" + NaturalKey("track", name ?? string.Empty, ordinal);
                id = new EntityId(EntityKind.Track, localId);
                AddAdvisory(IdentityFallbackCode, $"Track '{name ?? "<unnamed>"}' has no header GUID; using natural key '{localId}'.", id);
            }

            var track = CreateEntity(id, EntityKind.Track, parentId, trackChunk, isOpaque: false);
            track.Name = string.IsNullOrEmpty(name) ? null : name;
            LiftChunkFields(track, trackChunk, cancellationToken);
            var children = new List<(int Start, EntityId Id)>();
            var fxOrdinal = 0;
            var itemOrdinal = 0;
            var envelopeCounters = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var childChunk in trackChunk.ChildChunks)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (string.Equals(childChunk.Token, "TRACK", StringComparison.Ordinal))
                {
                    var nestedId = LiftTrack(childChunk, track.Id, cancellationToken);
                    children.Add((childChunk.Start, nestedId));
                    AddExclusion(track.Id, childChunk);
                }
                else if (string.Equals(childChunk.Token, "FXCHAIN", StringComparison.Ordinal))
                {
                    children.AddRange(LiftFxChain(childChunk, track, ref fxOrdinal, cancellationToken));
                }
                else if (string.Equals(childChunk.Token, "ITEM", StringComparison.Ordinal))
                {
                    var itemId = LiftItem(childChunk, track, itemOrdinal++, cancellationToken);
                    children.Add((childChunk.Start, itemId));
                    AddExclusion(track.Id, childChunk);
                }
                else if (RppSchema.IsEnvelopeChunkToken(childChunk.Token))
                {
                    envelopeCounters.TryGetValue(childChunk.Token, out var envIndex);
                    envelopeCounters[childChunk.Token] = envIndex + 1;
                    var envId = LiftEnvelope(childChunk, track, RppSchema.EnvelopeKindName(childChunk.Token), envIndex);
                    children.Add((childChunk.Start, envId));
                    AddExclusion(track.Id, childChunk);
                }
            }

            AppendChildren(track, children);
            return id;
        }

        private List<(int Start, EntityId Id)> LiftFxChain(
            RppChunkNode fxChain,
            LiftedEntity track,
            ref int fxOrdinal,
            CancellationToken cancellationToken)
        {
            var devices = new List<(int Start, EntityId Id)>();
            var prefixNodes = new List<RppNode>();
            var children = fxChain.Children;
            var index = 0;
            while (index < children.Count)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var node = children[index];
                if (node is RppChunkNode chunk && !string.Equals(chunk.Token, "PARMENV", StringComparison.Ordinal))
                {
                    var trailingNodes = new List<RppNode>();
                    var next = index + 1;
                    while (next < children.Count)
                    {
                        var candidate = children[next];
                        if (candidate is RppStructNode trailingStruct && RppSchema.IsFxTrailingControlToken(trailingStruct.Token))
                        {
                            trailingNodes.Add(candidate);
                            next++;
                            continue;
                        }

                        if (candidate is RppChunkNode trailingChunk && string.Equals(trailingChunk.Token, "PARMENV", StringComparison.Ordinal))
                        {
                            trailingNodes.Add(candidate);
                            next++;
                            continue;
                        }

                        break;
                    }

                    var slotNodes = new List<RppNode>(prefixNodes.Count + 1 + trailingNodes.Count);
                    slotNodes.AddRange(prefixNodes);
                    slotNodes.Add(chunk);
                    slotNodes.AddRange(trailingNodes);
                    var deviceId = LiftDevice(chunk, prefixNodes, trailingNodes, slotNodes, track, fxOrdinal, cancellationToken);
                    fxOrdinal++;
                    devices.Add((chunk.Start, deviceId));
                    AddExclusionRange(track.Id, slotNodes);
                    prefixNodes = [];
                    index = next;
                    continue;
                }

                prefixNodes.Add(node);
                index++;
            }

            return devices;
        }

        private EntityId LiftDevice(
            RppChunkNode pluginChunk,
            IReadOnlyList<RppNode> prefixNodes,
            IReadOnlyList<RppNode> trailingNodes,
            IReadOnlyList<RppNode> slotNodes,
            LiftedEntity track,
            int fxOrdinal,
            CancellationToken cancellationToken)
        {
            var fxIdStruct = trailingNodes
                .OfType<RppStructNode>()
                .FirstOrDefault(static item => string.Equals(item.Token, "FXID", StringComparison.Ordinal));
            var fxGuid = fxIdStruct is not null && fxIdStruct.Params.Count > 0 ? RppGuid.Normalize(fxIdStruct.Params[0]) : null;
            EntityId id;
            if (fxGuid is not null)
            {
                id = new EntityId(EntityKind.Device, "rpp:fx:" + fxGuid);
            }
            else
            {
                var localId = string.Create(CultureInfo.InvariantCulture, $"~n:fx:{track.Id.LocalId}:{fxOrdinal}");
                id = new EntityId(EntityKind.Device, localId);
                AddAdvisory(IdentityFallbackCode, $"FX slot on '{track.Id.LocalId}' has no FXID GUID; using natural key '{localId}'.", id);
            }

            var pluginName = pluginChunk.HeaderParams.Count > 0 ? pluginChunk.HeaderParams[0] : null;
            var isKnownPlugin = RppSchema.IsPluginChunkToken(pluginChunk.Token);
            var device = CreateEntity(id, EntityKind.Device, track.Id, pluginChunk, isOpaque: !isKnownPlugin);
            device.Name = pluginName;
            device.DigestNodes.Clear();
            device.DigestNodes.AddRange(slotNodes);
            if (!isKnownPlugin)
            {
                return id;
            }

            if (!RppPluginChunkCodec.TryExtract(pluginChunk, out var blob) || blob is null)
            {
                device.IsOpaque = true;
                return id;
            }

            LiftChunkFields(device, pluginChunk, cancellationToken);
            var format = RppSchema.PluginFormatFromHeader(pluginName, pluginChunk.Token);
            if (format is not null)
            {
                device.SetField("plugin.format", new TextFieldValue(format));
            }

            var pluginPath = pluginChunk.HeaderParams.Count > 1 ? pluginChunk.HeaderParams[1] : null;
            if (pluginName is not null)
            {
                device.SetField("plugin.id", new TextFieldValue(pluginName + "|" + (pluginPath ?? string.Empty)));
            }

            var bypass = FindLastStruct(prefixNodes, "BYPASS");
            if (bypass is not null
                && bypass.Params.Count > 0
                && RppSchema.TryConvertParam(bypass.Params[0], RppFieldValueType.Bool, ValueUnit.None, out var bypassed, out _)
                && bypassed is not null)
            {
                device.SetField("bypassed", bypassed);
            }

            device.SetField(
                "plugin.state",
                new BlobFieldValue(
                    ContentHash.Of(blob.Bytes),
                    blob.Bytes.LongLength,
                    "base64",
                    "plugin-state",
                    BuildBlobRawText(pluginChunk)));
            return id;
        }

        private static string BuildBlobRawText(RppChunkNode pluginChunk)
        {
            var lines = new List<string>();
            foreach (var child in pluginChunk.Children)
            {
                var rawLine = child switch
                {
                    RppRawLineNode raw => raw.RawLine,
                    RppStructNode structure => structure.RawLine,
                    _ => null,
                };
                if (rawLine is not null)
                {
                    lines.Add(rawLine.Trim());
                }
            }

            return string.Join("\n", lines);
        }

        private EntityId LiftItem(RppChunkNode itemChunk, LiftedEntity track, int itemOrdinal, CancellationToken cancellationToken)
        {
            var takeName = ReadStructParamText(itemChunk, "NAME", 0);
            var guid = ReadStructParamGuid(itemChunk, "GUID");
            EntityId id;
            if (guid is not null)
            {
                id = new EntityId(EntityKind.Clip, "rpp:item:" + guid);
            }
            else
            {
                var localId = string.Create(CultureInfo.InvariantCulture, $"~n:item:{track.Id.LocalId}:{itemOrdinal}");
                id = new EntityId(EntityKind.Clip, localId);
                AddAdvisory(IdentityFallbackCode, $"Item on '{track.Id.LocalId}' has no GUID; using natural key '{localId}'.", id);
            }

            var clip = CreateEntity(id, EntityKind.Clip, track.Id, itemChunk, isOpaque: false);
            clip.Name = string.IsNullOrEmpty(takeName) ? null : takeName;
            LiftChunkFields(clip, itemChunk, cancellationToken);

            var sourceChunk = RppSchema.FindChildChunk(itemChunk, "SOURCE", null);
            if (sourceChunk is not null && sourceChunk.HeaderParams.Count > 0)
            {
                clip.SetField("sourceType", new TextFieldValue(sourceChunk.HeaderParams[0]));
            }

            var stretchMarkers = CountStretchMarkers(itemChunk);
            clip.SetField("stretchMarkerCount", new NumberFieldValue(stretchMarkers, ValueUnit.None, stretchMarkers.ToString(CultureInfo.InvariantCulture)));
            var hasTakeFx = itemChunk.ChildChunks.Any(static child => string.Equals(child.Token, "TAKEFX", StringComparison.Ordinal));
            clip.SetField("takeFx", new BoolFieldValue(hasTakeFx));

            var midiSource = RppSchema.FindChildChunk(itemChunk, "SOURCE", "MIDI");
            if (midiSource is not null)
            {
                LiftMidiNotes(midiSource, clip, cancellationToken);
            }

            return id;
        }

        private void LiftMidiNotes(RppChunkNode midiSource, LiftedEntity clip, CancellationToken cancellationToken)
        {
            var result = RppMidiCodec.ParseSource(midiSource);
            if (!result.IsParsed)
            {
                clip.IsOpaque = true;
                AddAdvisory(MidiUnparsedCode, $"MIDI source on '{clip.Id.LocalId}' could not be parsed: {result.Error}; notes were not lifted.", clip.Id);
                return;
            }

            var secondsPerTick = 60.0 / (_tempo * result.TicksPerQuarterNote);
            var usedIds = new HashSet<EntityId>();
            foreach (var note in result.Notes)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var baseId = string.Create(CultureInfo.InvariantCulture, $"~n:note:{clip.Id.LocalId}:{note.OnTicks}:{note.Pitch}");
                var entityId = new EntityId(EntityKind.MidiNote, baseId);
                if (!usedIds.Add(entityId))
                {
                    entityId = new EntityId(EntityKind.MidiNote, string.Create(CultureInfo.InvariantCulture, $"{baseId}:{note.Ordinal}"));
                    usedIds.Add(entityId);
                }

                var startSeconds = note.OnTicks * secondsPerTick;
                var durationSeconds = (note.OffTicks - note.OnTicks) * secondsPerTick;
                var noteEntity = CreateEntity(entityId, EntityKind.MidiNote, clip.Id, note.OnLine, isOpaque: false);
                noteEntity.SetField("note.pitch", new NumberFieldValue(note.Pitch, ValueUnit.MidiPitch, note.Pitch.ToString(CultureInfo.InvariantCulture)));
                noteEntity.SetField("note.startSeconds", new NumberFieldValue(startSeconds, ValueUnit.Seconds, FormatDouble(startSeconds)));
                noteEntity.SetField("note.durationSeconds", new NumberFieldValue(durationSeconds, ValueUnit.Seconds, FormatDouble(durationSeconds)));
                noteEntity.SetField("note.velocity", new NumberFieldValue(note.Velocity, ValueUnit.None, note.Velocity.ToString(CultureInfo.InvariantCulture)));
                noteEntity.SetField("note.channel", new NumberFieldValue(note.Channel, ValueUnit.None, note.Channel.ToString(CultureInfo.InvariantCulture)));
                noteEntity.DigestOverride = ContentHash.OfString(RppMidiCodec.CanonicalNoteText(note));
                var end = note.OffLine?.End ?? note.OnLine.End;
                noteEntity.LocatorPathOverride = _paths[midiSource];
                noteEntity.LocatorStart = note.OnLine.Start;
                noteEntity.LocatorLength = end - note.OnLine.Start;
                clip.Children.Add(entityId);
                AddExclusion(clip.Id, note.OnLine);
                if (note.OffLine is not null)
                {
                    AddExclusion(clip.Id, note.OffLine);
                }
            }
        }

        private static int CountStretchMarkers(RppChunkNode itemChunk)
        {
            var chunk = RppSchema.FindChildChunk(itemChunk, "STRETCHMARKERS", null);
            if (chunk is null)
            {
                return 0;
            }

            return chunk.ChildStructs.Count(static item => string.Equals(item.Token, "SM", StringComparison.Ordinal));
        }

        private EntityId LiftEnvelope(RppChunkNode envChunk, LiftedEntity track, string kindName, int envIndex)
        {
            var localId = string.Create(CultureInfo.InvariantCulture, $"rpp:env:{track.Id.LocalId}:{kindName}:{envIndex}");
            var id = new EntityId(EntityKind.AutomationEnvelope, localId);
            var envelope = CreateEntity(id, EntityKind.AutomationEnvelope, track.Id, envChunk, isOpaque: false);
            envelope.SetField("envelope.kind", new TextFieldValue(envChunk.Token));
            var usedIds = new HashSet<EntityId>();
            var events = new List<(int Start, EntityId Id)>();
            var pointOrdinal = 0;
            foreach (var point in envChunk.ChildStructs)
            {
                if (!string.Equals(point.Token, "PT", StringComparison.Ordinal))
                {
                    continue;
                }

                if (point.Params.Count < 2)
                {
                    AddAdvisory(SchemaMissingCode, $"Envelope point on '{id.LocalId}' lacks time/value parameters.", id);
                    pointOrdinal++;
                    continue;
                }

                var timeKey = CanonicalTime(point.Params[0]);
                var baseLocal = string.Create(CultureInfo.InvariantCulture, $"rpp:pt:{id.LocalId}:{timeKey}");
                var eventId = new EntityId(EntityKind.AutomationEvent, baseLocal);
                if (!usedIds.Add(eventId))
                {
                    eventId = new EntityId(EntityKind.AutomationEvent, string.Create(CultureInfo.InvariantCulture, $"{baseLocal}:{pointOrdinal}"));
                    usedIds.Add(eventId);
                }

                var automationEvent = CreateEntity(eventId, EntityKind.AutomationEvent, id, point, isOpaque: false);
                LiftStructFields(automationEvent, point);
                events.Add((point.Start, eventId));
                AddExclusion(id, point);
                pointOrdinal++;
            }

            AppendChildren(envelope, events);
            return id;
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

                if (entity.DigestOverride is { } digestOverride)
                {
                    entity.Digest = digestOverride;
                    continue;
                }

                _exclusions.TryGetValue(entity.Id, out var excluded);
                var maskPtSelected = entity.Kind == EntityKind.AutomationEvent;
                entity.Digest = entity.DigestNodes.Count == 1
                    ? RppNativeDigest.Compute(entity.DigestNodes[0], excluded, maskPtSelected)
                    : RppNativeDigest.ComputeRegion(entity.DigestNodes, excluded, maskPtSelected);
            }
        }

        private ProjectGraph Build(LiftedEntity session)
        {
            var formatVersion = _project.HeaderParams.Count > 1 ? _project.HeaderParams[1] : string.Empty;
            var builder = new ProjectGraphBuilder(RppSchema.FormatId, formatVersion, RppSchema.AdapterVersion)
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

        private NativeLocator CreateLocator(LiftedEntity entity)
        {
            var path = entity.LocatorPathOverride ?? _paths[entity.PrimaryNode];
            var start = entity.LocatorStart ?? entity.PrimaryNode.Start;
            var length = entity.LocatorLength ?? (entity.PrimaryNode.End - entity.PrimaryNode.Start);
            return new NativeLocator(RppCodec.StreamId, path, null, start, length);
        }

        private sealed class LiftedEntity
        {
            public LiftedEntity(EntityId id, EntityKind kind, EntityId? parent, RppNode primary, bool isOpaque)
            {
                Id = id;
                Kind = kind;
                Parent = parent;
                PrimaryNode = primary;
                IsOpaque = isOpaque;
            }

            public EntityId Id { get; }

            public EntityKind Kind { get; }

            public EntityId? Parent { get; }

            public RppNode PrimaryNode { get; }

            public string? Name { get; set; }

            public bool IsOpaque { get; set; }

            public List<RppNode> DigestNodes { get; } = [];

            public List<KeyValuePair<string, FieldValue>> Fields { get; } = [];

            public List<EntityId> Children { get; } = [];

            public ContentHash Digest { get; set; }

            public ContentHash? DigestOverride { get; set; }

            public string? LocatorPathOverride { get; set; }

            public int? LocatorStart { get; set; }

            public int? LocatorLength { get; set; }

            public void SetField(string name, FieldValue value)
            {
                Fields.Add(new KeyValuePair<string, FieldValue>(name, value));
            }
        }
    }
}
