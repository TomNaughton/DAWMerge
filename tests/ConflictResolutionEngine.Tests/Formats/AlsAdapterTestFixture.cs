using System.Xml.Linq;
using ConflictResolutionEngine.Core.Abstractions;
using ConflictResolutionEngine.Core.Diff;
using ConflictResolutionEngine.Core.Model;
using ConflictResolutionEngine.Formats.Ableton;
using ConflictResolutionEngine.Native.Codecs;
using ConflictResolutionEngine.Native.Text;
using ConflictResolutionEngine.Tests.Fixtures;

namespace ConflictResolutionEngine.Tests.Formats;

/// <summary>Conformance fixture for the Ableton ALS adapter.</summary>
public sealed class AlsAdapterTestFixture : IAdapterTestFixture
{
    private const string PluginId = "device:vst3:audiofx:11111111-2222-3333-4444-555555555555:78";

    private static readonly byte[] PluginStateBytes = [0x78, 0x9C, 0x01, 0x02, 0x03, 0xFF];

    private static readonly EntityId DrumsTrackId = new(EntityKind.Track, "als:5");
    private static readonly EntityId BassTrackId = new(EntityKind.Track, "als:6");
    private static readonly EntityId MidiClipId = new(EntityKind.Clip, "als:2");
    private static readonly EntityId PluginDeviceId = new(EntityKind.Device, "als:14");

    public string Name => "ableton.als";

    public IProjectAdapter Adapter { get; } = new AbletonAlsAdapter();

    public bool SupportsPreview => false;

    public bool SupportsMidiNotes => true;

    public bool SupportsPluginState => true;

    public bool SupportsNativeReorder => true;

    public string NotePitchField => "note.pitch";

    public string NoteVelocityField => "note.velocity";

    public EntityId OpaqueEditedEntityId => DrumsTrackId;

    public byte[] BuildBase()
    {
        return CreateBaseBuilder().BuildBytes();
    }

    public byte[] BuildOurs()
    {
        return BuildFieldEdit().EditedBytes;
    }

    public byte[] BuildTheirs()
    {
        return BuildAddTrack().EditedBytes;
    }

    public byte[] BuildNoiseEdited()
    {
        return CreateBaseBuilder().Clone().AddNoise("0").BuildBytes();
    }

    public byte[] BuildOpaqueEdited()
    {
        var builder = CreateBaseBuilder().Clone();
        var track = FindTrack(builder.Root, "5");
        track.Add(new XElement("TrackDelay", new XElement("Value", new XAttribute("Value", "99"))));
        return builder.BuildBytes();
    }

    public FieldEditScenario BuildFieldEdit()
    {
        var builder = CreateBaseBuilder().Clone();
        FindTrack(builder.Root, "5").Element("Name")!.Element("EffectiveName")!.SetAttributeValue("Value", "Drums Edited");
        return new FieldEditScenario(builder.BuildBytes(), DrumsTrackId, "name");
    }

    public StructuralScenario BuildAddTrack()
    {
        var builder = CreateBaseBuilder().Clone();
        builder.WithTrack("Synth", "MidiTrack", 30);
        return new StructuralScenario(builder.BuildBytes(), new EntityId(EntityKind.Track, "als:30"), EntityChangeType.Added);
    }

    public StructuralScenario BuildRemoveTrack()
    {
        var builder = CreateBaseBuilder().Clone();
        FindTrack(builder.Root, "6").Remove();
        return new StructuralScenario(builder.BuildBytes(), BassTrackId, EntityChangeType.Removed);
    }

    public StructuralScenario BuildReorderTracks()
    {
        var builder = CreateBaseBuilder().Clone();
        var drums = FindTrack(builder.Root, "5");
        var bass = FindTrack(builder.Root, "6");
        bass.Remove();
        drums.AddBeforeSelf(bass);
        return new StructuralScenario(builder.BuildBytes(), BassTrackId, EntityChangeType.Reordered);
    }

    public NoteScenario BuildAddNote()
    {
        var builder = CreateBaseBuilder().Clone();
        var clip = FindClip(builder.Root, "2");
        var keyTracks = clip.Element("Notes")!.Element("KeyTracks")!;
        keyTracks.Add(new XElement(
            "KeyTrack",
            new XAttribute("Id", "99"),
            new XElement(
                "Notes",
                new XElement(
                    "MidiNoteEvent",
                    new XAttribute("Time", "3"),
                    new XAttribute("Duration", "0.5"),
                    new XAttribute("Velocity", "90"),
                    new XAttribute("OffVelocity", "64"),
                    new XAttribute("NoteId", "9"))),
            new XElement("MidiKey", new XAttribute("Value", "67"))));
        return new NoteScenario(builder.BuildBytes(), MidiClipId, 67, 90.0, NoteVelocityField);
    }

    public NoteScenario BuildChangeVelocity()
    {
        var builder = CreateBaseBuilder().Clone();
        FindNote(builder.Root, "2", "1").SetAttributeValue("Velocity", "111");
        return new NoteScenario(builder.BuildBytes(), MidiClipId, 60, 111.0, NoteVelocityField);
    }

    public NoteScenario BuildMovePitch()
    {
        var builder = CreateBaseBuilder().Clone();
        var note = FindNote(builder.Root, "2", "1");
        var keyTrack = note.Ancestors("KeyTrack").First();
        keyTrack.Element("MidiKey")!.SetAttributeValue("Value", "61");
        return new NoteScenario(builder.BuildBytes(), MidiClipId, 61, 100.0, NotePitchField);
    }

    public PluginStateScenario? BuildPluginStateEdit()
    {
        var builder = CreateBaseBuilder().Clone();
        var state = builder.Root.Descendants("ProcessorState").First();
        var bytes = HexLinesCodec.Decode(state.Value);
        bytes[0] ^= 0xFF;
        state.Value = HexLinesCodec.Encode(bytes);
        return new PluginStateScenario(builder.BuildBytes(), PluginDeviceId, "hex");
    }

    public IReadOnlyList<string> FindLocatorFailures(ProjectGraph graph, NativeDocument document)
    {
        var failures = new List<string>();
        if (document is not AlsDocument als)
        {
            failures.Add($"Expected an ALS document, got '{document.GetType().Name}'.");
            return failures;
        }

        var xml = als.Xml;
        var root = xml.Root;
        foreach (var entity in graph.Entities.Values)
        {
            LocatorFailuresForEntity(entity, xml, root, failures);
        }

        return failures;
    }

    private static void LocatorFailuresForEntity(
        ProjectEntity entity,
        LosslessXmlDocument xml,
        XmlElementNode root,
        List<string> failures)
    {
        if (entity.Locator is null)
        {
            failures.Add($"Entity '{entity.Id}' has no locator.");
            return;
        }

        if (!string.Equals(entity.Locator.StreamId, AlsCodec.StreamId, StringComparison.Ordinal))
        {
            failures.Add($"Entity '{entity.Id}' locator stream id is '{entity.Locator.StreamId}'.");
        }

        var element = xml.TryFindByIndexPath(entity.Locator.NodePath);
        if (element is null)
        {
            failures.Add($"Entity '{entity.Id}' locator '{entity.Locator.NodePath}' did not resolve.");
            return;
        }

        foreach (var pair in entity.Fields)
        {
            if (AlsSchema.IsDerivedField(entity.Kind, pair.Key))
            {
                continue;
            }

            var locator = AlsSchema.GetFieldLocator(entity.Kind, pair.Key);
            var isDynamicParameter = false;
            var isSend = false;
            if (locator is null && AlsSchema.IsDynamicParameterField(pair.Key))
            {
                isDynamicParameter = true;
                locator = AlsSchema.BuildParameterLocator(pair.Key[AlsSchema.ParameterPrefix.Length..]);
            }

            if (locator is null && AlsSchema.IsSendField(pair.Key))
            {
                isSend = true;
                locator = AlsSchema.BuildSendLocator(pair.Key[AlsSchema.SendPrefix.Length..]);
            }

            if (locator is null)
            {
                failures.Add($"No locator for field '{pair.Key}' on '{entity.Id}'.");
                continue;
            }

            if (!AlsFieldLocatorResolver.TryResolve(element, root, locator, out var value, out var error) || value is null)
            {
                failures.Add($"Locator for '{pair.Key}' on '{entity.Id}' did not resolve: {error}.");
                continue;
            }

            if (!isDynamicParameter && !isSend && !string.Equals(
                    FieldValueDisplay.Format(value),
                    FieldValueDisplay.Format(pair.Value),
                    StringComparison.Ordinal))
            {
                failures.Add($"Locator value mismatch for '{pair.Key}' on '{entity.Id}'.");
            }
        }
    }

    private static AlsFixtureBuilder CreateBaseBuilder()
    {
        var builder = AlsFixtureBuilder.Create();
        builder.WithTrack("Drums", "MidiTrack", 5)
            .WithBuiltinDevice("Compressor2", new Dictionary<string, double> { ["Threshold"] = 0.5, ["Ratio"] = 2.0 }, 13)
            .WithPluginDevice("Serum", PluginId, PluginStateBytes, 14)
            .WithMidiClip(2, 0, new AlsNote(1, 60, 0.0, 0.5, 100), new AlsNote(2, 64, 1.0, 0.25, 90))
            .WithAudioClip(3, 8.0, "/abs/audio/kick.wav", "Samples/kick.wav");
        builder.WithTrack("Bass", "MidiTrack", 6);
        return builder;
    }

    private static XElement FindTrack(XElement root, string id)
    {
        return root.Descendants()
            .First(element => element.Name.LocalName == "MidiTrack"
                && string.Equals(element.Attribute("Id")?.Value, id, StringComparison.Ordinal));
    }

    private static XElement FindClip(XElement root, string id)
    {
        return root.Descendants()
            .First(element => element.Name.LocalName == "MidiClip"
                && string.Equals(element.Attribute("Id")?.Value, id, StringComparison.Ordinal));
    }

    private static XElement FindNote(XElement root, string clipId, string noteId)
    {
        return FindClip(root, clipId).Descendants("MidiNoteEvent")
            .First(element => string.Equals(element.Attribute("NoteId")?.Value, noteId, StringComparison.Ordinal));
    }
}
