using System.Globalization;
using System.Xml.Linq;
using ConflictResolutionEngine.Native.Codecs;

namespace ConflictResolutionEngine.Tests.Fixtures;

/// <summary>Fluent editor for one synthetic track element inside <see cref="AlsFixtureBuilder"/>.</summary>
public sealed class AlsTrackBuilder
{
    private readonly AlsFixtureBuilder _fixture;
    private readonly XElement _element;

    internal AlsTrackBuilder(AlsFixtureBuilder fixture, XElement element)
    {
        _fixture = fixture;
        _element = element;
    }

    public XElement Element => _element;

    public AlsFixtureBuilder Fixture => _fixture;

    public AlsTrackBuilder SetName(string name)
    {
        _element.Element("Name")!.Element("EffectiveName")!.SetAttributeValue("Value", name);
        return this;
    }

    public AlsTrackBuilder SetVolume(double value)
    {
        SetValue("DeviceChain/Mixer/Volume/Manual", value);
        return this;
    }

    public AlsTrackBuilder SetPan(double value)
    {
        SetValue("DeviceChain/Mixer/Pan/Manual", value);
        return this;
    }

    public AlsTrackBuilder SetMuted(bool value)
    {
        SetValue("DeviceChain/Mixer/On/Manual", value);
        return this;
    }

    public AlsTrackBuilder SetSoloed(bool value)
    {
        SetValue("DeviceChain/Mixer/SoloSink", value);
        return this;
    }

    public AlsTrackBuilder SetSpeakerOn(bool value)
    {
        SetValue("DeviceChain/Mixer/Speaker/Manual", value);
        return this;
    }

    public AlsTrackBuilder SetColor(int value)
    {
        _element.Element("Color")!.SetAttributeValue("Value", value.ToString(CultureInfo.InvariantCulture));
        return this;
    }

    public AlsTrackBuilder WithSend(int holderId, double value)
    {
        Sends.Add(new XElement(
            "TrackSendHolder",
            new XAttribute("Id", holderId.ToString(CultureInfo.InvariantCulture)),
            new XElement("Send", new XElement("Manual", new XAttribute("Value", Format(value)))),
            new XElement("EnabledByUser", new XAttribute("Value", "true"))));
        return this;
    }

    public AlsTrackBuilder WithPluginDevice(string name, string pluginId, byte[] stateBytes, int? id = null)
    {
        var deviceId = id ?? _fixture.NextAutoId();
        Devices.Add(new XElement(
            "PluginDevice",
            new XAttribute("Id", deviceId.ToString(CultureInfo.InvariantCulture)),
            new XElement("On", new XElement("Manual", new XAttribute("Value", "true"))),
            new XElement("UserName", new XAttribute("Value", name)),
            new XElement("PresetName", new XAttribute("Value", name + " preset")),
            new XElement(
                "PluginDesc",
                new XElement(
                    "Vst3PluginInfo",
                    new XAttribute("Id", "0"),
                    new XElement("Name", new XAttribute("Value", name)),
                    new XElement("Vendor", new XAttribute("Value", "Test Vendor")),
                    new XElement("BranchDeviceId", new XAttribute("Value", pluginId)),
                    new XElement(
                        "Preset",
                        new XElement(
                            "Vst3Preset",
                            new XAttribute("Id", "8"),
                            new XElement(
                                "Uid",
                                new XElement("Fields.0", new XAttribute("Value", "1448301658")),
                                new XElement("Fields.1", new XAttribute("Value", "1095326287")),
                                new XElement("Fields.2", new XAttribute("Value", "2054123109")),
                                new XElement("Fields.3", new XAttribute("Value", "542143087"))),
                            new XElement("ProcessorState", HexLinesCodec.Encode(stateBytes))))))));
        return this;
    }

    public AlsTrackBuilder WithBuiltinDevice(string kind, IReadOnlyDictionary<string, double> parameters, int? id = null)
    {
        var deviceId = id ?? _fixture.NextAutoId();
        var device = new XElement(
            kind,
            new XAttribute("Id", deviceId.ToString(CultureInfo.InvariantCulture)),
            new XElement("On", new XElement("Manual", new XAttribute("Value", "true"))),
            new XElement("UserName", new XAttribute("Value", kind)),
            new XElement("PresetName", new XAttribute("Value", kind + " preset")));
        foreach (var pair in parameters)
        {
            device.Add(new XElement(
                pair.Key,
                new XElement("Manual", new XAttribute("Value", Format(pair.Value)))));
        }

        device.Add(new XElement("Link", new XAttribute("Value", "0.25")));
        Devices.Add(device);
        return this;
    }

    private XElement Devices => _element.Element("DeviceChain")!.Element("DeviceChain")!.Element("Devices")!;

    private XElement Sends => _element.Element("DeviceChain")!.Element("Mixer")!.Element("Sends")!;

    private void SetValue(string path, object value)
    {
        var current = _element;
        foreach (var segment in path.Split('/'))
        {
            current = current.Element(segment)
                ?? throw new InvalidOperationException($"Track element has no path '{path}'.");
        }

        current.SetAttributeValue("Value", Format(value));
    }

    private static string Format(object value)
    {
        return value switch
        {
            bool boolean => boolean ? "true" : "false",
            double number => number.ToString("R", CultureInfo.InvariantCulture),
            int integer => integer.ToString(CultureInfo.InvariantCulture),
            string text => text,
            _ => Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty,
        };
    }

    public AlsTrackBuilder WithMidiClip(int id, double startBeats, params AlsNote[] notes)
    {
        return WithMidiClip(id, startBeats, "Clip " + id.ToString(CultureInfo.InvariantCulture), notes);
    }

    public AlsTrackBuilder WithMidiClip(int id, double startBeats, string name, params AlsNote[] notes)
    {
        ArrangerEvents.Add(BuildMidiClip(id, name, startBeats, notes));
        return this;
    }

    public AlsTrackBuilder WithSessionMidiClip(int slotId, int id, double startBeats, params AlsNote[] notes)
    {
        var clipSlots = _element.Element("ClipSlots");
        if (clipSlots is null)
        {
            clipSlots = new XElement("ClipSlots");
            _element.Add(clipSlots);
        }

        clipSlots.Add(new XElement(
            "ClipSlot",
            new XAttribute("Id", slotId.ToString(CultureInfo.InvariantCulture)),
            BuildMidiClip(id, "Clip " + id.ToString(CultureInfo.InvariantCulture), startBeats, notes)));
        return this;
    }

    public AlsTrackBuilder WithAudioClip(int id, double startBeats, string filePath, string relativePath, double lengthBeats = 4)
    {
        var clip = new XElement(
            "AudioClip",
            new XAttribute("Id", id.ToString(CultureInfo.InvariantCulture)),
            new XElement("LomId", new XAttribute("Value", "0")),
            new XElement("CurrentStart", new XAttribute("Value", Format(startBeats))),
            new XElement("CurrentEnd", new XAttribute("Value", Format(startBeats + lengthBeats))),
            new XElement(
                "Loop",
                new XElement("LoopStart", new XAttribute("Value", Format(startBeats))),
                new XElement("LoopEnd", new XAttribute("Value", Format(startBeats + lengthBeats))),
                new XElement("LoopOn", new XAttribute("Value", "false"))),
            new XElement("Name", new XAttribute("Value", "Audio " + id.ToString(CultureInfo.InvariantCulture))),
            new XElement("Color", new XAttribute("Value", "10")),
            new XElement("Disabled", new XAttribute("Value", "false")),
            new XElement("IsWarped", new XAttribute("Value", "false")),
            new XElement(
                "SampleRef",
                new XElement(
                    "FileRef",
                    new XElement("RelativePath", new XAttribute("Value", relativePath)),
                    new XElement("Path", new XAttribute("Value", filePath)))));
        ArrangerEvents.Add(clip);
        return this;
    }

    public AlsTrackBuilder WithAutomationEnvelope(int pointeeId, params AlsAutomationEvent[] events)
    {
        var envelopes = _element.Element("AutomationEnvelopes")!.Element("Envelopes")!;
        var envelopeId = envelopes.Elements("AutomationEnvelope").Count();
        var eventsElement = new XElement("Events");
        foreach (var automationEvent in events)
        {
            eventsElement.Add(new XElement(
                automationEvent.Kind,
                new XAttribute("Id", automationEvent.Id.ToString(CultureInfo.InvariantCulture)),
                new XAttribute("Time", Format(automationEvent.Time)),
                new XAttribute("Value", Format(automationEvent.Value))));
        }

        envelopes.Add(new XElement(
            "AutomationEnvelope",
            new XAttribute("Id", envelopeId.ToString(CultureInfo.InvariantCulture)),
            new XElement(
                "EnvelopeTarget",
                new XElement("PointeeId", new XAttribute("Value", pointeeId.ToString(CultureInfo.InvariantCulture)))),
            new XElement("Automation", eventsElement)));
        return this;
    }

    public XElement? FindDevice(int id)
    {
        var key = id.ToString(CultureInfo.InvariantCulture);
        return _element.Descendants().FirstOrDefault(element =>
            element.Parent?.Name.LocalName == "Devices"
            && string.Equals(element.Attribute("Id")?.Value, key, StringComparison.Ordinal));
    }

    public XElement? FindClip(int id)
    {
        var key = id.ToString(CultureInfo.InvariantCulture);
        return _element.Descendants().FirstOrDefault(element =>
            element.Name.LocalName is "MidiClip" or "AudioClip"
            && string.Equals(element.Attribute("Id")?.Value, key, StringComparison.Ordinal));
    }

    public XElement? FindNote(int clipId, int noteId)
    {
        var key = noteId.ToString(CultureInfo.InvariantCulture);
        return FindClip(clipId)?.Descendants("MidiNoteEvent")
            .FirstOrDefault(element => string.Equals(element.Attribute("NoteId")?.Value, key, StringComparison.Ordinal));
    }

    private XElement ArrangerEvents =>
        _element.Element("DeviceChain")!.Element("ClipTimeable")!.Element("ArrangerAutomation")!.Element("Events")!;

    private static XElement BuildMidiClip(int id, string name, double startBeats, AlsNote[] notes)
    {
        var length = notes.Length == 0 ? 4.0 : Math.Max(1.0, notes.Max(note => note.Time + note.Duration));
        var clip = new XElement(
            "MidiClip",
            new XAttribute("Id", id.ToString(CultureInfo.InvariantCulture)),
            new XElement("LomId", new XAttribute("Value", "0")),
            new XElement("CurrentStart", new XAttribute("Value", Format(startBeats))),
            new XElement("CurrentEnd", new XAttribute("Value", Format(startBeats + length))),
            new XElement(
                "Loop",
                new XElement("LoopStart", new XAttribute("Value", Format(startBeats))),
                new XElement("LoopEnd", new XAttribute("Value", Format(startBeats + length))),
                new XElement("LoopOn", new XAttribute("Value", "false"))),
            new XElement("Name", new XAttribute("Value", name)),
            new XElement("Color", new XAttribute("Value", "26")),
            new XElement("Disabled", new XAttribute("Value", "false")),
            new XElement("IsWarped", new XAttribute("Value", "true")),
            new XElement("VelocityAmount", new XAttribute("Value", "0")));
        var notesElement = new XElement("Notes", new XElement("KeyTracks"));
        var keyTracks = notesElement.Element("KeyTracks")!;
        var keyTrackId = 0;
        foreach (var group in notes.GroupBy(note => note.Pitch).OrderBy(group => group.Key))
        {
            var keyTrack = new XElement(
                "KeyTrack",
                new XAttribute("Id", keyTrackId.ToString(CultureInfo.InvariantCulture)),
                new XElement("Notes"));
            var keyNotes = keyTrack.Element("Notes")!;
            foreach (var note in group.OrderBy(note => note.NoteId))
            {
                var noteElement = new XElement(
                    "MidiNoteEvent",
                    new XAttribute("Time", Format(note.Time)),
                    new XAttribute("Duration", Format(note.Duration)),
                    new XAttribute("Velocity", note.Velocity.ToString(CultureInfo.InvariantCulture)),
                    new XAttribute("OffVelocity", note.OffVelocity.ToString(CultureInfo.InvariantCulture)),
                    new XAttribute("NoteId", note.NoteId.ToString(CultureInfo.InvariantCulture)));
                if (note.IsEnabled is { } enabled)
                {
                    noteElement.SetAttributeValue("IsEnabled", enabled ? "true" : "false");
                }

                keyNotes.Add(noteElement);
            }

            keyTrack.Add(new XElement("MidiKey", new XAttribute("Value", group.Key.ToString(CultureInfo.InvariantCulture))));
            keyTracks.Add(keyTrack);
            keyTrackId++;
        }

        var nextNoteId = notes.Length == 0 ? 1 : notes.Max(note => note.NoteId) + 1;
        notesElement.Add(new XElement(
            "NoteIdGenerator",
            new XElement("NextId", new XAttribute("Value", nextNoteId.ToString(CultureInfo.InvariantCulture)))));
        clip.Add(notesElement);
        return clip;
    }
}
