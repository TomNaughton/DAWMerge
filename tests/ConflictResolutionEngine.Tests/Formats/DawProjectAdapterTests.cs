using System.Buffers.Binary;
using System.Text;
using System.Xml.Linq;
using ConflictResolutionEngine.Core.Abstractions;
using ConflictResolutionEngine.Core.Model;
using ConflictResolutionEngine.Formats;
using ConflictResolutionEngine.Formats.DawProject;
using ConflictResolutionEngine.Native.Text;
using ConflictResolutionEngine.Tests.Fixtures;

namespace ConflictResolutionEngine.Tests.Formats;

public sealed class DawProjectAdapterTests
{
    private static readonly EntityId SessionId = new(EntityKind.Session, "dp:project");
    private static readonly EntityId DrumsTrackId = new(EntityKind.Track, "dp:t1");
    private static readonly EntityId BassTrackId = new(EntityKind.Track, "dp:t2");
    private static readonly EntityId BuiltinDeviceId = new(EntityKind.Device, "dp:d1");
    private static readonly EntityId Vst3DeviceId = new(EntityKind.Device, "dp:d2");
    private static readonly EntityId ClapDeviceId = new(EntityKind.Device, "dp:d3");
    private static readonly EntityId Clip1Id = new(EntityKind.Clip, "dp:clip1");
    private static readonly EntityId Clip2Id = new(EntityKind.Clip, "dp:clip2");

    [Fact]
    public void CanHandle_AcceptsZipWithProjectXml_RejectsOther()
    {
        var codec = new DawProjectCodec();
        var bytes = DawProjectFixtureBuilder.CreateRich().BuildBytes();
        var withoutProjectXml = new ZipProjectDocument(
        [
            ZipEntryDocument.CreateText("metadata.xml", "<MetaData/>", new DateTimeOffset(2024, 1, 1, 0, 0, 0, TimeSpan.Zero)),
        ]).Encode();

        Assert.True(codec.CanHandle(bytes, "project.dawproject"));
        Assert.False(codec.CanHandle("not a zip"u8, "project.dawproject"));
        Assert.False(codec.CanHandle([], null));
        Assert.False(codec.CanHandle(withoutProjectXml, "project.dawproject"));
        Assert.Throws<FormatException>(() => codec.Decode(withoutProjectXml, "project.dawproject"));
        Assert.Throws<FormatException>(() => codec.Decode([1, 2, 3, 4, 5], "project.dawproject"));
    }

    [Fact]
    public void Decode_ThenEncode_WithZeroSplices_IsByteIdentical()
    {
        var codec = new DawProjectCodec();
        var bytes = DawProjectFixtureBuilder.CreateRich().BuildBytes();

        var document = codec.Decode(bytes, "project.dawproject");

        Assert.Equal(bytes, codec.Encode(document));
        Assert.Equal(bytes, codec.Encode(document.Apply([])));
        var zip = Assert.IsType<ZipProjectDocument>(document);
        Assert.NotNull(zip.TryGetEntry(ZipProjectDocument.ProjectXmlEntryName)?.Xml);
        Assert.Contains(zip.Streams, stream => stream.Id == ZipProjectDocument.ProjectXmlStreamId);
    }

    private static T Value<T>(ProjectEntity entity, string fieldName)
        where T : FieldValue
    {
        Assert.True(
            entity.Fields.TryGetValue(fieldName, out var value),
            $"Missing field '{fieldName}' on '{entity.Id}'.");
        return Assert.IsType<T>(value);
    }

    private static (ProjectGraph Graph, ZipProjectDocument Document) Lift(DawProjectFixtureBuilder builder)
    {
        var adapter = new DawProjectAdapter();
        var bytes = builder.BuildBytes();
        var document = Assert.IsType<ZipProjectDocument>(adapter.Codec.Decode(bytes, "project.dawproject"));
        var graph = adapter.Lift(document, LiftOptions.Default, CancellationToken.None);
        return (graph, document);
    }

    [Fact]
    public void Lift_SessionTracksChannelsAndDevices()
    {
        var builder = DawProjectFixtureBuilder.CreateRich();
        var (graph, _) = Lift(builder);

        Assert.Equal("dawproject", graph.FormatId);
        Assert.Equal("1.0", graph.FormatVersion);
        Assert.Empty(graph.Advisories);

        var session = graph.Entity(SessionId);
        Assert.Equal(EntityKind.Session, session.Kind);
        Assert.Equal("1.0", Value<TextFieldValue>(session, "version").Value);
        Assert.Equal("Bitwig Studio", Value<TextFieldValue>(session, "applicationName").Value);
        Assert.Equal("5.0.9", Value<TextFieldValue>(session, "applicationVersion").Value);
        Assert.Equal(120.0, Value<NumberFieldValue>(session, "tempo").Value);
        Assert.Equal(ValueUnit.Tempo, Value<NumberFieldValue>(session, "tempo").Unit);
        Assert.Equal("4/4", Value<TextFieldValue>(session, "timeSignature").Value);
        Assert.Equal("beats", Value<TextFieldValue>(session, "timeSignatureUnit").Value);
        Assert.Equal(
            [
                DrumsTrackId,
                BassTrackId,
                new EntityId(EntityKind.Locator, "dp:m1"),
                new EntityId(EntityKind.Locator, "dp:m2"),
                new EntityId(EntityKind.Scene, "dp:s1"),
                new EntityId(EntityKind.Scene, "dp:s2"),
            ],
            session.Children);

        var drums = graph.Entity(DrumsTrackId);
        Assert.Equal(SessionId, drums.Parent);
        Assert.Equal("Drums", drums.Name);
        Assert.Equal("Drums", Value<TextFieldValue>(drums, "name").Value);
        Assert.Equal("audio notes", Value<TextFieldValue>(drums, "contentType").Value);
        Assert.True(Value<BoolFieldValue>(drums, "loaded").Value);
        Assert.Equal("regular", Value<TextFieldValue>(drums, "role").Value);
        Assert.Equal(0.8, Value<NumberFieldValue>(drums, "mixer.volume").Value);
        Assert.Equal(ValueUnit.LinearGain, Value<NumberFieldValue>(drums, "mixer.volume").Unit);
        Assert.Equal(0.5, Value<NumberFieldValue>(drums, "mixer.pan").Value);
        Assert.False(Value<BoolFieldValue>(drums, "mixer.mute").Value);
        Assert.False(Value<BoolFieldValue>(drums, "mixer.solo").Value);
        Assert.Equal("#a2eabf", Value<TextFieldValue>(drums, "color").Value);
        Assert.True(DawProjectSchema.IsCosmeticField(EntityKind.Track, "color"));
        Assert.Equal(
            [
                BuiltinDeviceId,
                Vst3DeviceId,
                ClapDeviceId,
                Clip1Id,
                Clip2Id,
            ],
            drums.Children);

        var builtin = graph.Entity(BuiltinDeviceId);
        Assert.Equal(DrumsTrackId, builtin.Parent);
        Assert.Equal("Compressor", builtin.Name);
        Assert.False(builtin.IsOpaque);
        Assert.Equal("BuiltinDevice", Value<TextFieldValue>(builtin, "device.kind").Value);
        Assert.Equal("Compressor", Value<TextFieldValue>(builtin, "device.name").Value);
        Assert.Equal("audioFX", Value<TextFieldValue>(builtin, "device.role").Value);
        Assert.False(builtin.Fields.ContainsKey("plugin.state"));
        Assert.Equal(
            [
                new EntityId(EntityKind.DeviceParameter, "dp:p1"),
                new EntityId(EntityKind.DeviceParameter, "dp:p2"),
                new EntityId(EntityKind.DeviceParameter, "dp:p3"),
            ],
            builtin.Children);

        var threshold = graph.Entity(new EntityId(EntityKind.DeviceParameter, "dp:p1"));
        Assert.Equal(BuiltinDeviceId, threshold.Parent);
        Assert.Equal("Threshold", threshold.Name);
        Assert.Equal(0.5, Value<NumberFieldValue>(threshold, "value").Value);
        Assert.Equal("normalized", Value<TextFieldValue>(threshold, "unit").Value);
        Assert.Equal(0.0, Value<NumberFieldValue>(threshold, "min").Value);
        Assert.Equal(1.0, Value<NumberFieldValue>(threshold, "max").Value);
        Assert.Equal("Threshold", Value<TextFieldValue>(threshold, "name").Value);
        Assert.Equal(
            [
                new EntityId(EntityKind.AutomationEvent, "dp:p1:pt:0"),
                new EntityId(EntityKind.AutomationEvent, "dp:p1:pt:2"),
            ],
            threshold.Children);
        var firstPoint = graph.Entity(new EntityId(EntityKind.AutomationEvent, "dp:p1:pt:0"));
        Assert.Equal(0.0, Value<NumberFieldValue>(firstPoint, "time").Value);
        Assert.Equal(0.5, Value<NumberFieldValue>(firstPoint, "value").Value);
        Assert.Equal("linear", Value<TextFieldValue>(firstPoint, "interpolation").Value);
        var secondPoint = graph.Entity(new EntityId(EntityKind.AutomationEvent, "dp:p1:pt:2"));
        Assert.Equal(2.0, Value<NumberFieldValue>(secondPoint, "time").Value);
        Assert.Equal(0.8, Value<NumberFieldValue>(secondPoint, "value").Value);
        Assert.Equal("hold", Value<TextFieldValue>(secondPoint, "interpolation").Value);

        var enabled = graph.Entity(new EntityId(EntityKind.DeviceParameter, "dp:p2"));
        Assert.True(Value<BoolFieldValue>(enabled, "value").Value);
        var mode = graph.Entity(new EntityId(EntityKind.DeviceParameter, "dp:p3"));
        Assert.Equal(1.0, Value<NumberFieldValue>(mode, "value").Value);
        Assert.Equal("A B", Value<TextFieldValue>(mode, "enumValues").Value);
    }

    [Fact]
    public void Lift_PluginsReadStateFromZipEntries()
    {
        var builder = DawProjectFixtureBuilder.CreateRich();
        var (graph, _) = Lift(builder);

        var vst3 = graph.Entity(Vst3DeviceId);
        Assert.False(vst3.IsOpaque);
        Assert.Equal("Vst3Plugin", Value<TextFieldValue>(vst3, "device.kind").Value);
        Assert.Equal("Serum", Value<TextFieldValue>(vst3, "device.name").Value);
        Assert.Equal("instrument", Value<TextFieldValue>(vst3, "device.role").Value);
        Assert.Equal("1.2.3", Value<TextFieldValue>(vst3, "plugin.version").Value);
        Assert.Equal("vst3", Value<TextFieldValue>(vst3, "plugin.format").Value);
        Assert.Equal("plugins/p1.vstpreset", Value<TextFieldValue>(vst3, "plugin.statePath").Value);
        var vstState = Value<BlobFieldValue>(vst3, "plugin.state");
        Assert.Equal("binary", vstState.NativeEncoding);
        Assert.Equal("plugin-state", vstState.MediaType);
        Assert.Equal(ContentHash.Of(builder.BinaryEntry("plugins/p1.vstpreset")), vstState.Hash);
        Assert.Equal((long)builder.BinaryEntry("plugins/p1.vstpreset").Length, vstState.Length);
        var cutoff = graph.Entity(new EntityId(EntityKind.DeviceParameter, "dp:p4"));
        Assert.Equal(ValueUnit.Hertz, Value<NumberFieldValue>(cutoff, "value").Unit);

        var clap = graph.Entity(ClapDeviceId);
        Assert.False(clap.IsOpaque);
        Assert.Equal("clap", Value<TextFieldValue>(clap, "plugin.format").Value);
        Assert.Equal("plugins/p2.clapstate", Value<TextFieldValue>(clap, "plugin.statePath").Value);
        Assert.Equal(
            ContentHash.Of(builder.BinaryEntry("plugins/p2.clapstate")),
            Value<BlobFieldValue>(clap, "plugin.state").Hash);

        var vstPreset = DawProjectFixtureBuilder.BuildVstPresetBytes(DawProjectFixtureBuilder.CreateStateBytes("p1"));
        Assert.Equal("VST3", Encoding.ASCII.GetString(vstPreset, 0, 4));
        Assert.Equal(48L, BinaryPrimitives.ReadInt64LittleEndian(vstPreset.AsSpan(40, 8)));
        Assert.Equal("List", Encoding.ASCII.GetString(vstPreset, 48, 4));
        Assert.Equal(4, BinaryPrimitives.ReadInt32LittleEndian(vstPreset.AsSpan(52, 4)));
    }

    [Fact]
    public void Lift_ClipsNotesAudioWarpsScenesAndMarkers()
    {
        var (graph, _) = Lift(DawProjectFixtureBuilder.CreateRich());

        var clip1 = graph.Entity(Clip1Id);
        Assert.Equal(DrumsTrackId, clip1.Parent);
        Assert.Equal("Clip 1", clip1.Name);
        Assert.Equal(0.0, Value<NumberFieldValue>(clip1, "clip.time").Value);
        Assert.Equal(ValueUnit.Beats, Value<NumberFieldValue>(clip1, "clip.time").Unit);
        Assert.Equal(4.0, Value<NumberFieldValue>(clip1, "clip.duration").Value);
        Assert.Equal(0.0, Value<NumberFieldValue>(clip1, "clip.playStart").Value);
        Assert.Equal(0.0, Value<NumberFieldValue>(clip1, "clip.loopStart").Value);
        Assert.Equal(4.0, Value<NumberFieldValue>(clip1, "clip.loopEnd").Value);
        Assert.Equal("Clip 1", Value<TextFieldValue>(clip1, "clip.name").Value);
        Assert.Equal(0.0, Value<NumberFieldValue>(clip1, "clip.fadeInTime").Value);
        Assert.Equal(0.0, Value<NumberFieldValue>(clip1, "clip.fadeOutTime").Value);
        Assert.Equal("notes", Value<TextFieldValue>(clip1, "clip.contentType").Value);
        Assert.Equal("#336699", Value<TextFieldValue>(clip1, "color").Value);
        Assert.Equal(2, clip1.Children.Count);
        Assert.All(clip1.Children, id => Assert.StartsWith("~n:note:dp:clip1:", id.LocalId, StringComparison.Ordinal));

        var firstNote = graph.Entity(clip1.Children[0]);
        Assert.Equal(Clip1Id, firstNote.Parent);
        Assert.Equal(0.0, Value<NumberFieldValue>(firstNote, "note.time").Value);
        Assert.Equal(ValueUnit.Beats, Value<NumberFieldValue>(firstNote, "note.time").Unit);
        Assert.Equal(1.0, Value<NumberFieldValue>(firstNote, "note.duration").Value);
        Assert.Equal(60.0, Value<NumberFieldValue>(firstNote, "note.key").Value);
        Assert.Equal(ValueUnit.MidiPitch, Value<NumberFieldValue>(firstNote, "note.key").Unit);
        Assert.Equal(0.787402, Value<NumberFieldValue>(firstNote, "note.vel").Value);
        Assert.Equal(0.5, Value<NumberFieldValue>(firstNote, "note.rel").Value);
        Assert.Equal(0.0, Value<NumberFieldValue>(firstNote, "note.channel").Value);

        var clip2 = graph.Entity(Clip2Id);
        Assert.Equal("audio", Value<TextFieldValue>(clip2, "clip.contentType").Value);
        Assert.Equal("stretch", Value<TextFieldValue>(clip2, "audio.algorithm").Value);
        Assert.Equal(2.0, Value<NumberFieldValue>(clip2, "audio.channels").Value);
        Assert.Equal(2.5, Value<NumberFieldValue>(clip2, "audio.duration").Value);
        Assert.Equal(ValueUnit.Seconds, Value<NumberFieldValue>(clip2, "audio.duration").Unit);
        Assert.Equal(48000.0, Value<NumberFieldValue>(clip2, "audio.sampleRate").Value);
        Assert.Equal(ValueUnit.Hertz, Value<NumberFieldValue>(clip2, "audio.sampleRate").Unit);
        Assert.Equal("audio/kick.wav", Value<TextFieldValue>(clip2, "audio.filePath").Value);
        Assert.Equal(2.0, Value<NumberFieldValue>(clip2, "warp.count").Value);
        Assert.Equal(0.0, Value<NumberFieldValue>(clip2, "warp[0].time").Value);
        Assert.Equal(0.0, Value<NumberFieldValue>(clip2, "warp[0].contentTime").Value);
        Assert.Equal(2.0, Value<NumberFieldValue>(clip2, "warp[1].time").Value);
        Assert.Equal(1.5, Value<NumberFieldValue>(clip2, "warp[1].contentTime").Value);

        var scene1 = graph.Entity(new EntityId(EntityKind.Scene, "dp:s1"));
        Assert.Equal(SessionId, scene1.Parent);
        Assert.False(scene1.IsOpaque);
        Assert.Equal("Scene 1", Value<TextFieldValue>(scene1, "name").Value);
        Assert.Equal("#ff0000", Value<TextFieldValue>(scene1, "color").Value);
        var scene2 = graph.Entity(new EntityId(EntityKind.Scene, "dp:s2"));
        Assert.False(scene2.IsOpaque);
        Assert.False(scene2.Fields.ContainsKey("color"));

        var marker1 = graph.Entity(new EntityId(EntityKind.Locator, "dp:m1"));
        Assert.Equal(SessionId, marker1.Parent);
        Assert.Equal("Intro", Value<TextFieldValue>(marker1, "marker.name").Value);
        Assert.Equal(0.0, Value<NumberFieldValue>(marker1, "marker.time").Value);
        var marker2 = graph.Entity(new EntityId(EntityKind.Locator, "dp:m2"));
        Assert.Equal("Verse", Value<TextFieldValue>(marker2, "marker.name").Value);
        Assert.Equal(8.0, Value<NumberFieldValue>(marker2, "marker.time").Value);
    }

    [Fact]
    public void PluginState_ExternalOrMissingEntry_MarksDeviceOpaque()
    {
        var externalBuilder = DawProjectFixtureBuilder.CreateRich().Clone();
        var state = externalBuilder.Root.Descendants("State")
            .First(element => string.Equals(element.Attribute("path")?.Value, "plugins/p1.vstpreset", StringComparison.Ordinal));
        state.SetAttributeValue("external", "true");
        var (externalGraph, _) = Lift(externalBuilder);
        var externalDevice = externalGraph.Entity(Vst3DeviceId);
        Assert.True(externalDevice.IsOpaque);
        Assert.False(externalDevice.Fields.ContainsKey("plugin.state"));
        Assert.Equal("vst3", Value<TextFieldValue>(externalDevice, "plugin.format").Value);
        Assert.Equal("plugins/p1.vstpreset", Value<TextFieldValue>(externalDevice, "plugin.statePath").Value);
        Assert.Contains(externalGraph.Advisories, advisory =>
            advisory.Code == "dp.state.external" && advisory.Entity == Vst3DeviceId);

        var missingBuilder = DawProjectFixtureBuilder.CreateRich().Clone();
        var clapState = missingBuilder.Root.Descendants("State")
            .First(element => string.Equals(element.Attribute("path")?.Value, "plugins/p2.clapstate", StringComparison.Ordinal));
        clapState.SetAttributeValue("path", "plugins/missing.clapstate");
        var (missingGraph, _) = Lift(missingBuilder);
        var clapDevice = missingGraph.Entity(ClapDeviceId);
        Assert.True(clapDevice.IsOpaque);
        Assert.False(clapDevice.Fields.ContainsKey("plugin.state"));
        Assert.Contains(missingGraph.Advisories, advisory =>
            advisory.Code == "dp.state.external" && advisory.Entity == ClapDeviceId);
    }

    [Fact]
    public void UnknownDeviceAndMissingIds_ProduceOpaqueEntitiesAndAdvisories()
    {
        var unknownBuilder = DawProjectFixtureBuilder.CreateRich().Clone();
        unknownBuilder.Root.Descendants("Devices").First().Add(new XElement(
            "MysteryDevice",
            new XAttribute("id", "d9"),
            new XAttribute("deviceName", "Mystery")));
        var (unknownGraph, _) = Lift(unknownBuilder);
        var unknown = unknownGraph.Entity(new EntityId(EntityKind.Device, "dp:d9"));
        Assert.True(unknown.IsOpaque);
        Assert.Empty(unknown.Fields);
        Assert.Contains(unknownGraph.Advisories, advisory =>
            advisory.Code == "dp.device.unknown" && advisory.Entity == unknown.Id);

        var missingIdBuilder = DawProjectFixtureBuilder.CreateRich().Clone();
        var track = missingIdBuilder.Root.Descendants("Track")
            .First(element => string.Equals(element.Attribute("id")?.Value, "t1", StringComparison.Ordinal));
        track.Attribute("id")!.Remove();
        var (missingIdGraph, _) = Lift(missingIdBuilder);
        var fallback = Assert.Single(missingIdGraph.Entities.Values, entity =>
            entity.Kind == EntityKind.Track && entity.Id.LocalId.StartsWith("~n:track:", StringComparison.Ordinal));
        Assert.True(fallback.IsOpaque);
        Assert.Equal("Drums", Value<TextFieldValue>(fallback, "name").Value);
        Assert.Contains(missingIdGraph.Advisories, advisory =>
            advisory.Code == "dp.identity.fallback" && advisory.Entity == fallback.Id);
    }

    [Fact]
    public void NestedSceneContent_MarksSceneOpaque_WithAdvisory()
    {
        var builder = DawProjectFixtureBuilder.CreateRich().Clone();
        builder.Root.Element("Scenes")!.Elements("Scene").First()
            .Add(new XElement("ClipSlot", new XAttribute("id", "slot1")));
        var (graph, _) = Lift(builder);
        var scene = graph.Entity(new EntityId(EntityKind.Scene, "dp:s1"));
        Assert.True(scene.IsOpaque);
        Assert.Equal("Scene 1", Value<TextFieldValue>(scene, "name").Value);
        Assert.Contains(graph.Advisories, advisory =>
            advisory.Code == "dp.scene.opaque" && advisory.Entity == scene.Id);
    }

    [Fact]
    public void NoteNaturalKeys_AreStableAcrossUnrelatedEdits()
    {
        var (baseGraph, _) = Lift(DawProjectFixtureBuilder.CreateRich());
        var baseNoteIds = baseGraph.Entity(Clip1Id).Children;

        var editedBuilder = DawProjectFixtureBuilder.CreateRich().Clone();
        var clip = editedBuilder.Root.Descendants("Clip")
            .First(element => string.Equals(element.Attribute("id")?.Value, "clip1", StringComparison.Ordinal));
        clip.SetAttributeValue("name", "Renamed Clip");
        editedBuilder.Root.Descendants("Track")
            .First(element => string.Equals(element.Attribute("id")?.Value, "t1", StringComparison.Ordinal))
            .SetAttributeValue("name", "Renamed Track");
        var (editedGraph, _) = Lift(editedBuilder);

        Assert.Equal(baseNoteIds, editedGraph.Entity(Clip1Id).Children);
        Assert.Equal("Renamed Clip", Value<TextFieldValue>(editedGraph.Entity(Clip1Id), "clip.name").Value);
        Assert.Equal("Renamed Track", Value<TextFieldValue>(editedGraph.Entity(DrumsTrackId), "name").Value);
    }

    [Fact]
    public void Timeline_ProjectsBeatsSecondsNotesAndPreviewSupport()
    {
        var adapter = new DawProjectAdapter();
        var (graph, _) = Lift(DawProjectFixtureBuilder.CreateRich());

        var timeline = adapter.ProjectTimeline(graph, CancellationToken.None);

        Assert.NotNull(timeline);
        Assert.Null(timeline!.PreviewUnsupportedReason);
        Assert.Equal([DrumsTrackId, BassTrackId], timeline.Tracks.Select(track => track.Id));
        Assert.Equal(4.0, timeline.LengthSeconds);

        var drums = timeline.Tracks[0];
        Assert.Equal("Drums", drums.Name);
        Assert.Equal(2, drums.Clips.Count);
        var midiClip = drums.Clips[0];
        Assert.Equal(Clip1Id, midiClip.Id);
        Assert.Equal(TimelineContentKind.Midi, midiClip.Kind);
        Assert.Equal(0.0, midiClip.StartSeconds);
        Assert.Equal(2.0, midiClip.LengthSeconds);
        Assert.True(midiClip.IsPreviewSupported);
        Assert.Null(midiClip.PreviewUnsupportedReason);

        Assert.Equal([60, 64], drums.Notes.Select(note => note.Pitch).ToArray());
        Assert.Equal(0.0, drums.Notes[0].StartSeconds);
        Assert.Equal(0.5, drums.Notes[0].DurationSeconds);
        Assert.Equal(0.787402, drums.Notes[0].Velocity, 6);
        Assert.Equal(0.5, drums.Notes[1].StartSeconds);
        Assert.Equal(0.25, drums.Notes[1].DurationSeconds);

        var audioClip = drums.Clips[1];
        Assert.Equal(Clip2Id, audioClip.Id);
        Assert.Equal(TimelineContentKind.Audio, audioClip.Kind);
        Assert.Equal(2.0, audioClip.StartSeconds);
        Assert.Equal(2.0, audioClip.LengthSeconds);
        Assert.False(audioClip.IsPreviewSupported);
        Assert.Equal("dawproject clip has warps", audioClip.PreviewUnsupportedReason);
        Assert.Equal("zip:audio/kick.wav", audioClip.SourceFile);
        Assert.Empty(timeline.Tracks[1].Clips);
    }

    [Fact]
    public void Timeline_AudioWithoutWarps_IsPreviewSupported()
    {
        var adapter = new DawProjectAdapter();
        var builder = DawProjectFixtureBuilder.CreateRich().Clone();
        var clip = builder.Root.Descendants("Clip")
            .First(element => string.Equals(element.Attribute("id")?.Value, "clip2", StringComparison.Ordinal));
        var warps = clip.Element("Warps")!;
        var audio = warps.Element("Audio")!;
        warps.Remove();
        clip.Add(audio);
        var (graph, _) = Lift(builder);

        var timeline = adapter.ProjectTimeline(graph, CancellationToken.None);
        var audioClip = timeline!.Tracks[0].Clips[1];

        Assert.Equal(TimelineContentKind.Audio, audioClip.Kind);
        Assert.True(audioClip.IsPreviewSupported);
        Assert.Null(audioClip.PreviewUnsupportedReason);
        Assert.Equal("zip:audio/kick.wav", audioClip.SourceFile);
    }

    [Fact]
    public void Apply_WithNoOperations_ReturnsInput_WithOperations_AppliesField()
    {
        var adapter = new DawProjectAdapter();
        var (graph, document) = Lift(DawProjectFixtureBuilder.CreateRich());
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

        var withOperation = emptyContext with
        {
            Operations =
            [
                new SetFieldOperation(DrumsTrackId, "name", new TextFieldValue("Renamed"), "test"),
            ],
        };
        var patched = adapter.Apply(document, withOperation, CancellationToken.None);
        Assert.True(patched.Succeeded);
        Assert.Empty(patched.Issues);
        Assert.NotSame(document, patched.Document);
        var patchedBytes = adapter.Codec.Encode(patched.Document);
        var patchedDocument = adapter.Codec.Decode(patchedBytes, "project.dawproject");
        var patchedGraph = adapter.Lift(patchedDocument, LiftOptions.Default, CancellationToken.None);
        var renamed = Assert.IsType<TextFieldValue>(patchedGraph.Entity(DrumsTrackId).Fields["name"]);
        Assert.Equal("Renamed", renamed.Value);
    }
}
