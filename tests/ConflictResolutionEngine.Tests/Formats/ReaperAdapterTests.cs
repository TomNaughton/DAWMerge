using System.Globalization;
using System.Text;
using ConflictResolutionEngine.Core.Abstractions;
using ConflictResolutionEngine.Core.Diff;
using ConflictResolutionEngine.Core.Model;
using ConflictResolutionEngine.Formats;
using ConflictResolutionEngine.Formats.Ableton;
using ConflictResolutionEngine.Formats.Reaper;
using ConflictResolutionEngine.Native.Codecs;
using ConflictResolutionEngine.Native.Text;
using ConflictResolutionEngine.Tests.Fixtures;

namespace ConflictResolutionEngine.Tests.Formats;

public sealed class ReaperAdapterTests
{
    private const string Seed = "fixture";

    private static readonly EntityId SessionId = new(EntityKind.Session, "rpp:project");

    [Fact]
    public void CanHandle_AcceptsRppText_RejectsOther()
    {
        var codec = new RppCodec();
        var bytes = RppFixtureBuilder.CreateRich().BuildBytes();
        var withBom = Encoding.UTF8.GetPreamble().Concat(bytes).ToArray();

        Assert.True(codec.CanHandle(bytes, "project.rpp"));
        Assert.True(codec.CanHandle(withBom, "project.rpp"));
        Assert.False(codec.CanHandle("not an rpp"u8, "project.rpp"));
        Assert.False(codec.CanHandle([], null));
        Assert.False(codec.CanHandle(Encoding.UTF8.GetBytes("<PROJECT\n>\n"), "project.rpp"));
        Assert.Throws<FormatException>(() => codec.Decode(Encoding.UTF8.GetBytes("<PROJECT\n>\n"), "project.rpp"));
    }

    [Fact]
    public void Decode_ThenEncode_WithZeroSplices_IsByteIdentical()
    {
        var codec = new RppCodec();
        var text = RppFixtureBuilder.CreateRich().BuildText();
        var variants = new[] { text, text.Replace("\n", "\r\n", StringComparison.Ordinal), "\uFEFF" + text };

        foreach (var variant in variants)
        {
            var bytes = Encoding.UTF8.GetBytes(variant);
            var document = codec.Decode(bytes, "project.rpp");

            Assert.Equal(bytes, codec.Encode(document));
            Assert.Equal(bytes, codec.Encode(document.Apply([])));
            var chunk = Assert.IsType<LosslessChunkDocument>(document);
            Assert.Equal(RppCodec.FormatIdValue, chunk.FormatId);
            Assert.Equal(RppCodec.StreamId, Assert.Single(chunk.Streams).Id);
            Assert.Contains("<REAPER_PROJECT", chunk.Text, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void AdapterRegistry_ResolvesRppBySniffing()
    {
        var registry = AdapterRegistry.CreateDefault();

        var resolved = registry.Resolve(RppFixtureBuilder.CreateRich().BuildBytes(), "project.rpp");

        Assert.NotNull(resolved);
        Assert.IsType<ReaperRppAdapter>(resolved);
        Assert.Equal("reaper.rpp", resolved!.FormatId);
        Assert.Same(resolved, registry.ResolveByFormatId("reaper.rpp"));
        Assert.IsType<AbletonAlsAdapter>(registry.Resolve(AlsFixtureBuilder.Create().BuildBytes(), "project.als"));
        Assert.Null(registry.Resolve("not a project"u8, "project.rpp"));
    }

    [Fact]
    public void Lift_SessionFields()
    {
        var (graph, _, _) = Lift(RppFixtureBuilder.Create());

        var session = graph.Entity(SessionId);
        Assert.Equal(EntityKind.Session, session.Kind);
        Assert.Equal(120.0, Value<NumberFieldValue>(session, "tempo").Value);
        Assert.Equal(ValueUnit.Tempo, Value<NumberFieldValue>(session, "tempo").Unit);
        Assert.Equal("4/4", Value<TextFieldValue>(session, "timeSignature").Value);
        Assert.Equal(48000.0, Value<NumberFieldValue>(session, "sampleRate").Value);
        Assert.Equal(0.0, Value<NumberFieldValue>(session, "loopStart").Value);
        Assert.Equal(16.0, Value<NumberFieldValue>(session, "loopEnd").Value);
        Assert.Equal(16.0, Value<NumberFieldValue>(session, "projectLength").Value);
        Assert.Equal("7.0/win64", graph.FormatVersion);
        Assert.Equal("reaper.rpp", graph.FormatId);
        Assert.Empty(session.Children);
        Assert.Empty(graph.Advisories);
    }

    private static T Value<T>(ProjectEntity entity, string fieldName)
        where T : FieldValue
    {
        Assert.True(
            entity.Fields.TryGetValue(fieldName, out var value),
            $"Missing field '{fieldName}' on '{entity.Id}'.");
        return Assert.IsType<T>(value);
    }

    private static string GuidFor(string label)
    {
        return RppFixtureBuilder.GuidFor(Seed, label);
    }

    private static EntityId TrackId(string label)
    {
        return new EntityId(EntityKind.Track, "rpp:track:" + GuidFor(label));
    }

    private static EntityId DeviceId(string label)
    {
        return new EntityId(EntityKind.Device, "rpp:fx:" + GuidFor(label));
    }

    private static EntityId ItemId(string label)
    {
        return new EntityId(EntityKind.Clip, "rpp:item:" + GuidFor(label));
    }

    private static (ProjectGraph Graph, LosslessChunkDocument Document, ReaperRppAdapter Adapter) Lift(RppFixtureBuilder builder)
    {
        var adapter = new ReaperRppAdapter();
        var bytes = builder.BuildBytes();
        var document = Assert.IsType<LosslessChunkDocument>(adapter.Codec.Decode(bytes, "project.rpp"));
        var graph = adapter.Lift(document, LiftOptions.Default, CancellationToken.None);
        return (graph, document, adapter);
    }

    private static (ProjectGraph Graph, LosslessChunkDocument Document, ReaperRppAdapter Adapter) LiftText(string text)
    {
        var adapter = new ReaperRppAdapter();
        var document = Assert.IsType<LosslessChunkDocument>(adapter.Codec.Decode(Encoding.UTF8.GetBytes(text), "project.rpp"));
        var graph = adapter.Lift(document, LiftOptions.Default, CancellationToken.None);
        return (graph, document, adapter);
    }

    private static ProjectGraph LiftDocument(LosslessChunkDocument document)
    {
        return RppLifter.Lift(document, LiftOptions.Default, CancellationToken.None);
    }

    private static RppChunkNode FindFirstChunk(LosslessChunkDocument document, string token)
    {
        foreach (var node in document.Nodes)
        {
            var found = FindChunk(node, token);
            if (found is not null)
            {
                return found;
            }
        }

        throw new InvalidOperationException($"Chunk '<{token}>' was not found.");
    }

    private static RppChunkNode? FindChunk(RppNode node, string token)
    {
        if (node is not RppChunkNode chunk)
        {
            return null;
        }

        if (string.Equals(chunk.Token, token, StringComparison.Ordinal))
        {
            return chunk;
        }

        foreach (var child in chunk.ChildChunks)
        {
            var found = FindChunk(child, token);
            if (found is not null)
            {
                return found;
            }
        }

        return null;
    }

    private static string ReplaceFirst(string text, string oldValue, string newValue)
    {
        var index = text.IndexOf(oldValue, StringComparison.Ordinal);
        Assert.True(index >= 0, $"Text '{oldValue}' was not found.");
        return text[..index] + newValue + text[(index + oldValue.Length)..];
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
    public void Lift_RichGraph_TracksFolderNestingAndFields()
    {
        var (graph, _, _) = Lift(RppFixtureBuilder.CreateRich());

        Assert.Empty(graph.Advisories);
        var session = graph.Entity(SessionId);
        Assert.Equal([TrackId("drums"), TrackId("bass")], session.Children);

        var drums = graph.Entity(TrackId("drums"));
        Assert.Equal(SessionId, drums.Parent);
        Assert.Equal("Drums", drums.Name);
        Assert.Equal("Drums", Value<TextFieldValue>(drums, "name").Value);
        Assert.Equal(0.75, Value<NumberFieldValue>(drums, "volume").Value);
        Assert.Equal(ValueUnit.LinearGain, Value<NumberFieldValue>(drums, "volume").Unit);
        Assert.Equal(-0.25, Value<NumberFieldValue>(drums, "pan").Value);
        Assert.False(Value<BoolFieldValue>(drums, "mute").Value);
        Assert.False(Value<BoolFieldValue>(drums, "solo").Value);
        Assert.False(Value<BoolFieldValue>(drums, "phase").Value);
        Assert.Equal(1.0, Value<NumberFieldValue>(drums, "width").Value);
        Assert.Equal(0.0, Value<NumberFieldValue>(drums, "isBus").Value);
        Assert.False(Value<BoolFieldValue>(drums, "busComp").Value);
        Assert.True(Value<BoolFieldValue>(drums, "mainSend").Value);
        Assert.Equal(0.0, Value<NumberFieldValue>(drums, "automationMode").Value);
        Assert.Equal(16576.0, Value<NumberFieldValue>(drums, "color").Value);
        var envelopeId = new EntityId(EntityKind.AutomationEnvelope, $"rpp:env:{drums.Id.LocalId}:volenv2:0");
        Assert.Equal(
            [DeviceId("fx-vst"), DeviceId("fx-clap"), ItemId("item-kick"), ItemId("item-midi"), envelopeId, TrackId("drums-child")],
            drums.Children);

        var child = graph.Entity(TrackId("drums-child"));
        Assert.Equal(drums.Id, child.Parent);
        Assert.Equal("Drums Child", child.Name);
        Assert.Equal("Bass", graph.Entity(TrackId("bass")).Name);
    }

    [Fact]
    public void Lift_TrackMuteSoloBits_AndFallbackIdentity()
    {
        var baseText = RppFixtureBuilder.CreateRich().BuildText();
        var both = ReplaceFirst(baseText, "MUTESOLO 0 0 0", "MUTESOLO 3 0 0");
        var (bothGraph, _, _) = LiftText(both);
        var bothDrums = bothGraph.Entity(TrackId("drums"));
        Assert.True(Value<BoolFieldValue>(bothDrums, "mute").Value);
        Assert.True(Value<BoolFieldValue>(bothDrums, "solo").Value);

        var muteOnly = ReplaceFirst(baseText, "MUTESOLO 0 0 0", "MUTESOLO 1 0 0");
        var (muteGraph, _, _) = LiftText(muteOnly);
        var muteDrums = muteGraph.Entity(TrackId("drums"));
        Assert.True(Value<BoolFieldValue>(muteDrums, "mute").Value);
        Assert.False(Value<BoolFieldValue>(muteDrums, "solo").Value);

        var builder = RppFixtureBuilder.Create(Seed);
        builder.WithTrack("No Guid", omitGuid: true);
        var (graph, _, _) = Lift(builder);
        var track = Assert.Single(graph.Entities.Values, entity => entity.Kind == EntityKind.Track);
        Assert.StartsWith("~n:track:", track.Id.LocalId, StringComparison.Ordinal);
        Assert.Equal("No Guid", Value<TextFieldValue>(track, "name").Value);
        Assert.Contains(graph.Advisories, advisory => advisory.Code == "rpp.identity.fallback" && advisory.Entity == track.Id);
    }

    [Fact]
    public void Lift_FxDevices_HeaderParamsAndStateBlob()
    {
        var (graph, _, _) = Lift(RppFixtureBuilder.CreateRich());
        var vstState = RppFixtureBuilder.CreateStateBytes(Seed, "vst");

        var vst = graph.Entity(DeviceId("fx-vst"));
        Assert.Equal(TrackId("drums"), vst.Parent);
        Assert.False(vst.IsOpaque);
        Assert.Equal("VST3: Test Synth (Synthetic)", vst.Name);
        Assert.Equal("VST3: Test Synth (Synthetic)", Value<TextFieldValue>(vst, "pluginName").Value);
        Assert.Equal(@"C:\Plugins\test_synth.vst3", Value<TextFieldValue>(vst, "pluginPath").Value);
        Assert.Equal("Init Preset", Value<TextFieldValue>(vst, "presetName").Value);
        Assert.Equal("vst3", Value<TextFieldValue>(vst, "plugin.format").Value);
        Assert.Equal(
            "VST3: Test Synth (Synthetic)|C:\\Plugins\\test_synth.vst3",
            Value<TextFieldValue>(vst, "plugin.id").Value);
        Assert.False(Value<BoolFieldValue>(vst, "bypassed").Value);
        var blob = Value<BlobFieldValue>(vst, "plugin.state");
        Assert.Equal("base64", blob.NativeEncoding);
        Assert.Equal("plugin-state", blob.MediaType);
        Assert.Equal((long)vstState.Length, blob.Length);
        Assert.Equal(ContentHash.Of(vstState), blob.Hash);
        Assert.Equal(vstState, Base64LinesCodec.Decode(blob.RawText!));

        var clap = graph.Entity(DeviceId("fx-clap"));
        Assert.False(clap.IsOpaque);
        Assert.Equal("clap", Value<TextFieldValue>(clap, "plugin.format").Value);
        Assert.Equal("Preset A", Value<TextFieldValue>(clap, "presetName").Value);
        Assert.True(Value<BoolFieldValue>(clap, "bypassed").Value);
        Assert.Equal(
            RppFixtureBuilder.CreateStateBytes(Seed, "clap"),
            Base64LinesCodec.Decode(Value<BlobFieldValue>(clap, "plugin.state").RawText!));
    }

    [Fact]
    public void Lift_FxMissingFxId_FallsBackToNaturalKey()
    {
        var builder = RppFixtureBuilder.Create(Seed);
        builder.WithTrack("Fx", GuidFor("fx-track"))
            .WithPluginVst3(
                "VST3: No Id",
                @"C:\Plugins\no_id.vst3",
                "p",
                RppFixtureBuilder.CreateStateBytes(Seed, "no-id"),
                omitFxId: true);

        var (graph, _, _) = Lift(builder);

        var device = Assert.Single(graph.Entities.Values, entity => entity.Kind == EntityKind.Device);
        Assert.Equal($"~n:fx:rpp:track:{GuidFor("fx-track")}:0", device.Id.LocalId);
        Assert.False(device.IsOpaque);
        Assert.Equal("VST3: No Id", Value<TextFieldValue>(device, "pluginName").Value);
        Assert.Contains(graph.Advisories, advisory => advisory.Code == "rpp.identity.fallback" && advisory.Entity == device.Id);
    }

    [Fact]
    public void Lift_OpaqueDevices_UnparsablePayloadAndUnknownChunk()
    {
        var builder = RppFixtureBuilder.Create(Seed);
        var track = builder.WithTrack("Fx", GuidFor("fx-track"));
        track.WithRawPlugin(
            "VST",
            "\"VST3: Broken\" \"C:\\broken.vst3\" \"p\" \"\" 1234",
            ["not base64!"],
            GuidFor("fx-broken"));
        track.WithRawPlugin("UNKNOWNFX", "1 2", ["QUJD"], GuidFor("fx-unknown"));

        var (graph, _, _) = Lift(builder);

        var broken = graph.Entity(new EntityId(EntityKind.Device, "rpp:fx:" + GuidFor("fx-broken")));
        Assert.True(broken.IsOpaque);
        Assert.Empty(broken.Fields);
        Assert.NotEqual(default, broken.NativeDigest);
        var unknown = graph.Entity(new EntityId(EntityKind.Device, "rpp:fx:" + GuidFor("fx-unknown")));
        Assert.True(unknown.IsOpaque);
        Assert.Empty(unknown.Fields);
        Assert.NotEqual(default, unknown.NativeDigest);
    }

    [Fact]
    public void PluginChunk_ExtractAndRewrite_IsLossless()
    {
        var (_, document, _) = Lift(RppFixtureBuilder.CreateRich());
        var expected = RppFixtureBuilder.CreateStateBytes(Seed, "vst");
        var chunk = FindFirstChunk(document, "VST");

        Assert.True(RppPluginChunkCodec.TryExtract(chunk, out var blob));
        Assert.NotNull(blob);
        Assert.Equal(expected, blob!.Bytes);
        Assert.Equal(76, blob.LineWidth);
        Assert.Equal("        ", blob.Indent);

        // Unchanged bytes reproduce the original payload region byte for byte.
        var identity = RppPluginChunkCodec.RewriteBlob(chunk, expected);
        Assert.Equal(document.Text, document.Apply([identity]).Text);

        // Changed bytes are re-encoded at the detected width and indentation.
        var changed = expected.ToArray();
        changed[0] ^= 0xFF;
        var patched = document.Apply([RppPluginChunkCodec.RewriteBlob(chunk, changed)]);
        var patchedBlob = RppPluginChunkCodec.ExtractBlob(FindFirstChunk(patched, "VST"));
        Assert.Equal(changed, patchedBlob.Bytes);
        Assert.Equal(76, patchedBlob.LineWidth);
        Assert.Equal("        ", patchedBlob.Indent);
        Assert.NotEqual(document.Text, patched.Text);
    }

    [Fact]
    public void PluginChunk_RoundTrips_CustomLineWidthAndIndent()
    {
        var builder = RppFixtureBuilder.Create(Seed);
        var state = RppFixtureBuilder.CreateStateBytes(Seed, "custom", 90);
        builder.WithTrack("Width", GuidFor("width"))
            .WithPluginVst3("VST3: X", "x.vst3", "p", state, GuidFor("fx-width"), lineWidth: 64, indent: "  ");

        var (_, document, _) = Lift(builder);
        var chunk = FindFirstChunk(document, "VST");
        var blob = RppPluginChunkCodec.ExtractBlob(chunk);
        Assert.Equal(64, blob.LineWidth);
        Assert.Equal("          ", blob.Indent);

        var replacement = RppFixtureBuilder.CreateStateBytes(Seed, "custom2", 100);
        var patched = document.Apply([RppPluginChunkCodec.RewriteBlob(chunk, replacement)]);
        var patchedBlob = RppPluginChunkCodec.ExtractBlob(FindFirstChunk(patched, "VST"));
        Assert.Equal(replacement, patchedBlob.Bytes);
        Assert.Equal(64, patchedBlob.LineWidth);
        Assert.Equal("          ", patchedBlob.Indent);
    }

    [Fact]
    public void Lift_ItemsAndIdentity()
    {
        var (graph, _, _) = Lift(RppFixtureBuilder.CreateRich());

        var audio = graph.Entity(ItemId("item-kick"));
        Assert.Equal(TrackId("drums"), audio.Parent);
        Assert.Equal("Kick", audio.Name);
        Assert.Equal("Kick", Value<TextFieldValue>(audio, "takeName").Value);
        Assert.Equal(0.0, Value<NumberFieldValue>(audio, "position").Value);
        Assert.Equal(ValueUnit.Seconds, Value<NumberFieldValue>(audio, "position").Unit);
        Assert.Equal(4.0, Value<NumberFieldValue>(audio, "length").Value);
        Assert.Equal(0.0, Value<NumberFieldValue>(audio, "snapOffset").Value);
        Assert.False(Value<BoolFieldValue>(audio, "mute").Value);
        Assert.False(Value<BoolFieldValue>(audio, "loopSource").Value);
        Assert.Equal(1.0, Value<NumberFieldValue>(audio, "volume").Value);
        Assert.Equal(ValueUnit.LinearGain, Value<NumberFieldValue>(audio, "volume").Unit);
        Assert.Equal(0.0, Value<NumberFieldValue>(audio, "pan").Value);
        Assert.Equal(0.01, Value<NumberFieldValue>(audio, "fadeIn").Value);
        Assert.Equal(0.02, Value<NumberFieldValue>(audio, "fadeOut").Value);
        Assert.Equal(1.0, Value<NumberFieldValue>(audio, "playbackRate").Value);
        Assert.Equal(ValueUnit.Ratio, Value<NumberFieldValue>(audio, "playbackRate").Unit);
        Assert.Equal("WAVE", Value<TextFieldValue>(audio, "sourceType").Value);
        Assert.Equal("audio/kick.wav", Value<TextFieldValue>(audio, "sourceFile").Value);
        Assert.Equal("item note", Value<TextFieldValue>(audio, "itemNotes").Value);
        Assert.Equal(0.0, Value<NumberFieldValue>(audio, "stretchMarkerCount").Value);
        Assert.False(Value<BoolFieldValue>(audio, "takeFx").Value);

        var midi = graph.Entity(ItemId("item-midi"));
        Assert.Equal("MIDI", Value<TextFieldValue>(midi, "sourceType").Value);
        Assert.Equal(8.0, Value<NumberFieldValue>(midi, "position").Value);
        Assert.Equal(4.0, Value<NumberFieldValue>(midi, "length").Value);
        Assert.False(midi.Fields.ContainsKey("sourceFile"));
        Assert.False(midi.IsOpaque);
    }

    [Fact]
    public void Lift_ItemWithoutGuid_FallsBackToNaturalKey()
    {
        var builder = RppFixtureBuilder.Create(Seed);
        builder.WithTrack("No Item Guid", GuidFor("no-item-guid"))
            .WithAudioItem("A", 0, 1, "a.wav", omitGuid: true);

        var (graph, _, _) = Lift(builder);

        var clip = Assert.Single(graph.Entities.Values, entity => entity.Kind == EntityKind.Clip);
        Assert.Equal($"~n:item:rpp:track:{GuidFor("no-item-guid")}:0", clip.Id.LocalId);
        Assert.Contains(graph.Advisories, advisory => advisory.Code == "rpp.identity.fallback" && advisory.Entity == clip.Id);
    }

    [Fact]
    public void Lift_MidiNotes_NaturalKeyIdentityAndSeconds()
    {
        var (graph, _, _) = Lift(RppFixtureBuilder.CreateRich());
        var midi = graph.Entity(ItemId("item-midi"));
        var itemKey = midi.Id.LocalId;

        Assert.Equal(2, midi.Children.Count);
        var firstId = new EntityId(EntityKind.MidiNote, $"~n:note:{itemKey}:0:60");
        var secondId = new EntityId(EntityKind.MidiNote, $"~n:note:{itemKey}:480:64");
        Assert.Equal([firstId, secondId], midi.Children);

        var first = graph.Entity(firstId);
        Assert.Equal(midi.Id, first.Parent);
        Assert.Equal(60.0, Value<NumberFieldValue>(first, "note.pitch").Value);
        Assert.Equal(ValueUnit.MidiPitch, Value<NumberFieldValue>(first, "note.pitch").Unit);
        Assert.Equal(0.0, Value<NumberFieldValue>(first, "note.startSeconds").Value);
        Assert.Equal(ValueUnit.Seconds, Value<NumberFieldValue>(first, "note.startSeconds").Unit);
        Assert.Equal(0.25, Value<NumberFieldValue>(first, "note.durationSeconds").Value);
        Assert.Equal(100.0, Value<NumberFieldValue>(first, "note.velocity").Value);
        Assert.Equal(0.0, Value<NumberFieldValue>(first, "note.channel").Value);

        var second = graph.Entity(secondId);
        Assert.Equal(0.25, Value<NumberFieldValue>(second, "note.startSeconds").Value);
        Assert.Equal(0.5, Value<NumberFieldValue>(second, "note.durationSeconds").Value);
        Assert.Equal(80.0, Value<NumberFieldValue>(second, "note.velocity").Value);
        Assert.NotEqual(first.NativeDigest, second.NativeDigest);
    }

    [Fact]
    public void Lift_MidiNotes_CollidingNaturalKeysGetOrdinalSuffix()
    {
        var builder = RppFixtureBuilder.Create(Seed);
        builder.WithTrack("Dup", GuidFor("dup"))
            .WithMidiItem(
                "Dup Mid",
                0,
                1,
                [new RppMidiNoteSpec(0, 240, 60, 100), new RppMidiNoteSpec(0, 240, 60, 90)],
                GuidFor("item-dup"));

        var (graph, _, _) = Lift(builder);

        var clip = graph.Entity(ItemId("item-dup"));
        var itemKey = clip.Id.LocalId;
        Assert.Equal(
            [
                new EntityId(EntityKind.MidiNote, $"~n:note:{itemKey}:0:60"),
                new EntityId(EntityKind.MidiNote, $"~n:note:{itemKey}:0:60:1"),
            ],
            clip.Children);
    }

    [Fact]
    public void Lift_UnparsedMidi_MarksItemOpaque_WithAdvisory()
    {
        var text = ReplaceFirst(
            RppFixtureBuilder.CreateRich().BuildText(),
            "HASDATA 1 960 QN",
            "HASDATA 1 nope QN");

        var (graph, _, _) = LiftText(text);

        var midi = graph.Entity(ItemId("item-midi"));
        Assert.True(midi.IsOpaque);
        Assert.Empty(midi.Children);
        Assert.Equal(8.0, Value<NumberFieldValue>(midi, "position").Value);
        Assert.NotEqual(default, midi.NativeDigest);
        Assert.Contains(graph.Advisories, advisory => advisory.Code == "rpp.midi.unparsed" && advisory.Entity == midi.Id);
        Assert.False(graph.Entity(TrackId("drums")).IsOpaque);
    }

    [Fact]
    public void Lift_EnvelopeAndPoints()
    {
        var (graph, _, _) = Lift(RppFixtureBuilder.CreateRich());
        var drums = graph.Entity(TrackId("drums"));
        var envelopeId = new EntityId(EntityKind.AutomationEnvelope, $"rpp:env:{drums.Id.LocalId}:volenv2:0");

        var envelope = graph.Entity(envelopeId);
        Assert.Equal(drums.Id, envelope.Parent);
        Assert.Equal("VOLENV2", Value<TextFieldValue>(envelope, "envelope.kind").Value);
        Assert.Equal(
            [
                new EntityId(EntityKind.AutomationEvent, $"rpp:pt:{envelopeId.LocalId}:0"),
                new EntityId(EntityKind.AutomationEvent, $"rpp:pt:{envelopeId.LocalId}:2"),
            ],
            envelope.Children);

        var first = graph.Entity(envelope.Children[0]);
        Assert.Equal(envelopeId, first.Parent);
        Assert.Equal(0.0, Value<NumberFieldValue>(first, "event.time").Value);
        Assert.Equal(ValueUnit.Seconds, Value<NumberFieldValue>(first, "event.time").Unit);
        Assert.Equal(1.0, Value<NumberFieldValue>(first, "event.value").Value);
        Assert.Equal(0.0, Value<NumberFieldValue>(first, "event.shape").Value);
        Assert.Equal(0.0, Value<NumberFieldValue>(first, "event.tension").Value);

        var second = graph.Entity(envelope.Children[1]);
        Assert.Equal(2.0, Value<NumberFieldValue>(second, "event.time").Value);
        Assert.Equal(0.5, Value<NumberFieldValue>(second, "event.value").Value);
        Assert.Equal(1.0, Value<NumberFieldValue>(second, "event.shape").Value);
        Assert.Equal(0.25, Value<NumberFieldValue>(second, "event.tension").Value);
    }

    [Fact]
    public void NoiseEdits_LeaveGraphAndDigestsUnchanged()
    {
        var baseBuilder = RppFixtureBuilder.CreateRich();
        var (baseGraph, _, _) = Lift(baseBuilder);
        var (zeroGraph, _, _) = Lift(baseBuilder.Clone().WithNoise("0", ptSelected: 0));
        var (oneGraph, _, _) = Lift(baseBuilder.Clone().WithNoise("1", ptSelected: 1));

        Assert.Empty(baseGraph.Advisories);
        Assert.Equal(baseGraph.Entities.Count, zeroGraph.Entities.Count);
        Assert.Equal(baseGraph.Entities.Count, oneGraph.Entities.Count);
        foreach (var entity in baseGraph.Entities.Values)
        {
            foreach (var other in new[] { zeroGraph, oneGraph })
            {
                var candidate = other.Entity(entity.Id);
                Assert.Equal(entity.NativeDigest, candidate.NativeDigest);
                Assert.Equal(entity.IsOpaque, candidate.IsOpaque);
                Assert.Equal(entity.Children, candidate.Children);
                AssertSameFields(entity, candidate);
            }
        }
    }

    [Fact]
    public void OpaqueEdit_ChangesOnlyEntityDigest_AndChildEditDoesNotChangeParentDigest()
    {
        var baseBuilder = RppFixtureBuilder.CreateRich();
        var (baseGraph, baseDocument, _) = Lift(baseBuilder);
        var drumsId = TrackId("drums");
        var deviceId = DeviceId("fx-vst");
        var midiClipId = ItemId("item-midi");
        var noteId = new EntityId(EntityKind.MidiNote, $"~n:note:{midiClipId.LocalId}:0:60");

        // Un-lifted change inside the track (unknown struct) changes only the track digest.
        var trackEditedText = ReplaceFirst(baseBuilder.BuildText(), "BEAT 0\n", "BEAT 0\n    CUSTOMDATA 42\n");
        var (trackGraph, _, _) = LiftText(trackEditedText);
        AssertSameFields(baseGraph.Entity(drumsId), trackGraph.Entity(drumsId));
        Assert.NotEqual(baseGraph.Entity(drumsId).NativeDigest, trackGraph.Entity(drumsId).NativeDigest);
        Assert.Equal(baseGraph.Entity(SessionId).NativeDigest, trackGraph.Entity(SessionId).NativeDigest);
        Assert.Equal(baseGraph.Entity(deviceId).NativeDigest, trackGraph.Entity(deviceId).NativeDigest);

        // Changing plugin state changes only the device digest and its blob field.
        var vstChunk = FindFirstChunk(baseDocument, "VST");
        var stateBytes = RppPluginChunkCodec.ExtractBlob(vstChunk).Bytes.ToArray();
        stateBytes[0] ^= 0xFF;
        var stateEdited = LiftDocument(baseDocument.Apply([RppPluginChunkCodec.RewriteBlob(vstChunk, stateBytes)]));
        Assert.Equal(baseGraph.Entity(drumsId).NativeDigest, stateEdited.Entity(drumsId).NativeDigest);
        Assert.Equal(baseGraph.Entity(SessionId).NativeDigest, stateEdited.Entity(SessionId).NativeDigest);
        Assert.Equal(baseGraph.Entity(midiClipId).NativeDigest, stateEdited.Entity(midiClipId).NativeDigest);
        Assert.NotEqual(baseGraph.Entity(deviceId).NativeDigest, stateEdited.Entity(deviceId).NativeDigest);
        Assert.Equal(
            ContentHash.Of(stateBytes),
            Value<BlobFieldValue>(stateEdited.Entity(deviceId), "plugin.state").Hash);

        // Editing a MIDI note line changes only the note digest and its fields.
        var noteEditedText = ReplaceFirst(baseBuilder.BuildText(), "E 0 90 3c 64", "E 0 90 3c 65");
        var (noteGraph, _, _) = LiftText(noteEditedText);
        AssertSameFields(baseGraph.Entity(midiClipId), noteGraph.Entity(midiClipId));
        Assert.Equal(baseGraph.Entity(midiClipId).NativeDigest, noteGraph.Entity(midiClipId).NativeDigest);
        Assert.Equal(baseGraph.Entity(drumsId).NativeDigest, noteGraph.Entity(drumsId).NativeDigest);
        Assert.Equal(baseGraph.Entity(SessionId).NativeDigest, noteGraph.Entity(SessionId).NativeDigest);
        Assert.NotEqual(baseGraph.Entity(noteId).NativeDigest, noteGraph.Entity(noteId).NativeDigest);
        Assert.Equal(101.0, Value<NumberFieldValue>(noteGraph.Entity(noteId), "note.velocity").Value);
    }

    [Fact]
    public void EveryEntityHasLocatorAndDigest_AndEverySchemaFieldResolves()
    {
        var (graph, document, _) = Lift(RppFixtureBuilder.CreateRich());

        foreach (var entity in graph.Entities.Values)
        {
            Assert.NotNull(entity.Locator);
            Assert.Equal(RppCodec.StreamId, entity.Locator!.StreamId);
            Assert.NotNull(document.FindByPath(entity.Locator.NodePath));
            Assert.NotEqual(default, entity.NativeDigest);
            foreach (var pair in entity.Fields)
            {
                if (RppSchema.IsDerivedField(entity.Kind, pair.Key) || RppSchema.IsMidiNoteField(entity.Kind, pair.Key))
                {
                    continue;
                }

                Assert.True(
                    RppSchema.TryResolveFieldSpan(document, entity.Locator, entity.Kind, pair.Key, out var span, out var error),
                    $"Span for '{pair.Key}' on '{entity.Id}' did not resolve: {error}");
                Assert.True(span.Length > 0);
                Assert.InRange(span.Start, 0, document.Text.Length);
                Assert.InRange(span.End, 0, document.Text.Length);
            }
        }

        Assert.NotEmpty(RppSchema.FieldOrder(EntityKind.Session));
        Assert.NotEmpty(RppSchema.FieldOrder(EntityKind.Track));
        Assert.NotEmpty(RppSchema.FieldOrder(EntityKind.Device));
        Assert.NotEmpty(RppSchema.FieldOrder(EntityKind.Clip));
        Assert.NotEmpty(RppSchema.FieldOrder(EntityKind.MidiNote));
        Assert.NotEmpty(RppSchema.FieldOrder(EntityKind.AutomationEnvelope));
        Assert.NotEmpty(RppSchema.FieldOrder(EntityKind.AutomationEvent));
    }

    [Fact]
    public void FieldEdits_ProduceSemanticDiff()
    {
        var (graph, document, _) = Lift(RppFixtureBuilder.CreateRich());

        foreach (var entity in graph.Entities.Values)
        {
            var locator = entity.Locator!;
            foreach (var pair in entity.Fields)
            {
                var binding = RppSchema.GetFieldBinding(entity.Kind, pair.Key);
                if (binding is null || binding.Kind is RppBindingKind.Derived or RppBindingKind.MidiNote)
                {
                    continue;
                }

                TextSplice splice;
                if (binding.Kind == RppBindingKind.BlobPayload)
                {
                    var chunk = Assert.IsType<RppChunkNode>(document.FindByPath(locator.NodePath));
                    var blob = RppPluginChunkCodec.ExtractBlob(chunk);
                    var changedBytes = blob.Bytes.ToArray();
                    changedBytes[0] ^= 0xFF;
                    splice = RppPluginChunkCodec.RewriteBlob(chunk, changedBytes);
                }
                else
                {
                    Assert.True(
                        RppSchema.TryResolveFieldSpan(document, locator, entity.Kind, pair.Key, out var span, out var error),
                        $"Span for '{pair.Key}' on '{entity.Id}' did not resolve: {error}");
                    var raw = document.Text.Substring(span.Start, span.Length);
                    var replacement = BuildFieldEdit(raw, binding);
                    Assert.NotEqual(raw, replacement);
                    splice = new TextSplice(RppCodec.StreamId, span.Start, span.Length, replacement);
                }

                var editedGraph = LiftDocument(document.Apply([splice]));
                var diff = SemanticDiffer.Diff(graph, editedGraph);
                Assert.True(
                    diff.Changes.Any(change => change.Fields.Any(field =>
                        field.FieldName == pair.Key
                        && (change.EntityId != entity.Id
                            || !string.Equals(
                                FieldValueDisplay.Format(field.Before),
                                FieldValueDisplay.Format(field.After),
                                StringComparison.Ordinal)))),
                    $"Editing '{pair.Key}' on '{entity.Id}' did not appear in the diff.");
            }
        }
    }

    private static string BuildFieldEdit(string raw, RppFieldBinding binding)
    {
        if (binding.Kind == RppBindingKind.ChildStructBit)
        {
            var parsed = int.Parse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture);
            var updated = parsed ^ (1 << binding.BitIndex);
            return updated.ToString(CultureInfo.InvariantCulture);
        }

        switch (binding.ValueType)
        {
            case RppFieldValueType.Bool:
                if (int.TryParse(raw, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var flag))
                {
                    return (flag != 0 ? 0 : 1).ToString(CultureInfo.InvariantCulture);
                }

                return string.Equals(raw, "true", StringComparison.Ordinal) ? "false" : "true";
            case RppFieldValueType.Number:
                var number = double.Parse(raw, NumberStyles.Float, CultureInfo.InvariantCulture);
                return (number + 1.0).ToString("R", CultureInfo.InvariantCulture);
            default:
                if (raw.Length >= 2 && (raw[0] == '"' || raw[0] == '`') && raw[^1] == raw[0])
                {
                    return $"{raw[0]}{raw[1..^1]}X{raw[^1]}";
                }

                return raw + "X";
        }
    }

    [Fact]
    public void Timeline_ProjectsAudioAndMidi()
    {
        var (graph, _, adapter) = Lift(RppFixtureBuilder.CreateRich());

        var timeline = adapter.ProjectTimeline(graph, CancellationToken.None);

        Assert.NotNull(timeline);
        Assert.Null(timeline!.PreviewUnsupportedReason);
        Assert.True(timeline.IsPreviewSupported);
        Assert.Equal(16.0, timeline.LengthSeconds);
        Assert.Equal([TrackId("drums"), TrackId("drums-child"), TrackId("bass")], timeline.Tracks.Select(track => track.Id));

        var drums = timeline.Tracks[0];
        Assert.Equal("Drums", drums.Name);
        Assert.Equal(2, drums.Clips.Count);

        var kick = drums.Clips[0];
        Assert.Equal(ItemId("item-kick"), kick.Id);
        Assert.Equal("Kick", kick.Name);
        Assert.Equal(TimelineContentKind.Audio, kick.Kind);
        Assert.Equal(0.0, kick.StartSeconds);
        Assert.Equal(4.0, kick.LengthSeconds);
        Assert.True(kick.IsPreviewSupported);
        Assert.Null(kick.PreviewUnsupportedReason);
        Assert.Equal("audio/kick.wav", kick.SourceFile);
        Assert.Equal(TrackId("drums"), kick.TrackId);

        var midi = drums.Clips[1];
        Assert.Equal(ItemId("item-midi"), midi.Id);
        Assert.Equal(TimelineContentKind.Midi, midi.Kind);
        Assert.Equal(8.0, midi.StartSeconds);
        Assert.Equal(4.0, midi.LengthSeconds);
        Assert.True(midi.IsPreviewSupported);
        Assert.Null(midi.SourceFile);

        Assert.Equal([60, 64], drums.Notes.Select(note => note.Pitch).ToArray());
        Assert.Equal(8.0, drums.Notes[0].StartSeconds);
        Assert.Equal(0.25, drums.Notes[0].DurationSeconds);
        Assert.Equal(100.0, drums.Notes[0].Velocity);
        Assert.Equal(8.25, drums.Notes[1].StartSeconds);
        Assert.Equal(0.5, drums.Notes[1].DurationSeconds);
        Assert.Equal(80.0, drums.Notes[1].Velocity);
        Assert.Empty(timeline.Tracks[1].Clips);
        Assert.Empty(timeline.Tracks[2].Clips);
    }

    [Fact]
    public void Timeline_ReportsUnsupportedReasons()
    {
        var slowBuilder = RppFixtureBuilder.Create(Seed);
        slowBuilder.WithTrack("T", GuidFor("slow-track"))
            .WithAudioItem("Slow", 0, 4, "audio/kick.wav", GuidFor("item-slow"), playbackRate: 0.5);
        var (slowGraph, _, slowAdapter) = Lift(slowBuilder);
        var slowClip = Assert.Single(Assert.Single(slowAdapter.ProjectTimeline(slowGraph, CancellationToken.None)!.Tracks).Clips);
        Assert.False(slowClip.IsPreviewSupported);
        Assert.Equal("reaper item playbackRate != 1", slowClip.PreviewUnsupportedReason);

        var stretchBuilder = RppFixtureBuilder.Create(Seed);
        stretchBuilder.WithTrack("T", GuidFor("stretch-track"))
            .WithAudioItem("Stretch", 0, 4, "audio/kick.wav", GuidFor("item-stretch"))
            .WithStretchMarkers();
        var (stretchGraph, _, stretchAdapter) = Lift(stretchBuilder);
        var stretchClip = Assert.Single(Assert.Single(stretchAdapter.ProjectTimeline(stretchGraph, CancellationToken.None)!.Tracks).Clips);
        Assert.False(stretchClip.IsPreviewSupported);
        Assert.Equal("reaper item has stretch markers", stretchClip.PreviewUnsupportedReason);

        var takeFxBuilder = RppFixtureBuilder.Create(Seed);
        takeFxBuilder.WithTrack("T", GuidFor("takefx-track"))
            .WithAudioItem("TakeFx", 0, 4, "audio/kick.wav", GuidFor("item-takefx"))
            .WithTakeFx();
        var (takeFxGraph, _, takeFxAdapter) = Lift(takeFxBuilder);
        var takeFxClip = Assert.Single(Assert.Single(takeFxAdapter.ProjectTimeline(takeFxGraph, CancellationToken.None)!.Tracks).Clips);
        Assert.False(takeFxClip.IsPreviewSupported);
        Assert.Equal("reaper item has take FX", takeFxClip.PreviewUnsupportedReason);

        var unparsedText = ReplaceFirst(
            RppFixtureBuilder.CreateRich().BuildText(),
            "HASDATA 1 960 QN",
            "HASDATA 1 nope QN");
        var (unparsedGraph, _, unparsedAdapter) = LiftText(unparsedText);
        var midiClip = unparsedAdapter.ProjectTimeline(unparsedGraph, CancellationToken.None)!.Tracks[0].Clips[1];
        Assert.Equal(TimelineContentKind.Midi, midiClip.Kind);
        Assert.False(midiClip.IsPreviewSupported);
        Assert.Equal("reaper midi source unparsed", midiClip.PreviewUnsupportedReason);
    }

    [Fact]
    public void Apply_WithNoOperations_ReturnsInput_WithOperations_AppliesField()
    {
        var adapter = new ReaperRppAdapter();
        var (graph, document, _) = Lift(RppFixtureBuilder.CreateRich());
        var trackId = TrackId("drums");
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
                new SetFieldOperation(trackId, "name", new TextFieldValue("Renamed"), "test"),
            ],
        };
        var patched = adapter.Apply(document, withOperation, CancellationToken.None);
        Assert.True(patched.Succeeded);
        Assert.Empty(patched.Issues);
        Assert.NotSame(document, patched.Document);
        var patchedBytes = adapter.Codec.Encode(patched.Document);
        var patchedDocument = adapter.Codec.Decode(patchedBytes, "project.rpp");
        var patchedGraph = adapter.Lift(patchedDocument, LiftOptions.Default, CancellationToken.None);
        var renamed = Assert.IsType<TextFieldValue>(patchedGraph.Entity(trackId).Fields["name"]);
        Assert.Equal("Renamed", renamed.Value);
    }

    [Fact]
    public void PluginFormat_Mapping_AndRppGuidHelpers()
    {
        Assert.Equal("vst3", RppSchema.PluginFormatFromHeader("VST3: Serum (Xfer Records)", "VST"));
        Assert.Equal("vst2", RppSchema.PluginFormatFromHeader("VST: Old Synth", "VST"));
        Assert.Equal("clap", RppSchema.PluginFormatFromHeader("CLAP: Test Delay", "CLAP"));
        Assert.Equal("js", RppSchema.PluginFormatFromHeader("JS: Volume Adjustment", "JS"));
        Assert.Equal("au", RppSchema.PluginFormatFromHeader("AU: Anything", "AU"));
        Assert.Equal("dx", RppSchema.PluginFormatFromHeader("DX: DirectX", "DX"));
        Assert.Equal("vst2", RppSchema.PluginFormatFromHeader(null, "VST"));
        Assert.Equal("clap", RppSchema.PluginFormatFromHeader("No Prefix", "CLAP"));
        Assert.Null(RppSchema.PluginFormatFromHeader("Weird: Plugin", "WHAT"));

        var value = RppGuid.FromSeed("seed");
        var text = RppGuid.Format(value);
        Assert.True(RppGuid.TryParse(text, out var parsed));
        Assert.Equal(value, parsed);
        Assert.Equal(text, RppGuid.Normalize(text));
        Assert.Equal(text, RppGuid.Normalize(text.Trim('{', '}')));
        Assert.Null(RppGuid.Normalize("not-a-guid"));
        Assert.Null(RppGuid.Normalize(null));
        Assert.Equal(text, RppGuid.FormatFromSeed("seed"));
        Assert.Equal(38, text.Length);
        Assert.NotEqual(text, RppGuid.FormatFromSeed("other"));
    }
}
