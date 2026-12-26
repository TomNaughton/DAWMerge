using System.Text;
using System.Xml.Linq;
using ConflictResolutionEngine.Core.Abstractions;
using ConflictResolutionEngine.Core.Diff;
using ConflictResolutionEngine.Core.Model;
using ConflictResolutionEngine.Formats;
using ConflictResolutionEngine.Formats.Ableton;
using ConflictResolutionEngine.Native.Codecs;
using ConflictResolutionEngine.Tests.Fixtures;

namespace ConflictResolutionEngine.Tests.Formats;

public sealed class AbletonAdapterTests
{
    private const string PluginId = "device:vst3:audiofx:11111111-2222-3333-4444-555555555555:78";

    private static readonly byte[] PluginStateBytes = [0x78, 0x9C, 0x01, 0x02, 0x03, 0xFF];

    private static readonly EntityId SessionId = new(EntityKind.Session, "als:liveset");

    private static readonly string[] ExpectedNoiseNames =
    [
        "LomId",
        "LomIdView",
        "IsExpanded",
        "BreakoutIsExpanded",
        "ViewData",
        "LastSelectedTimeableIndex",
        "LastSelectedClipEnvelopeIndex",
        "ShouldShowPresetName",
        "IsFolded",
        "ScrollerTimePreserver",
        "TimeSelection",
        "NoteEditorFoldInZoom",
        "NoteEditorFoldInScroll",
        "NoteEditorFoldOutZoom",
        "NoteEditorFoldOutScroll",
        "NoteEditorFoldScaleZoom",
        "NoteEditorFoldScaleScroll",
        "NoteSpellingPreference",
        "AccidentalSpellingPreference",
        "PreferFlatRootNote",
        "GridIntervalPixel",
        "WinPosX",
        "WinPosY",
        "SelectedDevice",
        "SelectedEnvelope",
        "ClipEnvelopeChooserViewState",
        "LastPresetRef",
        "IsContentSelectedInDocument",
        "PreferredContentViewMode",
        "SelectedToolPanel",
        "MpeEnabled",
        "MpeSettings",
        "PowerMacroControlIndex",
        "PowerMacroMappingRange",
        "ParameterSettings",
    ];

    [Fact]
    public void CanHandle_AcceptsGzipAbleton_RejectsNonGzipAndOtherGzip()
    {
        var codec = new AlsCodec();
        var bytes = AlsFixtureBuilder.Create().BuildBytes();

        Assert.True(codec.CanHandle(bytes, "project.als"));
        Assert.False(codec.CanHandle(Encoding.UTF8.GetBytes("<Ableton/>"), "project.als"));
        Assert.False(codec.CanHandle([], null));
        Assert.False(codec.CanHandle(GzipCodec.Compress(Encoding.UTF8.GetBytes("<Project/>")), "project.als"));
        Assert.Throws<FormatException>(() => codec.Decode(Encoding.UTF8.GetBytes("<Ableton/>"), "project.als"));
    }

    [Fact]
    public void Decode_ThenEncode_WithZeroSplices_IsByteIdentical()
    {
        var codec = new AlsCodec();
        var fixture = RichFixture();
        var bytes = fixture.BuildBytes();

        var document = codec.Decode(bytes, "project.als");

        Assert.Equal(bytes, codec.Encode(document));
        Assert.Equal(bytes, codec.Encode(document.Apply([])));
        var als = Assert.IsType<AlsDocument>(document);
        var stream = Assert.Single(als.Streams);
        Assert.Equal(AlsCodec.StreamId, stream.Id);
        Assert.Contains("<Ableton", stream.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void AdapterRegistry_ResolvesAlsBySniffing()
    {
        var registry = AdapterRegistry.CreateDefault();
        var bytes = AlsFixtureBuilder.Create().BuildBytes();

        var resolved = registry.Resolve(bytes, "project.als");

        Assert.NotNull(resolved);
        Assert.IsType<AbletonAlsAdapter>(resolved);
        Assert.Equal("ableton.als", resolved!.FormatId);
        Assert.Same(resolved, registry.ResolveByFormatId("ableton.als"));
        Assert.Null(registry.ResolveByFormatId("unknown.format"));
        Assert.Null(registry.Resolve("not gzip"u8, "project.als"));
    }

    private static T Value<T>(ProjectEntity entity, string fieldName)
        where T : FieldValue
    {
        Assert.True(
            entity.Fields.TryGetValue(fieldName, out var value),
            $"Missing field '{fieldName}' on '{entity.Id}'.");
        return Assert.IsType<T>(value);
    }

    private static AlsFixtureBuilder RichFixture()
    {
        var builder = AlsFixtureBuilder.Create();
        builder.WithTrack("Drums", "MidiTrack", 5)
            .WithSend(0, 0.0003162277571)
            .WithBuiltinDevice("Compressor2", new Dictionary<string, double> { ["Threshold"] = 0.5, ["Ratio"] = 2.0 }, 13)
            .WithPluginDevice("Serum", PluginId, PluginStateBytes, 14)
            .WithMidiClip(2, 0, new AlsNote(1, 60, 0.0, 0.5, 100), new AlsNote(2, 64, 1.0, 0.25, 90))
            .WithAudioClip(3, 8.0, "/abs/audio/kick.wav", "Samples/kick.wav")
            .WithAutomationEnvelope(
                10,
                new AlsAutomationEvent("FloatEvent", 0, 0.0, 0.5),
                new AlsAutomationEvent("EnumEvent", 1, 1.0, 201));
        builder.WithTrack("Bass", "MidiTrack", 6)
            .WithSessionMidiClip(20, 4, 0.0, new AlsNote(3, 40, 0.0, 1.0));
        builder.WithScene("Scene 1", 0)
            .WithScene("Scene 2", 1)
            .WithLocator("Intro", 0.0, 2)
            .WithMainTrack("Main", 7);
        return builder;
    }

    private static (ProjectGraph Graph, AlsDocument Document) Lift(AlsFixtureBuilder builder)
    {
        var adapter = new AbletonAlsAdapter();
        var bytes = builder.BuildBytes();
        var document = (AlsDocument)adapter.Codec.Decode(bytes, "project.als");
        var graph = adapter.Lift(document, LiftOptions.Default, CancellationToken.None);
        return (graph, document);
    }

    [Fact]
    public void Lift_SessionTracksAndDevices()
    {
        var (graph, _) = Lift(RichFixture());

        var session = graph.Entity(SessionId);
        Assert.Equal(EntityKind.Session, session.Kind);
        Assert.Equal("5", Value<TextFieldValue>(session, "ableton.majorVersion").Value);
        Assert.Equal("12.0.0", Value<TextFieldValue>(session, "ableton.minorVersion").Value);
        Assert.Equal(3.0, Value<NumberFieldValue>(session, "ableton.schemaChangeCount").Value);
        Assert.Equal("Ableton Live 12.0.2", Value<TextFieldValue>(session, "creator").Value);
        Assert.Equal("fixture-revision", Value<TextFieldValue>(session, "revision").Value);
        Assert.Equal("12.0.0", graph.FormatVersion);
        Assert.Empty(graph.Advisories);

        Assert.Equal(
            [
                new EntityId(EntityKind.Track, "als:5"),
                new EntityId(EntityKind.Track, "als:6"),
                new EntityId(EntityKind.Scene, "als:0"),
                new EntityId(EntityKind.Scene, "als:1"),
                new EntityId(EntityKind.Locator, "als:2"),
                new EntityId(EntityKind.Track, "als:7"),
            ],
            session.Children);

        var drums = graph.Entity(new EntityId(EntityKind.Track, "als:5"));
        Assert.Equal(SessionId, drums.Parent);
        Assert.Equal("Drums", drums.Name);
        Assert.Equal("MidiTrack", Value<TextFieldValue>(drums, "track.kind").Value);
        Assert.Equal("Drums", Value<TextFieldValue>(drums, "name").Value);
        Assert.Equal("0", Value<TextFieldValue>(drums, "color").Value);
        Assert.True(Value<BoolFieldValue>(drums, "muted").Value);
        Assert.False(Value<BoolFieldValue>(drums, "soloed").Value);
        Assert.True(Value<BoolFieldValue>(drums, "speakerOn").Value);
        Assert.Equal(0.5011872053, Value<NumberFieldValue>(drums, "volume").Value, 9);
        Assert.Equal(ValueUnit.LinearGain, Value<NumberFieldValue>(drums, "volume").Unit);
        Assert.Equal(0.0003162277571, Value<NumberFieldValue>(drums, "send.0").Value, 12);
        Assert.Equal("MidiTrack", Value<TextFieldValue>(graph.Entity(new EntityId(EntityKind.Track, "als:6")), "track.kind").Value);
        Assert.Equal("MainTrack", Value<TextFieldValue>(graph.Entity(new EntityId(EntityKind.Track, "als:7")), "track.kind").Value);

        var compressor = graph.Entity(new EntityId(EntityKind.Device, "als:13"));
        Assert.Equal(drums.Id, compressor.Parent);
        Assert.Equal("Compressor2", compressor.Name);
        Assert.Equal("Compressor2", Value<TextFieldValue>(compressor, "device.kind").Value);
        Assert.Equal("builtin", Value<TextFieldValue>(compressor, "plugin.format").Value);
        Assert.True(Value<BoolFieldValue>(compressor, "enabled").Value);
        Assert.Equal("Compressor2", Value<TextFieldValue>(compressor, "name").Value);
        Assert.Equal("Compressor2 preset", Value<TextFieldValue>(compressor, "presetName").Value);
        Assert.Equal(0.5, Value<NumberFieldValue>(compressor, "p.Threshold/Manual").Value);
        Assert.Equal(ValueUnit.Decibels, Value<NumberFieldValue>(compressor, "p.Threshold/Manual").Unit);
        Assert.Equal(2.0, Value<NumberFieldValue>(compressor, "p.Ratio/Manual").Value);
        Assert.Equal(ValueUnit.Ratio, Value<NumberFieldValue>(compressor, "p.Ratio/Manual").Unit);
        Assert.Equal(0.25, Value<NumberFieldValue>(compressor, "p.Link").Value);

        var plugin = graph.Entity(new EntityId(EntityKind.Device, "als:14"));
        Assert.Equal("Serum", plugin.Name);
        Assert.Equal("PluginDevice", Value<TextFieldValue>(plugin, "device.kind").Value);
        Assert.Equal("vst3", Value<TextFieldValue>(plugin, "plugin.format").Value);
        Assert.Equal(PluginId, Value<TextFieldValue>(plugin, "plugin.id").Value);
        Assert.Equal("Serum", Value<TextFieldValue>(plugin, "plugin.name").Value);
        Assert.Equal("Test Vendor", Value<TextFieldValue>(plugin, "plugin.vendor").Value);
        var state = Value<BlobFieldValue>(plugin, "plugin.state");
        Assert.Equal("hex", state.NativeEncoding);
        Assert.Equal("plugin-state", state.MediaType);
        Assert.Equal((long)PluginStateBytes.Length, state.Length);
        Assert.Equal(ContentHash.Of(PluginStateBytes), state.Hash);
        Assert.Equal(PluginStateBytes, HexLinesCodec.Decode(state.RawText!));
    }

    [Fact]
    public void Lift_ClipsNotesAutomationScenesAndLocators()
    {
        var (graph, _) = Lift(RichFixture());
        var drums = graph.Entity(new EntityId(EntityKind.Track, "als:5"));

        var midiClip = graph.Entity(new EntityId(EntityKind.Clip, "als:2"));
        Assert.Equal(drums.Id, midiClip.Parent);
        Assert.Equal("Clip 2", midiClip.Name);
        Assert.Equal("MidiClip", Value<TextFieldValue>(midiClip, "clip.kind").Value);
        Assert.Equal("Clip 2", Value<TextFieldValue>(midiClip, "clip.name").Value);
        Assert.Equal(0.0, Value<NumberFieldValue>(midiClip, "clip.start").Value);
        Assert.Equal(1.25, Value<NumberFieldValue>(midiClip, "clip.end").Value);
        Assert.Equal(0.0, Value<NumberFieldValue>(midiClip, "clip.loopStart").Value);
        Assert.Equal(1.25, Value<NumberFieldValue>(midiClip, "clip.loopEnd").Value);
        Assert.False(Value<BoolFieldValue>(midiClip, "clip.loopOn").Value);
        Assert.False(Value<BoolFieldValue>(midiClip, "clip.disabled").Value);
        Assert.True(Value<BoolFieldValue>(midiClip, "clip.warped").Value);
        Assert.Equal("26", Value<TextFieldValue>(midiClip, "clip.color").Value);
        Assert.Equal(0.0, Value<NumberFieldValue>(midiClip, "clip.velocityAmount").Value);
        Assert.False(midiClip.Fields.ContainsKey("clip.slotId"));
        Assert.Equal(
            [new EntityId(EntityKind.MidiNote, "als:note:2:1"), new EntityId(EntityKind.MidiNote, "als:note:2:2")],
            midiClip.Children);

        var firstNote = graph.Entity(new EntityId(EntityKind.MidiNote, "als:note:2:1"));
        Assert.Equal(midiClip.Id, firstNote.Parent);
        Assert.Equal(60.0, Value<NumberFieldValue>(firstNote, "note.pitch").Value);
        Assert.Equal(ValueUnit.MidiPitch, Value<NumberFieldValue>(firstNote, "note.pitch").Unit);
        Assert.Equal(0.0, Value<NumberFieldValue>(firstNote, "note.time").Value);
        Assert.Equal(ValueUnit.Beats, Value<NumberFieldValue>(firstNote, "note.time").Unit);
        Assert.Equal(0.5, Value<NumberFieldValue>(firstNote, "note.duration").Value);
        Assert.Equal(100.0, Value<NumberFieldValue>(firstNote, "note.velocity").Value);
        Assert.Equal(64.0, Value<NumberFieldValue>(firstNote, "note.offVelocity").Value);
        Assert.False(firstNote.Fields.ContainsKey("note.enabled"));
        var secondNote = graph.Entity(new EntityId(EntityKind.MidiNote, "als:note:2:2"));
        Assert.Equal(64.0, Value<NumberFieldValue>(secondNote, "note.pitch").Value);
        Assert.Equal(90.0, Value<NumberFieldValue>(secondNote, "note.velocity").Value);

        var audioClip = graph.Entity(new EntityId(EntityKind.Clip, "als:3"));
        Assert.Equal("AudioClip", Value<TextFieldValue>(audioClip, "clip.kind").Value);
        Assert.Equal("/abs/audio/kick.wav", Value<TextFieldValue>(audioClip, "audio.filePath").Value);
        Assert.Equal("Samples/kick.wav", Value<TextFieldValue>(audioClip, "audio.relativePath").Value);
        Assert.Equal(8.0, Value<NumberFieldValue>(audioClip, "clip.start").Value);
        Assert.Equal(12.0, Value<NumberFieldValue>(audioClip, "clip.end").Value);
        Assert.False(audioClip.Fields.ContainsKey("clip.slotId"));

        var sessionClip = graph.Entity(new EntityId(EntityKind.Clip, "als:4"));
        Assert.Equal("20", Value<TextFieldValue>(sessionClip, "clip.slotId").Value);
        Assert.Equal(new EntityId(EntityKind.MidiNote, "als:note:4:3"), Assert.Single(sessionClip.Children));

        var envelope = graph.Entity(new EntityId(EntityKind.AutomationEnvelope, "als:env:als:5:10"));
        Assert.Equal(drums.Id, envelope.Parent);
        Assert.Equal(
            [
                new EntityId(EntityKind.AutomationEvent, "als:evt:als:5:10:0"),
                new EntityId(EntityKind.AutomationEvent, "als:evt:als:5:10:1"),
            ],
            envelope.Children);
        var floatEvent = graph.Entity(new EntityId(EntityKind.AutomationEvent, "als:evt:als:5:10:0"));
        Assert.Equal("FloatEvent", Value<TextFieldValue>(floatEvent, "event.kind").Value);
        Assert.Equal(0.0, Value<NumberFieldValue>(floatEvent, "event.time").Value);
        Assert.Equal(0.5, Value<NumberFieldValue>(floatEvent, "event.value").Value);
        var enumEvent = graph.Entity(new EntityId(EntityKind.AutomationEvent, "als:evt:als:5:10:1"));
        Assert.Equal("EnumEvent", Value<TextFieldValue>(enumEvent, "event.kind").Value);
        Assert.Equal(201.0, Value<NumberFieldValue>(enumEvent, "event.value").Value);

        var scene = graph.Entity(new EntityId(EntityKind.Scene, "als:0"));
        Assert.Equal(SessionId, scene.Parent);
        Assert.Equal("Scene 1", Value<TextFieldValue>(scene, "name").Value);
        Assert.False(scene.Fields.ContainsKey("time"));
        var locator = graph.Entity(new EntityId(EntityKind.Locator, "als:2"));
        Assert.Equal(SessionId, locator.Parent);
        Assert.Equal("Intro", Value<TextFieldValue>(locator, "name").Value);
        Assert.Equal(0.0, Value<NumberFieldValue>(locator, "time").Value);
    }

    [Fact]
    public void Lift_EveryEntityHasLocatorAndDigest_AndEveryFieldLocatorResolves()
    {
        var (graph, document) = Lift(RichFixture());
        var xml = document.Xml;
        var root = xml.Root;

        Assert.NotEmpty(graph.Entities);
        foreach (var entity in graph.Entities.Values)
        {
            Assert.NotNull(entity.Locator);
            Assert.Equal(AlsCodec.StreamId, entity.Locator!.StreamId);
            var element = xml.TryFindByIndexPath(entity.Locator.NodePath);
            Assert.NotNull(element);
            Assert.NotEqual(default, entity.NativeDigest);

            foreach (var pair in entity.Fields)
            {
                if (AlsSchema.IsDerivedField(entity.Kind, pair.Key))
                {
                    continue;
                }

                var locator = AlsSchema.GetFieldLocator(entity.Kind, pair.Key);
                if (locator is null && AlsSchema.IsDynamicParameterField(pair.Key))
                {
                    locator = AlsSchema.BuildParameterLocator(pair.Key[AlsSchema.ParameterPrefix.Length..]);
                }

                if (locator is null && AlsSchema.IsSendField(pair.Key))
                {
                    locator = AlsSchema.BuildSendLocator(pair.Key[AlsSchema.SendPrefix.Length..]);
                }

                Assert.True(locator is not null, $"No locator for field '{pair.Key}' on '{entity.Id}'.");
                var resolved = AlsFieldLocatorResolver.TryResolve(element!, root, locator!, out var value, out var error);
                Assert.True(resolved, $"Locator for '{pair.Key}' on '{entity.Id}' did not resolve: {error}");
                Assert.NotNull(value);
            }
        }
    }

    [Fact]
    public void NoiseEdits_LeaveGraphAndDigestsUnchanged()
    {
        Assert.Equal(ExpectedNoiseNames, AlsNoiseFields.Names);

        var baseBuilder = RichFixture();
        var noisyZero = baseBuilder.Clone().AddNoise("0");
        var noisyOne = baseBuilder.Clone().AddNoise("1");

        var (baseGraph, _) = Lift(baseBuilder);
        var (zeroGraph, _) = Lift(noisyZero);
        var (oneGraph, _) = Lift(noisyOne);

        Assert.Empty(baseGraph.Advisories);
        foreach (var (otherGraph, _) in new[] { (zeroGraph, 0), (oneGraph, 0) })
        {
            Assert.Equal(baseGraph.Entities.Count, otherGraph.Entities.Count);
            foreach (var entity in baseGraph.Entities.Values)
            {
                var other = otherGraph.Entity(entity.Id);
                Assert.Equal(entity.NativeDigest, other.NativeDigest);
                Assert.Equal(entity.IsOpaque, other.IsOpaque);
                Assert.Equal(entity.Children, other.Children);
                Assert.Equal(entity.Fields.Count, other.Fields.Count);
                foreach (var pair in entity.Fields)
                {
                    Assert.True(other.Fields.TryGetValue(pair.Key, out var otherValue), $"Missing field '{pair.Key}'.");
                    Assert.Equal(FieldValueDisplay.Format(pair.Value), FieldValueDisplay.Format(otherValue));
                }
            }
        }
    }

    [Fact]
    public void OpaqueEdit_ChangesOnlyEntityDigest_AndChildEditDoesNotChangeParentDigest()
    {
        var baseBuilder = RichFixture();
        var (baseGraph, _) = Lift(baseBuilder);
        var trackId = new EntityId(EntityKind.Track, "als:5");
        var deviceId = new EntityId(EntityKind.Device, "als:13");
        var clipId = new EntityId(EntityKind.Clip, "als:2");
        var noteId = new EntityId(EntityKind.MidiNote, "als:note:2:1");

        var opaqueEdit = baseBuilder.Clone();
        opaqueEdit.Root.Descendants("MidiTrack")
            .First(element => element.Attribute("Id")?.Value == "5")
            .Add(new XElement("TrackDelay", new XElement("Value", new XAttribute("Value", "99"))));
        var (opaqueGraph, _) = Lift(opaqueEdit);
        AssertSameFields(baseGraph.Entity(trackId), opaqueGraph.Entity(trackId));
        Assert.NotEqual(baseGraph.Entity(trackId).NativeDigest, opaqueGraph.Entity(trackId).NativeDigest);
        Assert.Equal(baseGraph.Entity(SessionId).NativeDigest, opaqueGraph.Entity(SessionId).NativeDigest);
        Assert.Equal(baseGraph.Entity(deviceId).NativeDigest, opaqueGraph.Entity(deviceId).NativeDigest);

        var deviceEdit = baseBuilder.Clone();
        deviceEdit.Root.Descendants("Threshold").First().Element("Manual")!.SetAttributeValue("Value", "0.75");
        var (deviceGraph, _) = Lift(deviceEdit);
        AssertSameFields(baseGraph.Entity(trackId), deviceGraph.Entity(trackId));
        Assert.Equal(baseGraph.Entity(trackId).NativeDigest, deviceGraph.Entity(trackId).NativeDigest);
        Assert.Equal(baseGraph.Entity(SessionId).NativeDigest, deviceGraph.Entity(SessionId).NativeDigest);
        Assert.NotEqual(baseGraph.Entity(deviceId).NativeDigest, deviceGraph.Entity(deviceId).NativeDigest);
        Assert.Equal(0.75, Value<NumberFieldValue>(deviceGraph.Entity(deviceId), "p.Threshold/Manual").Value);

        var noteEdit = baseBuilder.Clone();
        noteEdit.Root.Descendants("MidiNoteEvent")
            .First(element => element.Attribute("NoteId")?.Value == "1")
            .SetAttributeValue("Velocity", "111");
        var (noteGraph, _) = Lift(noteEdit);
        AssertSameFields(baseGraph.Entity(clipId), noteGraph.Entity(clipId));
        Assert.Equal(baseGraph.Entity(clipId).NativeDigest, noteGraph.Entity(clipId).NativeDigest);
        Assert.Equal(baseGraph.Entity(trackId).NativeDigest, noteGraph.Entity(trackId).NativeDigest);
        Assert.NotEqual(baseGraph.Entity(noteId).NativeDigest, noteGraph.Entity(noteId).NativeDigest);
        Assert.Equal(111.0, Value<NumberFieldValue>(noteGraph.Entity(noteId), "note.velocity").Value);
    }

    [Fact]
    public void MissingIds_ProduceFallbackIdentitiesAndAdvisories()
    {
        var builder = AlsFixtureBuilder.Create();
        builder.WithTrack("No Id Track", "MidiTrack", id: null);
        var track = builder.WithTrack("Deviceless", "AudioTrack", 8);
        track.WithBuiltinDevice("Compressor2", new Dictionary<string, double>(), id: 1);
        track.FindDevice(1)!.Attribute("Id")!.Remove();

        var (graph, _) = Lift(builder);

        var trackEntity = graph.Entities.Values.Single(entity => entity.Kind == EntityKind.Track && entity.Name == "No Id Track");
        Assert.StartsWith("~n:track:", trackEntity.Id.LocalId, StringComparison.Ordinal);
        Assert.Contains(graph.Advisories, advisory => advisory.Code == "als.identity.fallback" && advisory.Entity == trackEntity.Id);
        Assert.True(trackEntity.Fields.ContainsKey("name"));

        var deviceEntity = graph.Entities.Values.Single(entity => entity.Kind == EntityKind.Device);
        Assert.StartsWith("~n:device:", deviceEntity.Id.LocalId, StringComparison.Ordinal);
        Assert.True(deviceEntity.IsOpaque);
        Assert.Empty(deviceEntity.Fields);
        Assert.Contains(graph.Advisories, advisory => advisory.Code == "als.identity.fallback" && advisory.Entity == deviceEntity.Id);
    }

    private static void AssertSameFields(ProjectEntity expected, ProjectEntity actual)
    {
        Assert.Equal(expected.Fields.Count, actual.Fields.Count);
        foreach (var pair in expected.Fields)
        {
            Assert.True(actual.Fields.TryGetValue(pair.Key, out var value), $"Missing field '{pair.Key}'.");
            Assert.Equal(FieldValueDisplay.Format(pair.Value), FieldValueDisplay.Format(value));
        }
    }

    [Fact]
    public void MalformedOrUnknownPluginState_MarksDeviceOpaque()
    {
        var baseBuilder = RichFixture();
        var (baseGraph, _) = Lift(baseBuilder);
        var deviceId = new EntityId(EntityKind.Device, "als:14");
        Assert.False(baseGraph.Entity(deviceId).IsOpaque);

        var invalidHex = baseBuilder.Clone();
        invalidHex.Root.Descendants("ProcessorState").First().Value = "not-hex!";
        var (invalidGraph, _) = Lift(invalidHex);
        var invalidDevice = invalidGraph.Entity(deviceId);
        Assert.True(invalidDevice.IsOpaque);
        Assert.Empty(invalidDevice.Fields);
        Assert.NotEqual(default, invalidDevice.NativeDigest);

        var otherInvalid = baseBuilder.Clone();
        otherInvalid.Root.Descendants("ProcessorState").First().Value = "zz";
        var (otherInvalidGraph, _) = Lift(otherInvalid);
        Assert.NotEqual(invalidDevice.NativeDigest, otherInvalidGraph.Entity(deviceId).NativeDigest);

        var missingState = baseBuilder.Clone();
        missingState.Root.Descendants("ProcessorState").First().Remove();
        var (missingGraph, _) = Lift(missingState);
        Assert.True(missingGraph.Entity(deviceId).IsOpaque);
        Assert.Empty(missingGraph.Entity(deviceId).Fields);

        var unknownWrapper = baseBuilder.Clone();
        unknownWrapper.Root.Descendants("Vst3PluginInfo").First().Name = "UnknownPluginInfo";
        var (unknownGraph, _) = Lift(unknownWrapper);
        Assert.True(unknownGraph.Entity(deviceId).IsOpaque);
        Assert.Empty(unknownGraph.Entity(deviceId).Fields);
    }

    [Fact]
    public void Timeline_ReportsTempoMapUnsupported_AndKeepsClipsAndNotesVisible()
    {
        var (graph, _) = Lift(RichFixture());
        var adapter = new AbletonAlsAdapter();

        var timeline = adapter.ProjectTimeline(graph, CancellationToken.None);

        Assert.NotNull(timeline);
        Assert.Equal("ableton tempo map not lifted in v1", timeline!.PreviewUnsupportedReason);
        Assert.False(timeline.IsPreviewSupported);
        Assert.Equal(0.0, timeline.LengthSeconds);
        Assert.Equal(
            [
                new EntityId(EntityKind.Track, "als:5"),
                new EntityId(EntityKind.Track, "als:6"),
                new EntityId(EntityKind.Track, "als:7"),
            ],
            timeline.Tracks.Select(track => track.Id));

        var drums = timeline.Tracks[0];
        Assert.Equal("Drums", drums.Name);
        Assert.Equal(2, drums.Clips.Count);
        Assert.All(drums.Clips, clip =>
        {
            Assert.False(clip.IsPreviewSupported);
            Assert.Equal("ableton tempo map not lifted in v1", clip.PreviewUnsupportedReason);
        });
        Assert.Equal(TimelineContentKind.Midi, drums.Clips[0].Kind);
        Assert.Equal(TimelineContentKind.Audio, drums.Clips[1].Kind);
        Assert.Equal([60, 64], drums.Notes.Select(note => note.Pitch).Order().ToArray());
        Assert.All(drums.Notes, note => Assert.Equal(0.0, note.StartSeconds));
        var bass = timeline.Tracks[1];
        Assert.Single(bass.Clips);
        Assert.Single(bass.Notes);
        Assert.Empty(timeline.Tracks[2].Clips);
    }

    [Fact]
    public void Apply_WithNoOperations_ReturnsInput_WithOperations_AppliesField()
    {
        var adapter = new AbletonAlsAdapter();
        var (graph, document) = Lift(RichFixture());
        var trackId = new EntityId(EntityKind.Track, "als:5");
        var emptyContext = new NativePatchContext(
            graph,
            graph,
            graph,
            graph,
            [],
            new Dictionary<EntityId, EntityId>(),
            PatchOptions.Default);

        var noOp = adapter.Apply(document, emptyContext, CancellationToken.None);

        Assert.True(noOp.Succeeded);
        Assert.Same(document, noOp.Document);

        var operationContext = emptyContext with
        {
            Operations =
            [
                new SetFieldOperation(trackId, "name", new TextFieldValue("Renamed"), "test"),
            ],
        };
        var patched = adapter.Apply(document, operationContext, CancellationToken.None);
        Assert.True(patched.Succeeded);
        Assert.Empty(patched.Issues);
        Assert.NotSame(document, patched.Document);
        var patchedBytes = adapter.Codec.Encode(patched.Document);
        var patchedDocument = adapter.Codec.Decode(patchedBytes, "project.als");
        var patchedGraph = adapter.Lift(patchedDocument, LiftOptions.Default, CancellationToken.None);
        var renamed = Assert.IsType<TextFieldValue>(patchedGraph.Entity(trackId).Fields["name"]);
        Assert.Equal("Renamed", renamed.Value);
    }
}
