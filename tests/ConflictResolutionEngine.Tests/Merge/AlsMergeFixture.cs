using System.Globalization;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using ConflictResolutionEngine.Core.Abstractions;
using ConflictResolutionEngine.Core.Model;
using ConflictResolutionEngine.Formats.Ableton;
using ConflictResolutionEngine.Native.Codecs;
using ConflictResolutionEngine.Native.Text;
using ConflictResolutionEngine.Tests.Fixtures;

namespace ConflictResolutionEngine.Tests.Merge;

/// <summary>ALS fixture with three tracks, a MIDI clip and a plugin device for merge scenarios.</summary>
public sealed class AlsMergeFixture : IMergeFixture
{
    private static readonly byte[] PluginStateBytes = [0x78, 0x9C, 0x01, 0x02, 0x03, 0xFF];

    public string Name => "ableton.als";

    public IProjectAdapter Adapter { get; } = new AbletonAlsAdapter();

    public string FileName => "project.als";

    public byte[] Base => CreateBaseBuilder().BuildBytes();

    public EntityId TrackA { get; } = new(EntityKind.Track, "als:5");

    public EntityId TrackB { get; } = new(EntityKind.Track, "als:6");

    public EntityId TrackC { get; } = new(EntityKind.Track, "als:7");

    public EntityId ClipA { get; } = new(EntityKind.Clip, "als:2");

    public EntityId PluginDevice { get; } = new(EntityKind.Device, "als:14");

    public EntityId NoteA1 { get; } = new(EntityKind.MidiNote, "als:note:2:1");

    public string NotePitchField => "note.pitch";

    public string NoteVelocityField => "note.velocity";

    public string VolumeField => "volume";

    public string PanField => "pan";

    public double ChangedNoteVelocity => 111.0;

    public int AddedNotePitch => 67;

    public int MovedPitch => 61;

    public string AddedTrackToken => "30";

    public ProjectGraph Lift(byte[] bytes)
    {
        var document = Adapter.Codec.Decode(bytes, FileName);
        return Adapter.Lift(document, LiftOptions.Default, CancellationToken.None);
    }

    public byte[] EditTrackName(byte[] bytes, EntityId track, string name)
    {
        return Edit(bytes, root => FindTrack(root, RawId(track))
            .Element("Name")!
            .Element("EffectiveName")!
            .SetAttributeValue("Value", name));
    }

    public byte[] EditTrackVolume(byte[] bytes, EntityId track, double value)
    {
        return Edit(bytes, root => FindTrack(root, RawId(track))
            .Element("DeviceChain")!
            .Element("Mixer")!
            .Element("Volume")!
            .Element("Manual")!
            .SetAttributeValue("Value", value.ToString("R", CultureInfo.InvariantCulture)));
    }

    public byte[] EditTrackPan(byte[] bytes, EntityId track, double value)
    {
        return Edit(bytes, root => FindTrack(root, RawId(track))
            .Element("DeviceChain")!
            .Element("Mixer")!
            .Element("Pan")!
            .Element("Manual")!
            .SetAttributeValue("Value", value.ToString("R", CultureInfo.InvariantCulture)));
    }

    public byte[] AddTrack(byte[] bytes, string token, string name)
    {
        return Edit(bytes, root =>
        {
            var tracks = root.Element("LiveSet")!.Element("Tracks")!;
            tracks.Add(BuildTrackElement(name, "MidiTrack", token));
        });
    }

    public byte[] RemoveTrack(byte[] bytes, EntityId track)
    {
        return Edit(bytes, root => FindTrack(root, RawId(track)).Remove());
    }

    public byte[] ReorderTracks(byte[] bytes, params EntityId[] order)
    {
        return Edit(bytes, root =>
        {
            var tracks = root.Element("LiveSet")!.Element("Tracks")!;
            var nodes = tracks.Elements().ToList();
            var byRaw = new Dictionary<string, XElement>(StringComparer.Ordinal);
            foreach (var node in nodes)
            {
                if (node.Attribute("Id")?.Value is { } id)
                {
                    byRaw[id] = node;
                }
            }

            foreach (var node in nodes)
            {
                node.Remove();
            }

            var chosen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var trackId in order)
            {
                var raw = RawId(trackId);
                chosen.Add(raw);
                tracks.Add(byRaw[raw]);
            }

            foreach (var node in nodes)
            {
                if (node.Attribute("Id")?.Value is { } id && !chosen.Contains(id))
                {
                    tracks.Add(node);
                }
            }
        });
    }

    public byte[] AddTrailingNote(byte[] bytes)
    {
        return Edit(bytes, root =>
        {
            var clip = FindClip(root, "2");
            var keyTracks = clip.Element("Notes")!.Element("KeyTracks")!;
            keyTracks.Add(new XElement(
                "KeyTrack",
                new XAttribute("Id", "99"),
                new XElement(
                    "Notes",
                    new XElement(
                        "MidiNoteEvent",
                        new XAttribute("Time", "2"),
                        new XAttribute("Duration", "0.5"),
                        new XAttribute("Velocity", "90"),
                        new XAttribute("OffVelocity", "64"),
                        new XAttribute("NoteId", "9"))),
                new XElement("MidiKey", new XAttribute("Value", AddedNotePitch.ToString(CultureInfo.InvariantCulture)))));
        });
    }

    public byte[] ChangeNoteVelocity(byte[] bytes, EntityId note)
    {
        return Edit(bytes, root => FindNote(root, "2", NoteIdText(note))
            .SetAttributeValue("Velocity", ((int)ChangedNoteVelocity).ToString(CultureInfo.InvariantCulture)));
    }

    public byte[] RemoveNote(byte[] bytes, EntityId note)
    {
        return Edit(bytes, root => FindNote(root, "2", NoteIdText(note)).Remove());
    }

    public byte[] ChangeNotePitch(byte[] bytes, EntityId note)
    {
        return Edit(bytes, root =>
        {
            var element = FindNote(root, "2", NoteIdText(note));
            var keyTrack = element.Ancestors("KeyTrack").First();
            keyTrack.Element("MidiKey")!.SetAttributeValue("Value", MovedPitch.ToString(CultureInfo.InvariantCulture));
        });
    }

    public byte[] ChangePluginState(byte[] bytes, EntityId device, byte[] stateBytes)
    {
        _ = device;
        return Edit(bytes, root =>
        {
            var state = root.Descendants("ProcessorState").First();
            state.Value = HexLinesCodec.Encode(stateBytes);
        });
    }

    public byte[] ChangeOpaque(byte[] bytes, EntityId track, int variant)
    {
        return Edit(bytes, root => FindTrack(root, RawId(track)).Add(
            new XElement("TrackDelay", new XElement("Value", new XAttribute("Value", variant == 1 ? "99" : "100")))));
    }

    private const string PluginId = "device:vst3:audiofx:11111111-2222-3333-4444-555555555555:78";

    private byte[] Edit(byte[] bytes, Action<XElement> edit)
    {
        var document = Assert.IsType<AlsDocument>(Adapter.Codec.Decode(bytes, FileName));
        var xdocument = XDocument.Parse(document.Xml.Text);
        edit(xdocument.Root!);
        var settings = new XmlWriterSettings
        {
            Encoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
            Indent = true,
            IndentChars = "  ",
            NewLineChars = "\n",
            NewLineHandling = NewLineHandling.None,
        };
        string text;
        using (var buffer = new MemoryStream())
        {
            using (var writer = XmlWriter.Create(buffer, settings))
            {
                xdocument.Save(writer);
            }

            text = Encoding.UTF8.GetString(buffer.ToArray());
        }

        var xml = LosslessXmlParser.Parse(text, AlsCodec.StreamId, AlsCodec.FormatIdValue, AlsCodec.ContainerKind);
        return Adapter.Codec.Encode(new AlsDocument(xml, document.Header));
    }

    private static string RawId(EntityId track) => track.LocalId[4..];

    private static string NoteIdText(EntityId note) => note.LocalId[(note.LocalId.LastIndexOf(':') + 1)..];

    private static XElement FindTrack(XElement root, string id)
    {
        return root.Descendants()
            .First(element => element.Parent?.Name.LocalName == "Tracks"
                && string.Equals(element.Attribute("Id")?.Value, id, StringComparison.Ordinal));
    }

    private static XElement FindClip(XElement root, string id)
    {
        return root.Descendants()
            .First(element => element.Name.LocalName is "MidiClip" or "AudioClip"
                && string.Equals(element.Attribute("Id")?.Value, id, StringComparison.Ordinal));
    }

    private static XElement FindNote(XElement root, string clipId, string noteId)
    {
        return FindClip(root, clipId).Descendants("MidiNoteEvent")
            .First(element => string.Equals(element.Attribute("NoteId")?.Value, noteId, StringComparison.Ordinal));
    }

    private static XElement BuildTrackElement(string name, string kind, string id)
    {
        return new XElement(
            kind,
            new XAttribute("Id", id),
            new XElement("LomId", new XAttribute("Value", "0")),
            new XElement(
                "Name",
                new XElement("EffectiveName", new XAttribute("Value", name)),
                new XElement("UserName", new XAttribute("Value", string.Empty)),
                new XElement("Annotation", new XAttribute("Value", string.Empty)),
                new XElement("MemorizedFirstClipName", new XAttribute("Value", string.Empty))),
            new XElement("Color", new XAttribute("Value", "0")),
            new XElement("AutomationEnvelopes", new XElement("Envelopes")),
            new XElement(
                "DeviceChain",
                new XElement(
                    "Mixer",
                    new XElement("On", new XElement("Manual", new XAttribute("Value", "true"))),
                    new XElement("Sends"),
                    new XElement("Speaker", new XElement("Manual", new XAttribute("Value", "true"))),
                    new XElement("SoloSink", new XAttribute("Value", "false")),
                    new XElement("Pan", new XElement("Manual", new XAttribute("Value", "0"))),
                    new XElement("Volume", new XElement("Manual", new XAttribute("Value", "0.5")))),
                new XElement("DeviceChain", new XElement("Devices")),
                new XElement("ClipTimeable", new XElement("ArrangerAutomation", new XElement("Events")))));
    }

    private static AlsFixtureBuilder CreateBaseBuilder()
    {
        var builder = AlsFixtureBuilder.Create();
        builder.WithTrack("Drums", "MidiTrack", 5)
            .WithBuiltinDevice("Compressor2", new Dictionary<string, double> { ["Threshold"] = 0.5, ["Ratio"] = 2.0 }, 13)
            .WithPluginDevice("Serum", PluginId, PluginStateBytes, 14)
            .WithMidiClip(2, 0, new AlsNote(1, 60, 0, 0.5, 100), new AlsNote(2, 64, 1, 0.25, 90));
        builder.WithTrack("Bass", "MidiTrack", 6);
        builder.WithTrack("Keys", "MidiTrack", 7);
        return builder;
    }
}