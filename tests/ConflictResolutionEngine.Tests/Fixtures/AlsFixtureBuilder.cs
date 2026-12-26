using System.Globalization;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using ConflictResolutionEngine.Formats.Ableton;
using ConflictResolutionEngine.Native.Codecs;

namespace ConflictResolutionEngine.Tests.Fixtures;

public sealed record AlsNote(
    int NoteId,
    int Pitch,
    double Time,
    double Duration,
    int Velocity = 100,
    int OffVelocity = 64,
    bool? IsEnabled = null);

public sealed record AlsAutomationEvent(string Kind, int Id, double Time, double Value);

/// <summary>
/// Synthetic Live 12-shaped <c>.als</c> builder for tests. Produces deterministic gzip XML with the
/// real element paths (<c>LiveSet/Tracks/&lt;kind&gt;Track/DeviceChain/Mixer/...</c>,
/// <c>PluginDevice/PluginDesc/Vst3PluginInfo/Preset/Vst3Preset/ProcessorState</c>, …).
/// </summary>
public sealed class AlsFixtureBuilder
{
    private const uint DeterministicMTime = 0x5F5E1000;

    private readonly XElement _ableton;
    private int _nextAutoId = 1000;

    private AlsFixtureBuilder(XElement ableton)
    {
        _ableton = ableton;
    }

    public XElement Root => _ableton;

    public XElement LiveSet => _ableton.Element("LiveSet")!;

    public static AlsFixtureBuilder Create()
    {
        var ableton = new XElement(
            "Ableton",
            new XAttribute("MajorVersion", "5"),
            new XAttribute("MinorVersion", "12.0.0"),
            new XAttribute("SchemaChangeCount", "3"),
            new XAttribute("Creator", "Ableton Live 12.0.2"),
            new XAttribute("Revision", "fixture-revision"),
            new XElement("LiveSet", new XElement("Tracks")));
        return new AlsFixtureBuilder(ableton);
    }

    public AlsFixtureBuilder Clone()
    {
        return new AlsFixtureBuilder(new XElement(_ableton)) { _nextAutoId = _nextAutoId };
    }

    public int NextAutoId()
    {
        return _nextAutoId++;
    }

    public AlsTrackBuilder WithTrack(string name, string kind = "MidiTrack", int? id = null)
    {
        var element = BuildTrackElement(name, kind, id);
        LiveSet.Element("Tracks")!.Add(element);
        return new AlsTrackBuilder(this, element);
    }

    public AlsFixtureBuilder WithMainTrack(string name = "Main", int? id = null)
    {
        LiveSet.Add(BuildTrackElement(name, "MainTrack", id));
        return this;
    }

    public AlsFixtureBuilder WithScene(string name, int? id = null)
    {
        var scenes = LiveSet.Element("Scenes");
        if (scenes is null)
        {
            scenes = new XElement("Scenes");
            LiveSet.Add(scenes);
        }

        scenes.Add(new XElement(
            "Scene",
            id is null ? null : new XAttribute("Id", id.Value.ToString(CultureInfo.InvariantCulture)),
            new XElement("Name", new XAttribute("Value", name))));
        return this;
    }

    public AlsFixtureBuilder WithLocator(string name, double time, int? id = null)
    {
        var locators = LiveSet.Element("Locators");
        if (locators is null)
        {
            locators = new XElement("Locators");
            LiveSet.Add(locators);
        }

        locators.Add(new XElement(
            "Locator",
            new XAttribute("Id", (id ?? NextAutoId()).ToString(CultureInfo.InvariantCulture)),
            new XElement("Name", new XAttribute("Value", name)),
            new XElement("Time", new XAttribute("Value", time.ToString("R", CultureInfo.InvariantCulture)))));
        return this;
    }

    /// <summary>Adds an element for every <see cref="AlsNoiseFields.Names"/> entry under every lifted entity.</summary>
    public AlsFixtureBuilder AddNoise(string value = "0")
    {
        foreach (var target in NoiseTargets())
        {
            foreach (var name in AlsNoiseFields.Names)
            {
                target.Add(new XElement(name, new XAttribute("Value", value)));
            }
        }

        return this;
    }
    /// <summary>Alias of <see cref="AddNoise"/> matching the plan's builder naming.</summary>
    public AlsFixtureBuilder WithNoise(string value = "0")
    {
        return AddNoise(value);
    }

    public AlsFixtureBuilder WithPluginDevice(AlsTrackBuilder track, string name, string pluginId, byte[] stateBytes, int? id = null)
    {
        ArgumentNullException.ThrowIfNull(track);
        track.WithPluginDevice(name, pluginId, stateBytes, id);
        return this;
    }

    public AlsFixtureBuilder WithBuiltinDevice(AlsTrackBuilder track, string kind, IReadOnlyDictionary<string, double> parameters, int? id = null)
    {
        ArgumentNullException.ThrowIfNull(track);
        track.WithBuiltinDevice(kind, parameters, id);
        return this;
    }

    public AlsFixtureBuilder WithMidiClip(AlsTrackBuilder track, int id, double startBeats, params AlsNote[] notes)
    {
        ArgumentNullException.ThrowIfNull(track);
        track.WithMidiClip(id, startBeats, notes);
        return this;
    }

    public AlsFixtureBuilder WithAudioClip(AlsTrackBuilder track, int id, double startBeats, string filePath, string relativePath, double lengthBeats = 4)
    {
        ArgumentNullException.ThrowIfNull(track);
        track.WithAudioClip(id, startBeats, filePath, relativePath, lengthBeats);
        return this;
    }

    public AlsFixtureBuilder WithAutomationEnvelope(AlsTrackBuilder track, int pointeeId, params AlsAutomationEvent[] events)
    {
        ArgumentNullException.ThrowIfNull(track);
        track.WithAutomationEnvelope(pointeeId, events);
        return this;
    }


    public string BuildXml()
    {
        var document = new XDocument(new XDeclaration("1.0", "utf-8", null), _ableton);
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

    public byte[] BuildBytes()
    {
        var payload = Encoding.UTF8.GetBytes(BuildXml());
        var header = new GzipHeader(0, DeterministicMTime, 0, 3, null, null, null);
        return GzipCodec.Compress(payload, header);
    }

    private static XElement BuildTrackElement(string name, string kind, int? id)
    {
        return new XElement(
            kind,
            id is null ? null : new XAttribute("Id", id.Value.ToString(CultureInfo.InvariantCulture)),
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
                    new XElement("Volume", new XElement("Manual", new XAttribute("Value", "0.5011872053")))),
                new XElement("DeviceChain", new XElement("Devices")),
                new XElement(
                    "ClipTimeable",
                    new XElement("ArrangerAutomation", new XElement("Events")))));
    }

    private IEnumerable<XElement> NoiseTargets()
    {
        foreach (var element in _ableton.Descendants())
        {
            var name = element.Name.LocalName;
            if (name is "LiveSet" or "MainTrack" or "MasterTrack" or "MidiClip" or "AudioClip"
                or "Scene" or "Locator" or "AutomationEnvelope" or "FloatEvent" or "EnumEvent"
                or "BoolEvent" or "MidiNoteEvent")
            {
                yield return element;
            }
            else if ((name.EndsWith("Track", StringComparison.Ordinal) && element.Parent?.Name.LocalName == "Tracks")
                || element.Parent?.Name.LocalName == "Devices")
            {
                yield return element;
            }
        }
    }
}
