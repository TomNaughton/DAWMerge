using System.Globalization;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using ConflictResolutionEngine.Core.Abstractions;
using ConflictResolutionEngine.Core.Model;
using ConflictResolutionEngine.Formats.DawProject;
using ConflictResolutionEngine.Native.Text;
using ConflictResolutionEngine.Tests.Fixtures;

namespace ConflictResolutionEngine.Tests.Merge;

/// <summary>DAWproject fixture with three tracks, a MIDI clip and a VST3 plugin device.</summary>
public sealed class DawProjectMergeFixture : IMergeFixture
{
    private const string XmlEntryName = ZipProjectDocument.ProjectXmlEntryName;

    public string Name => "dawproject";

    public IProjectAdapter Adapter { get; } = new DawProjectAdapter();

    public string FileName => "project.dawproject";

    public byte[] Base => CreateBaseBuilder().BuildBytes();

    public EntityId TrackA { get; } = new(EntityKind.Track, "dp:t1");

    public EntityId TrackB { get; } = new(EntityKind.Track, "dp:t2");

    public EntityId TrackC { get; } = new(EntityKind.Track, "dp:t3");

    public EntityId ClipA { get; } = new(EntityKind.Clip, "dp:clip1");

    public EntityId PluginDevice { get; } = new(EntityKind.Device, "dp:d2");

    public EntityId NoteA1 { get; } = new(
        EntityKind.MidiNote,
        "~n:note:dp:clip1:" + ContentHash.OfString("0|60|0|1|0.787402").ShortHex);

    public string NotePitchField => "note.key";

    public string NoteVelocityField => "note.vel";

    public string VolumeField => "mixer.volume";

    public string PanField => "mixer.pan";

    public double ChangedNoteVelocity => 0.9;

    public int AddedNotePitch => 67;

    public int MovedPitch => 61;

    public string AddedTrackToken => "t9";

    public ProjectGraph Lift(byte[] bytes)
    {
        var document = Adapter.Codec.Decode(bytes, FileName);
        return Adapter.Lift(document, LiftOptions.Default, CancellationToken.None);
    }

    public byte[] EditTrackName(byte[] bytes, EntityId track, string name)
    {
        return Edit(bytes, root => FindTrack(root, RawId(track)).SetAttributeValue("name", name));
    }

    public byte[] EditTrackVolume(byte[] bytes, EntityId track, double value)
    {
        return Edit(bytes, root => FindTrack(root, RawId(track))
            .Element("Channel")!
            .Element("Volume")!
            .SetAttributeValue("value", value.ToString("R", CultureInfo.InvariantCulture)));
    }

    public byte[] EditTrackPan(byte[] bytes, EntityId track, double value)
    {
        return Edit(bytes, root => FindTrack(root, RawId(track))
            .Element("Channel")!
            .Element("Pan")!
            .SetAttributeValue("value", value.ToString("R", CultureInfo.InvariantCulture)));
    }

    public byte[] AddTrack(byte[] bytes, string token, string name)
    {
        return Edit(bytes, root => root.Element("Structure")!.Add(BuildTrackElement(token, name)));
    }

    public byte[] RemoveTrack(byte[] bytes, EntityId track)
    {
        return Edit(bytes, root => FindTrack(root, RawId(track)).Remove());
    }

    public byte[] ReorderTracks(byte[] bytes, params EntityId[] order)
    {
        return Edit(bytes, root =>
        {
            var structure = root.Element("Structure")!;
            var nodes = structure.Elements("Track").ToList();
            var byRaw = new Dictionary<string, XElement>(StringComparer.Ordinal);
            foreach (var node in nodes)
            {
                if (node.Attribute("id")?.Value is { } id)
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
                structure.Add(byRaw[raw]);
            }

            foreach (var node in nodes)
            {
                if (node.Attribute("id")?.Value is { } id && !chosen.Contains(id))
                {
                    structure.Add(node);
                }
            }
        });
    }

    public byte[] AddTrailingNote(byte[] bytes)
    {
        return Edit(bytes, root => FindClip(root, "clip1").Element("Notes")!.Add(new XElement(
            "Note",
            new XAttribute("time", "2"),
            new XAttribute("duration", "0.5"),
            new XAttribute("channel", "0"),
            new XAttribute("key", AddedNotePitch.ToString(CultureInfo.InvariantCulture)),
            new XAttribute("vel", "0.8"),
            new XAttribute("rel", "0.5"))));
    }

    public byte[] ChangeNoteVelocity(byte[] bytes, EntityId note)
    {
        _ = note;
        return Edit(bytes, root => FindNote(root, "clip1", "60", "0")
            .SetAttributeValue("vel", ChangedNoteVelocity.ToString("R", CultureInfo.InvariantCulture)));
    }

    public byte[] RemoveNote(byte[] bytes, EntityId note)
    {
        _ = note;
        return Edit(bytes, root => FindNote(root, "clip1", "60", "0").Remove());
    }

    public byte[] ChangeNotePitch(byte[] bytes, EntityId note)
    {
        _ = note;
        return Edit(bytes, root => FindNote(root, "clip1", "60", "0")
            .SetAttributeValue("key", MovedPitch.ToString(CultureInfo.InvariantCulture)));
    }

    public byte[] ChangePluginState(byte[] bytes, EntityId device, byte[] stateBytes)
    {
        _ = device;
        return Edit(bytes, null, binaries => binaries["plugins/p1.vstpreset"] = stateBytes);
    }

    public byte[] ChangeOpaque(byte[] bytes, EntityId track, int variant)
    {
        return Edit(bytes, root => FindTrack(root, RawId(track)).Add(
            new XElement("TrackDelay", new XAttribute("value", variant == 1 ? "99" : "100"))));
    }

    /// <summary>Adds a track with a Vst3Plugin device whose state lives in a new archive entry.</summary>
    public byte[] AddTrackWithPluginState(byte[] bytes, string token, string name, string statePath, byte[] stateBytes)
    {
        return Edit(
            bytes,
            root => root.Element("Structure")!.Add(new XElement(
                "Track",
                new XAttribute("id", token),
                new XAttribute("name", name),
                new XAttribute("contentType", "notes"),
                new XAttribute("loaded", "true"),
                new XElement(
                    "Channel",
                    new XAttribute("id", "c-" + token),
                    new XAttribute("role", "regular"),
                    new XElement(
                        "Devices",
                        new XElement(
                            "Vst3Plugin",
                            new XAttribute("id", "d-" + token),
                            new XAttribute("deviceName", "Imported"),
                            new XAttribute("deviceRole", "audioFX"),
                            new XAttribute("deviceID", "vst3:imported"),
                            new XAttribute("pluginVersion", "1.0"),
                            new XElement("State", new XAttribute("path", statePath)))),
                    new XElement("Mute", new XAttribute("value", "false")),
                    new XElement("Pan", new XAttribute("unit", "normalized"), new XAttribute("value", "0.5")),
                    new XElement("Volume", new XAttribute("unit", "linear"), new XAttribute("value", "0.6"))))),
            binaries => binaries[statePath] = stateBytes);
    }

    /// <summary>Returns the binary entries of a DAWproject archive (test inspection helper).</summary>
    public IReadOnlyDictionary<string, byte[]> BinaryEntries(byte[] bytes)
    {
        var document = Assert.IsType<ZipProjectDocument>(Adapter.Codec.Decode(bytes, FileName));
        var result = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        foreach (var entry in document.Entries)
        {
            if (!entry.IsText)
            {
                result[entry.Name] = entry.Bytes ?? [];
            }
        }

        return result;
    }

    private byte[] Edit(
        byte[] bytes,
        Action<XElement>? projectEdit,
        Action<Dictionary<string, byte[]>>? binaryEdit = null)
    {
        var document = Assert.IsType<ZipProjectDocument>(Adapter.Codec.Decode(bytes, FileName));
        var projectEntry = document.TryGetEntry(XmlEntryName)!;
        var xdocument = XDocument.Parse(projectEntry.Xml!.Text);
        projectEdit?.Invoke(xdocument.Root!);
        var newText = Serialize(xdocument);
        var binaries = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        foreach (var entry in document.Entries)
        {
            if (!entry.IsText)
            {
                binaries[entry.Name] = entry.Bytes ?? [];
            }
        }

        binaryEdit?.Invoke(binaries);
        var entries = new List<ZipEntryDocument>();
        var written = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in document.Entries)
        {
            if (string.Equals(entry.Name, XmlEntryName, StringComparison.Ordinal))
            {
                entries.Add(ZipEntryDocument.CreateText(entry.Name, newText, entry.LastWriteTime, entry.ExternalAttributes));
            }
            else if (entry.IsText)
            {
                entries.Add(ZipEntryDocument.CreateText(entry.Name, entry.Text ?? string.Empty, entry.LastWriteTime, entry.ExternalAttributes));
            }
            else if (binaries.TryGetValue(entry.Name, out var data))
            {
                entries.Add(ZipEntryDocument.CreateBinary(entry.Name, data, entry.LastWriteTime, entry.ExternalAttributes));
                written.Add(entry.Name);
            }
        }

        foreach (var pair in binaries)
        {
            if (!written.Contains(pair.Key))
            {
                entries.Add(ZipEntryDocument.CreateBinary(pair.Key, pair.Value, ZipProjectDocument.NewEntryTimestamp));
            }
        }

        return new ZipProjectDocument(entries, document.FormatId, document.ContainerKind).Encode();
    }

    private static string Serialize(XDocument document)
    {
        var settings = new XmlWriterSettings
        {
            Encoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
            Indent = true,
            IndentChars = "  ",
            NewLineChars = "\n",
            NewLineHandling = NewLineHandling.None,
        };
        using var buffer = new MemoryStream();
        using (var writer = XmlWriter.Create(buffer, settings))
        {
            document.Save(writer);
        }

        return Encoding.UTF8.GetString(buffer.ToArray());
    }

    private static string RawId(EntityId track) => track.LocalId[3..];

    private static XElement FindTrack(XElement root, string id)
    {
        return root.Descendants("Track").First(element =>
            string.Equals(element.Attribute("id")?.Value, id, StringComparison.Ordinal));
    }

    private static XElement FindClip(XElement root, string id)
    {
        return root.Descendants("Clip").First(element =>
            string.Equals(element.Attribute("id")?.Value, id, StringComparison.Ordinal));
    }

    private static XElement FindNote(XElement root, string clipId, string key, string time)
    {
        return FindClip(root, clipId).Element("Notes")!.Elements("Note").First(element =>
            string.Equals(element.Attribute("key")?.Value, key, StringComparison.Ordinal)
            && string.Equals(element.Attribute("time")?.Value, time, StringComparison.Ordinal));
    }

    private static XElement BuildTrackElement(string id, string name)
    {
        return new XElement(
            "Track",
            new XAttribute("id", id),
            new XAttribute("name", name),
            new XAttribute("contentType", "notes"),
            new XAttribute("loaded", "true"),
            new XElement(
                "Channel",
                new XAttribute("id", "c-" + id),
                new XAttribute("role", "regular"),
                new XAttribute("solo", "false"),
                new XAttribute("audioChannels", "2"),
                new XElement("Mute", new XAttribute("value", "false")),
                new XElement("Pan", new XAttribute("unit", "normalized"), new XAttribute("value", "0.5")),
                new XElement("Volume", new XAttribute("unit", "linear"), new XAttribute("value", "0.6"))));
    }

    private static DawProjectFixtureBuilder CreateBaseBuilder()
    {
        var builder = DawProjectFixtureBuilder.CreateRich();
        builder.Root.Element("Structure")!.Add(BuildTrackElement("t3", "Keys"));
        return builder;
    }
}