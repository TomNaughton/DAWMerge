using System.Globalization;
using ConflictResolutionEngine.Core.Model;
using ConflictResolutionEngine.Native.Text;

namespace ConflictResolutionEngine.Formats.Ableton;

internal sealed class AlsLiftContext
{
    private const string IdentityFallbackCode = "als.identity.fallback";
    private const string SchemaMissingCode = "als.schema.missing";

    private static readonly EntityId SessionId = new(EntityKind.Session, "als:liveset");

    private readonly bool _computeNativeDigests;
    private readonly List<LiftedEntity> _entities = [];
    private readonly Dictionary<EntityId, LiftedEntity> _byId = [];
    private readonly Dictionary<XmlElementNode, EntityId> _deviceElements = [];
    private readonly HashSet<XmlElementNode> _notesContainers = [];
    private readonly HashSet<XmlElementNode> _liftedElements = [];
    private readonly List<GraphAdvisory> _advisories = [];
    private readonly XmlElementNode _root;
    private readonly XmlElementNode _liveSet;
    private readonly AlsXmlIndex _index;
    private readonly string _formatVersion;
    private int _trackOrdinal;
    private int _envelopeOrdinal;

    public AlsLiftContext(LosslessXmlDocument xml, bool computeNativeDigests)
    {
        ArgumentNullException.ThrowIfNull(xml);
        _computeNativeDigests = computeNativeDigests;
        _root = xml.Root;
        if (!string.Equals(_root.Name, "Ableton", StringComparison.Ordinal))
        {
            throw new FormatException($"ALS document root must be <Ableton>, found <{_root.Name}>.");
        }

        var liveSet = AlsXmlIndex.FirstChild(_root, "LiveSet");
        if (liveSet is null)
        {
            throw new FormatException("ALS document has no <LiveSet> element.");
        }

        _liveSet = liveSet;
        _index = new AlsXmlIndex(_root);
        _formatVersion = _root.GetAttribute("MinorVersion") ?? _root.GetAttribute("MajorVersion") ?? string.Empty;
    }

    public void Run(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var session = new LiftedEntity(SessionId, EntityKind.Session, null, null, _liveSet, isOpaque: false);
        Register(session);
        LiftSessionFields(session);
        LiftTracks(session, cancellationToken);

        var digestExclusions = new HashSet<XmlElementNode>(_liftedElements);
        digestExclusions.UnionWith(_notesContainers);
        foreach (var entity in _entities)
        {
            cancellationToken.ThrowIfCancellationRequested();
            entity.Digest = _computeNativeDigests
                ? AlsNativeDigest.Compute(entity.Element, digestExclusions)
                : ContentHash.Of(ReadOnlySpan<byte>.Empty);
        }
    }

    public ProjectGraph Build()
    {
        var builder = new ProjectGraphBuilder(AlsSchema.FormatId, _formatVersion, AlsSchema.AdapterVersion)
            .WithRoot(SessionId);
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

    private void LiftSessionFields(LiftedEntity session)
    {
        LiftField(session, "ableton.majorVersion");
        LiftField(session, "ableton.minorVersion");
        LiftField(session, "ableton.schemaChangeCount");
        LiftField(session, "creator");
        LiftField(session, "revision");
    }

    private void LiftTracks(LiftedEntity session, CancellationToken cancellationToken)
    {
        var tracksContainer = AlsXmlIndex.FirstChild(_liveSet, "Tracks");
        var trackElements = new List<XmlElementNode>();
        if (tracksContainer is not null)
        {
            foreach (var child in tracksContainer.ChildElements)
            {
                if (child.Name.EndsWith("Track", StringComparison.Ordinal)
                    && !string.Equals(child.Name, "MainTrack", StringComparison.Ordinal)
                    && !string.Equals(child.Name, "MasterTrack", StringComparison.Ordinal))
                {
                    trackElements.Add(child);
                }
            }
        }

        var mainElement = AlsXmlIndex.FirstChild(_liveSet, "MainTrack")
            ?? AlsXmlIndex.FirstChild(_liveSet, "MasterTrack");
        if (mainElement is null && tracksContainer is not null)
        {
            mainElement = AlsXmlIndex.FirstChild(tracksContainer, "MainTrack")
                ?? AlsXmlIndex.FirstChild(tracksContainer, "MasterTrack");
        }

        foreach (var trackElement in trackElements)
        {
            cancellationToken.ThrowIfCancellationRequested();
            session.AddChild(LiftTrack(trackElement, session.Id));
        }

        LiftScenes(session);
        LiftLocators(session);

        if (mainElement is not null)
        {
            cancellationToken.ThrowIfCancellationRequested();
            session.AddChild(LiftTrack(mainElement, session.Id));
        }
    }

    private EntityId LiftTrack(XmlElementNode element, EntityId sessionId)
    {
        var kindName = element.Name;
        var ordinal = _trackOrdinal++;
        var idText = element.GetAttribute("Id");
        var name = ReadNamedValue(element, "Name/EffectiveName");
        EntityId id;
        if (!string.IsNullOrEmpty(idText))
        {
            id = new EntityId(EntityKind.Track, "als:" + idText);
        }
        else
        {
            var localId = "~n:track:" + NaturalKey(kindName, name ?? string.Empty, ordinal);
            id = new EntityId(EntityKind.Track, localId);
            AddAdvisory(IdentityFallbackCode, $"Track '{kindName}' has no Id; using natural key '{localId}'.", id);
        }

        var track = new LiftedEntity(id, EntityKind.Track, sessionId, name, element, isOpaque: false);
        Register(track);
        track.SetField("track.kind", new TextFieldValue(kindName));
        LiftField(track, "name");
        LiftField(track, "color");
        LiftField(track, "muted");
        LiftField(track, "soloed");
        LiftField(track, "volume");
        LiftField(track, "pan");
        LiftField(track, "speakerOn");
        LiftSends(track);
        LiftTrackChildren(element, track);
        return track.Id;
    }

    private void LiftTrackChildren(XmlElementNode element, LiftedEntity track)
    {
        var children = new List<(int Start, EntityId Owner, EntityId Child)>();
        var devicesContainer = AlsXmlIndex.FirstDescendant(element, "Devices");
        if (devicesContainer is not null)
        {
            var deviceOrdinal = 0;
            foreach (var deviceElement in devicesContainer.ChildElements)
            {
                var deviceId = LiftDevice(deviceElement, track, deviceOrdinal);
                children.Add((deviceElement.Start, track.Id, deviceId));
                deviceOrdinal++;
            }
        }

        var clipOrdinal = 0;
        foreach (var clipElement in AlsXmlIndex.Descendants(element).Where(static item => item.Name is "MidiClip" or "AudioClip").ToList())
        {
            var clipId = LiftClip(clipElement, track, clipOrdinal);
            children.Add((clipElement.Start, track.Id, clipId));
            clipOrdinal++;
        }

        foreach (var envelopeElement in AlsXmlIndex.Descendants(element).Where(static item => item.Name == "AutomationEnvelope").ToList())
        {
            var owner = ResolveEnvelopeOwner(envelopeElement, element, track);
            if (owner is null)
            {
                continue;
            }

            var envelopeId = LiftEnvelope(envelopeElement, owner);
            children.Add((envelopeElement.Start, owner.Id, envelopeId));
        }

        children.Sort(static (left, right) => left.Start.CompareTo(right.Start));
        foreach (var entry in children)
        {
            _byId[entry.Owner].AddChild(entry.Child);
        }
    }

    private EntityId LiftDevice(XmlElementNode deviceElement, LiftedEntity track, int ordinal)
    {
        var kindName = deviceElement.Name;
        var isPlugin = AlsPluginStateExtractor.IsPluginDevice(deviceElement);
        var idText = deviceElement.GetAttribute("Id");
        EntityId id;
        if (!string.IsNullOrEmpty(idText))
        {
            id = new EntityId(EntityKind.Device, "als:" + idText);
        }
        else
        {
            var localId = "~n:device:" + NaturalKey(kindName, track.Name ?? string.Empty, ordinal);
            id = new EntityId(EntityKind.Device, localId);
            AddAdvisory(IdentityFallbackCode, $"Device '{kindName}' has no Id; using natural key '{localId}'.", id);
        }

        var entity = new LiftedEntity(
            id,
            EntityKind.Device,
            track.Id,
            ReadNamedValue(deviceElement, "UserName") ?? ReadNamedValue(deviceElement, "Name/EffectiveName"),
            deviceElement,
            isOpaque: false);
        Register(entity);
        _deviceElements[deviceElement] = id;
        if (string.IsNullOrEmpty(idText))
        {
            entity.IsOpaque = true;
            return id;
        }

        if (isPlugin)
        {
            var extraction = AlsPluginStateExtractor.Extract(deviceElement);
            if (extraction is null || extraction.IsOpaque)
            {
                entity.IsOpaque = true;
                return id;
            }

            entity.SetField("device.kind", new TextFieldValue(kindName));
            LiftField(entity, "enabled");
            LiftField(entity, "name");
            LiftField(entity, "presetName");
            if (extraction.Format is not null)
            {
                entity.SetField("plugin.format", new TextFieldValue(extraction.Format));
            }

            if (extraction.PluginId is not null)
            {
                entity.SetField("plugin.id", new TextFieldValue(extraction.PluginId));
            }

            if (extraction.Name is not null)
            {
                entity.SetField("plugin.name", new TextFieldValue(extraction.Name));
            }

            if (extraction.Vendor is not null)
            {
                entity.SetField("plugin.vendor", new TextFieldValue(extraction.Vendor));
            }

            if (extraction.State is not null)
            {
                entity.SetField("plugin.state", extraction.State);
            }

            return id;
        }

        entity.SetField("device.kind", new TextFieldValue(kindName));
        LiftField(entity, "enabled");
        LiftField(entity, "name");
        LiftField(entity, "presetName");
        entity.SetField("plugin.format", new TextFieldValue(AlsPluginStateExtractor.PluginFormatBuiltin));
        LiftBuiltInParameters(entity, deviceElement);
        return id;
    }

    private EntityId LiftClip(XmlElementNode clipElement, LiftedEntity track, int ordinal)
    {
        var clipKind = clipElement.Name;
        var idText = clipElement.GetAttribute("Id");
        EntityId id;
        if (!string.IsNullOrEmpty(idText))
        {
            id = new EntityId(EntityKind.Clip, "als:" + idText);
        }
        else
        {
            var localId = "~n:clip:" + NaturalKey(clipKind, track.Name ?? string.Empty, ordinal);
            id = new EntityId(EntityKind.Clip, localId);
            AddAdvisory(IdentityFallbackCode, $"Clip '{clipKind}' has no Id; using natural key '{localId}'.", id);
        }

        var clip = new LiftedEntity(
            id,
            EntityKind.Clip,
            track.Id,
            ReadNamedValue(clipElement, "Name"),
            clipElement,
            isOpaque: false);
        Register(clip);
        clip.SetField("clip.kind", new TextFieldValue(clipKind));
        LiftField(clip, "clip.name");
        LiftField(clip, "clip.start");
        LiftField(clip, "clip.end");
        LiftField(clip, "clip.loopStart");
        LiftField(clip, "clip.loopEnd");
        LiftField(clip, "clip.loopOn");
        LiftField(clip, "clip.disabled");
        LiftField(clip, "clip.warped");
        LiftField(clip, "clip.color");
        if (string.Equals(clipKind, "MidiClip", StringComparison.Ordinal))
        {
            LiftField(clip, "clip.velocityAmount");
        }
        else if (string.Equals(clipKind, "AudioClip", StringComparison.Ordinal))
        {
            LiftField(clip, "audio.filePath");
            LiftField(clip, "audio.relativePath");
        }

        var slotId = _index.Ancestor(clipElement, "ClipSlot")?.GetAttribute("Id");
        if (!string.IsNullOrEmpty(slotId))
        {
            clip.SetField("clip.slotId", new TextFieldValue(slotId));
        }

        if (string.Equals(clipKind, "MidiClip", StringComparison.Ordinal))
        {
            LiftClipNotes(clipElement, clip, string.IsNullOrEmpty(idText) ? clip.Id.LocalId : idText);
        }

        return id;
    }

    private void LiftClipNotes(XmlElementNode clipElement, LiftedEntity clip, string clipIdText)
    {
        var notesContainer = AlsXmlIndex.FirstChild(clipElement, "Notes");
        if (notesContainer is not null)
        {
            _notesContainers.Add(notesContainer);
        }

        var noteOrdinal = 0;
        foreach (var keyTrack in AlsXmlIndex.Descendants(clipElement).Where(static item => item.Name == "KeyTrack").ToList())
        {
            var pitchText = AlsXmlIndex.FirstDescendant(keyTrack, "MidiKey")?.GetAttribute("Value")?.Trim() ?? "0";
            var pitch = int.TryParse(pitchText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)
                ? parsed
                : 0;
            foreach (var noteElement in AlsXmlIndex.Descendants(keyTrack).Where(static item => item.Name == "MidiNoteEvent").ToList())
            {
                var noteId = LiftNote(noteElement, clip, clipIdText, pitch, pitchText, noteOrdinal);
                clip.AddChild(noteId);
                noteOrdinal++;
            }
        }
    }

    private EntityId LiftNote(
        XmlElementNode noteElement,
        LiftedEntity clip,
        string clipIdText,
        int pitch,
        string pitchText,
        int ordinal)
    {
        var noteIdText = noteElement.GetAttribute("NoteId");
        EntityId id;
        if (!string.IsNullOrEmpty(noteIdText))
        {
            id = new EntityId(EntityKind.MidiNote, string.Create(CultureInfo.InvariantCulture, $"als:note:{clipIdText}:{noteIdText}"));
        }
        else
        {
            var localId = "~n:note:" + NaturalKey(clipIdText, noteElement.GetAttribute("Time") ?? string.Empty, ordinal);
            id = new EntityId(EntityKind.MidiNote, localId);
            AddAdvisory(IdentityFallbackCode, $"MIDI note has no NoteId; using natural key '{localId}'.", id);
        }

        var note = new LiftedEntity(id, EntityKind.MidiNote, clip.Id, null, noteElement, isOpaque: false);
        Register(note);
        note.SetField("note.pitch", new NumberFieldValue(pitch, ValueUnit.MidiPitch, pitchText));
        LiftField(note, "note.time");
        LiftField(note, "note.duration");
        LiftField(note, "note.velocity");
        LiftField(note, "note.offVelocity");
        LiftField(note, "note.enabled");
        return id;
    }

    private LiftedEntity? ResolveEnvelopeOwner(XmlElementNode envelopeElement, XmlElementNode trackElement, LiftedEntity track)
    {
        var ancestor = _index.ParentOf(envelopeElement);
        while (ancestor is not null && !ReferenceEquals(ancestor, trackElement))
        {
            if (_deviceElements.TryGetValue(ancestor, out var deviceId))
            {
                var device = _byId[deviceId];
                return device.IsOpaque ? null : device;
            }

            ancestor = _index.ParentOf(ancestor);
        }

        return track;
    }

    private EntityId LiftEnvelope(XmlElementNode envelopeElement, LiftedEntity owner)
    {
        var pointee = AlsFieldLocatorResolver.ResolveElement(envelopeElement, envelopeElement, "EnvelopeTarget/PointeeId")?.GetAttribute("Value");
        string envKey;
        EntityId id;
        if (!string.IsNullOrEmpty(pointee))
        {
            envKey = string.Create(CultureInfo.InvariantCulture, $"{owner.Id.LocalId}:{pointee}");
            id = new EntityId(EntityKind.AutomationEnvelope, "als:env:" + envKey);
        }
        else
        {
            envKey = string.Create(
                CultureInfo.InvariantCulture,
                $"{owner.Id.LocalId}:{NaturalKey("AutomationEnvelope", owner.Id.LocalId, _envelopeOrdinal)}");
            id = new EntityId(EntityKind.AutomationEnvelope, "als:env:" + envKey);
            AddAdvisory(IdentityFallbackCode, $"Automation envelope has no PointeeId; using natural key '{id.LocalId}'.", id);
        }

        _envelopeOrdinal++;
        var envelope = new LiftedEntity(id, EntityKind.AutomationEnvelope, owner.Id, null, envelopeElement, isOpaque: false);
        Register(envelope);

        var eventOrdinal = 0;
        foreach (var eventElement in AlsXmlIndex.Descendants(envelopeElement).Where(static item => item.Name is "FloatEvent" or "EnumEvent" or "BoolEvent").ToList())
        {
            var eventId = LiftEvent(eventElement, envelope, envKey, eventOrdinal);
            envelope.AddChild(eventId);
            eventOrdinal++;
        }

        return id;
    }

    private EntityId LiftEvent(XmlElementNode eventElement, LiftedEntity envelope, string envKey, int ordinal)
    {
        var idText = eventElement.GetAttribute("Id");
        EntityId id;
        if (!string.IsNullOrEmpty(idText))
        {
            id = new EntityId(EntityKind.AutomationEvent, string.Create(CultureInfo.InvariantCulture, $"als:evt:{envKey}:{idText}"));
        }
        else
        {
            var localId = "~n:evt:" + NaturalKey(envKey, eventElement.GetAttribute("Time") ?? string.Empty, ordinal);
            id = new EntityId(EntityKind.AutomationEvent, localId);
            AddAdvisory(IdentityFallbackCode, $"Automation event has no Id; using natural key '{localId}'.", id);
        }

        var automationEvent = new LiftedEntity(id, EntityKind.AutomationEvent, envelope.Id, null, eventElement, isOpaque: false);
        Register(automationEvent);
        automationEvent.SetField("event.kind", new TextFieldValue(eventElement.Name));
        LiftField(automationEvent, "event.time");
        LiftField(automationEvent, "event.value");
        return id;
    }

    private void LiftScenes(LiftedEntity session)
    {
        var container = AlsXmlIndex.FirstChild(_liveSet, "Scenes");
        if (container is null)
        {
            return;
        }

        var ordinal = 0;
        foreach (var sceneElement in container.ChildElements)
        {
            if (!string.Equals(sceneElement.Name, "Scene", StringComparison.Ordinal))
            {
                continue;
            }

            var name = ReadNamedValue(sceneElement, "Name");
            var id = LiftSimpleIdentity(sceneElement, EntityKind.Scene, "Scene", "~n:scene:", name, ordinal);
            var entity = new LiftedEntity(id, EntityKind.Scene, session.Id, name, sceneElement, isOpaque: false);
            Register(entity);
            LiftField(entity, "name");
            LiftField(entity, "time");
            session.AddChild(id);
            ordinal++;
        }
    }

    private void LiftLocators(LiftedEntity session)
    {
        var container = AlsXmlIndex.FirstChild(_liveSet, "Locators");
        if (container is null)
        {
            return;
        }

        var ordinal = 0;
        foreach (var locatorElement in container.ChildElements)
        {
            if (!string.Equals(locatorElement.Name, "Locator", StringComparison.Ordinal))
            {
                continue;
            }

            var name = ReadNamedValue(locatorElement, "Name");
            var id = LiftSimpleIdentity(locatorElement, EntityKind.Locator, "Locator", "~n:locator:", name, ordinal);
            var entity = new LiftedEntity(id, EntityKind.Locator, session.Id, name, locatorElement, isOpaque: false);
            Register(entity);
            LiftField(entity, "name");
            LiftField(entity, "time");
            session.AddChild(id);
            ordinal++;
        }
    }

    private EntityId LiftSimpleIdentity(
        XmlElementNode element,
        EntityKind kind,
        string kindName,
        string naturalPrefix,
        string? name,
        int ordinal)
    {
        var idText = element.GetAttribute("Id");
        if (!string.IsNullOrEmpty(idText))
        {
            return new EntityId(kind, "als:" + idText);
        }

        var localId = naturalPrefix + NaturalKey(kindName, name ?? string.Empty, ordinal);
        var id = new EntityId(kind, localId);
        AddAdvisory(IdentityFallbackCode, $"{kindName} has no Id; using natural key '{localId}'.", id);
        return id;
    }

    private void LiftSends(LiftedEntity track)
    {
        var sends = AlsFieldLocatorResolver.ResolveElement(track.Element, _root, "DeviceChain/Mixer/Sends");
        if (sends is null)
        {
            return;
        }

        foreach (var holder in sends.ChildElements)
        {
            if (!string.Equals(holder.Name, "TrackSendHolder", StringComparison.Ordinal))
            {
                continue;
            }

            var holderId = holder.GetAttribute("Id");
            if (string.IsNullOrEmpty(holderId))
            {
                continue;
            }

            var locator = AlsSchema.BuildSendLocator(holderId);
            if (AlsFieldLocatorResolver.TryResolve(track.Element, _root, locator, out var value, out _)
                && value is not null)
            {
                track.SetField(AlsSchema.SendPrefix + holderId, value);
            }
        }
    }

    private void LiftField(LiftedEntity entity, string fieldName)
    {
        var locator = AlsSchema.GetFieldLocator(entity.Kind, fieldName);
        if (locator is null)
        {
            AddAdvisory(SchemaMissingCode, $"No schema locator for field '{fieldName}' on {entity.Kind}.", entity.Id);
            return;
        }

        if (!AlsFieldLocatorResolver.TryResolve(entity.Element, _root, locator, out var value, out var error)
            || value is null)
        {
            if (!locator.Optional)
            {
                AddAdvisory(
                    SchemaMissingCode,
                    $"Field '{fieldName}' on '{entity.Id}' could not be resolved: {error}.",
                    entity.Id);
            }

            return;
        }

        entity.SetField(fieldName, value);
    }

    private static string? ReadNamedValue(XmlElementNode element, string path)
    {
        var value = AlsFieldLocatorResolver.ResolveElement(element, element, path)?.GetAttribute("Value");
        return string.IsNullOrEmpty(value) ? null : value;
    }

    private static void LiftBuiltInParameters(LiftedEntity device, XmlElementNode deviceElement)
    {
        WalkParameters(device, deviceElement, string.Empty, isTopLevel: true);
    }

    private static void WalkParameters(LiftedEntity device, XmlElementNode parent, string relativePath, bool isTopLevel)
    {
        var children = parent.ChildElements.ToList();
        for (var index = 0; index < children.Count; index++)
        {
            var child = children[index];
            if (AlsNoiseFields.IsNoise(child.Name))
            {
                continue;
            }

            if (isTopLevel && IsLiftedTopLevelDeviceElement(child.Name))
            {
                continue;
            }

            var segment = child.Name;
            var sameNameCount = 0;
            for (var other = 0; other < children.Count; other++)
            {
                if (string.Equals(children[other].Name, child.Name, StringComparison.Ordinal))
                {
                    sameNameCount++;
                }
            }

            if (sameNameCount > 1)
            {
                var sameNameIndex = 0;
                for (var other = 0; other < index; other++)
                {
                    if (string.Equals(children[other].Name, child.Name, StringComparison.Ordinal))
                    {
                        sameNameIndex++;
                    }
                }

                segment = string.Create(CultureInfo.InvariantCulture, $"{child.Name}[{sameNameIndex}]");
            }

            var childPath = relativePath.Length == 0 ? segment : relativePath + "/" + segment;
            if (child.ChildElements.Any())
            {
                WalkParameters(device, child, childPath, isTopLevel: false);
                continue;
            }

            var rawValue = child.GetAttribute("Value");
            if (rawValue is null)
            {
                continue;
            }

            var isManual = string.Equals(child.Name, "Manual", StringComparison.Ordinal);
            if (!isManual && !IsSimpleValueLeaf(child))
            {
                continue;
            }

            if (AlsNoiseFields.IsNoisePath(childPath))
            {
                continue;
            }

            var unit = AlsSchema.ParameterUnits.TryGetValue(childPath, out var parameterUnit)
                ? parameterUnit
                : ValueUnit.None;
            var fieldName = AlsSchema.ParameterPrefix + childPath;
            if (device.Fields.Any(pair => string.Equals(pair.Key, fieldName, StringComparison.Ordinal)))
            {
                continue;
            }

            device.SetField(fieldName, ParseScalarField(rawValue, unit));
        }
    }

    private static bool IsLiftedTopLevelDeviceElement(string name)
    {
        return name is "On" or "UserName" or "PresetName" or "Name" or "Devices";
    }

    private static bool IsSimpleValueLeaf(XmlElementNode element)
    {
        return element.Attributes.Count == 1
            && string.Equals(element.Attributes[0].Name, "Value", StringComparison.Ordinal)
            && element.Children.Count == 0;
    }

    private static FieldValue ParseScalarField(string raw, ValueUnit unit)
    {
        if (bool.TryParse(raw, out var boolean))
        {
            return new BoolFieldValue(boolean);
        }

        if (double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var number))
        {
            return new NumberFieldValue(number, unit, raw);
        }

        return new TextFieldValue(raw);
    }

    private void Register(LiftedEntity entity)
    {
        if (_byId.ContainsKey(entity.Id))
        {
            throw new FormatException($"Duplicate ALS entity id '{entity.Id}'.");
        }

        _entities.Add(entity);
        _byId.Add(entity.Id, entity);
        _liftedElements.Add(entity.Element);
    }

    private NativeLocator CreateLocator(LiftedEntity entity)
    {
        return new NativeLocator(
            AlsCodec.StreamId,
            _index.PathOf(entity.Element),
            null,
            entity.Element.Start,
            entity.Element.Length);
    }

    private void AddAdvisory(string code, string message, EntityId? entity)
    {
        _advisories.Add(new GraphAdvisory(code, message, entity));
    }

    private static string NaturalKey(string kind, string name, int ordinal)
    {
        return ContentHash.OfString(string.Create(CultureInfo.InvariantCulture, $"{kind}|{name}|{ordinal}")).ShortHex;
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
            Fields.Add(new KeyValuePair<string, FieldValue>(name, value));
        }

        public void AddChild(EntityId child)
        {
            Children.Add(child);
        }
    }
}


