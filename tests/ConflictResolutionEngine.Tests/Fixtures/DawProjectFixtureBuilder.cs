using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using ConflictResolutionEngine.Native.Text;

namespace ConflictResolutionEngine.Tests.Fixtures;

/// <summary>
/// Synthetic DAWproject (<c>.dawproject</c>) builder for tests. Produces a deterministic ZIP with
/// <c>metadata.xml</c>, a schema-shaped <c>project.xml</c> (transport, two tracks with channels and
/// mixer parameters, a <c>BuiltinDevice</c> with typed parameters and automation points, a
/// <c>Vst3Plugin</c> and a <c>ClapPlugin</c> with <c>State</c> file references, clips with notes,
/// warps and audio, scenes and markers), the state entries (a documented VST3 preset container and a
/// CLAP state file) and a tiny dummy audio entry.
/// </summary>
public sealed class DawProjectFixtureBuilder
{
    private static readonly DateTimeOffset BaseTime = new(2024, 5, 6, 7, 8, 10, TimeSpan.Zero);
    private static readonly string[] BinaryEntryOrder =
        ["audio/kick.wav", "plugins/p1.vstpreset", "plugins/p2.clapstate"];

    private readonly XElement _project;
    private readonly Dictionary<string, byte[]?> _binaries;

    private DawProjectFixtureBuilder(XElement project, Dictionary<string, byte[]?> binaries)
    {
        _project = project;
        _binaries = binaries;
    }

    public XElement Root => _project;

    public static DawProjectFixtureBuilder CreateRich()
    {
        var project = new XElement(
            "Project",
            new XAttribute("version", "1.0"),
            new XElement("Application", new XAttribute("name", "Bitwig Studio"), new XAttribute("version", "5.0.9")),
            new XElement(
                "Transport",
                new XElement(
                    "Tempo",
                    new XAttribute("id", "tempo"),
                    new XAttribute("name", "Tempo"),
                    new XAttribute("unit", "bpm"),
                    new XAttribute("min", "20"),
                    new XAttribute("max", "666"),
                    new XAttribute("value", "120")),
                new XElement(
                    "TimeSignature",
                    new XAttribute("id", "ts"),
                    new XAttribute("numerator", "4"),
                    new XAttribute("denominator", "4"),
                    new XAttribute("timeSignatureUnit", "beats"))),
            new XElement(
                "Structure",
                new XElement(
                    "Track",
                    new XAttribute("id", "t1"),
                    new XAttribute("name", "Drums"),
                    new XAttribute("contentType", "audio notes"),
                    new XAttribute("loaded", "true"),
                    new XAttribute("color", "#a2eabf"),
                    BuildChannel("c1", "regular", "0.8", "0.5", "false", BuildDevices())),
                new XElement(
                    "Track",
                    new XAttribute("id", "t2"),
                    new XAttribute("name", "Bass"),
                    new XAttribute("contentType", "notes"),
                    new XAttribute("loaded", "true"),
                    BuildChannel("c2", "regular", "0.6", "0.5", "false", null))),
            BuildArrangement(),
            new XElement(
                "Scenes",
                new XElement("Scene", new XAttribute("id", "s1"), new XAttribute("name", "Scene 1"), new XAttribute("color", "#ff0000")),
                new XElement("Scene", new XAttribute("id", "s2"), new XAttribute("name", "Scene 2"))));

        var binaries = new Dictionary<string, byte[]?>(StringComparer.Ordinal)
        {
            ["audio/kick.wav"] = BuildDummyWav(),
            ["plugins/p1.vstpreset"] = BuildVstPresetBytes(CreateStateBytes("p1")),
            ["plugins/p2.clapstate"] = CreateStateBytes("p2"),
        };
        return new DawProjectFixtureBuilder(project, binaries);
    }

    public DawProjectFixtureBuilder Clone()
    {
        var binaries = new Dictionary<string, byte[]?>(_binaries, StringComparer.Ordinal);
        return new DawProjectFixtureBuilder(new XElement(_project), binaries);
    }

    /// <summary>Replaces or adds a binary entry in the archive.</summary>
    public DawProjectFixtureBuilder WithEntry(string name, byte[] bytes)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        ArgumentNullException.ThrowIfNull(bytes);
        _binaries[name] = bytes;
        return this;
    }

    public byte[] BinaryEntry(string name)
    {
        return _binaries[name] ?? [];
    }

    public string BuildXml()
    {
        var document = new XDocument(new XDeclaration("1.0", "UTF-8", null), _project);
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
        var entries = new List<ZipEntryDocument>();
        var index = 0;
        entries.Add(ZipEntryDocument.CreateText(
            "metadata.xml",
            "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<MetaData>\n  <Title>Fixture</Title>\n</MetaData>\n",
            Timestamp(index++)));
        entries.Add(ZipEntryDocument.CreateText("project.xml", BuildXml(), Timestamp(index++)));
        foreach (var name in BinaryEntryOrder)
        {
            entries.Add(ZipEntryDocument.CreateBinary(name, _binaries[name] ?? [], Timestamp(index++)));
        }

        return new ZipProjectDocument(entries).Encode();
    }

    /// <summary>Deterministic pseudo-random bytes for state payloads.</summary>
    public static byte[] CreateStateBytes(string label, int length = 32)
    {
        var bytes = new byte[length];
        for (var index = 0; index < length; index++)
        {
            bytes[index] = (byte)((label.Length * 31) + (index * 17) + label[index % label.Length]);
        }

        return bytes;
    }

    /// <summary>
    /// Builds a minimal documented VST3 preset container: <c>VST3</c> header id, int32 version,
    /// 32-byte class id, int64 chunk-list offset; <c>List</c> chunk with <c>Comp</c>/<c>Cont</c>/
    /// <c>Prog</c>/<c>Info</c> entries.
    /// </summary>
    public static byte[] BuildVstPresetBytes(byte[] componentState)
    {
        ArgumentNullException.ThrowIfNull(componentState);
        var chunkIds = new[] { "Comp", "Cont", "Prog", "Info" };
        var chunkData = new[]
        {
            componentState,
            [0x01],
            [0x02],
            Encoding.ASCII.GetBytes("fixture"),
        };
        const int headerSize = 4 + 4 + 32 + 8;
        var listOffset = headerSize;
        var listSize = 4 + 4 + (chunkIds.Length * 20);
        var dataStart = listOffset + listSize;
        var chunkOffsets = new long[chunkIds.Length];
        var cursor = dataStart;
        for (var index = 0; index < chunkIds.Length; index++)
        {
            chunkOffsets[index] = cursor;
            cursor += chunkData[index].Length;
        }

        var output = new byte[cursor];
        Encoding.ASCII.GetBytes("VST3", output.AsSpan(0, 4));
        BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(4, 4), 1);
        Encoding.ASCII.GetBytes("FixtureComponentClassIdPadded32", output.AsSpan(8, 32));
        BinaryPrimitives.WriteInt64LittleEndian(output.AsSpan(40, 8), listOffset);
        Encoding.ASCII.GetBytes("List", output.AsSpan(listOffset, 4));
        BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(listOffset + 4, 4), chunkIds.Length);
        var entryOffset = listOffset + 8;
        for (var index = 0; index < chunkIds.Length; index++)
        {
            Encoding.ASCII.GetBytes(chunkIds[index], output.AsSpan(entryOffset, 4));
            BinaryPrimitives.WriteInt64LittleEndian(output.AsSpan(entryOffset + 4, 8), chunkOffsets[index]);
            BinaryPrimitives.WriteInt64LittleEndian(output.AsSpan(entryOffset + 12, 8), chunkData[index].Length);
            chunkData[index].CopyTo(output, (int)chunkOffsets[index]);
            entryOffset += 20;
        }

        return output;
    }

    private static DateTimeOffset Timestamp(int index)
    {
        return BaseTime.AddSeconds(index * 2);
    }

    private static byte[] BuildDummyWav()
    {
        return Encoding.ASCII.GetBytes("RIFF\x24\x00\x00\x00WAVEfmt dummy");
    }

    private static XElement BuildChannel(string id, string role, string volume, string pan, string solo, XElement? devices)
    {
        var channel = new XElement(
            "Channel",
            new XAttribute("id", id),
            new XAttribute("role", role),
            new XAttribute("solo", solo),
            new XAttribute("audioChannels", "2"));
        if (devices is not null)
        {
            channel.Add(devices);
        }

        channel.Add(new XElement("Mute", new XAttribute("value", "false")));
        channel.Add(new XElement("Pan", new XAttribute("unit", "normalized"), new XAttribute("value", pan)));
        channel.Add(new XElement("Volume", new XAttribute("unit", "linear"), new XAttribute("value", volume)));
        return channel;
    }

    private static XElement BuildDevices()
    {
        return new XElement(
            "Devices",
            new XElement(
                "BuiltinDevice",
                new XAttribute("id", "d1"),
                new XAttribute("deviceName", "Compressor"),
                new XAttribute("deviceRole", "audioFX"),
                new XAttribute("deviceVendor", "Builtin"),
                new XElement(
                    "Parameters",
                    new XElement(
                        "RealParameter",
                        new XAttribute("id", "p1"),
                        new XAttribute("name", "Threshold"),
                        new XAttribute("unit", "normalized"),
                        new XAttribute("min", "0"),
                        new XAttribute("max", "1"),
                        new XAttribute("value", "0.5"),
                        new XElement(
                            "Points",
                            new XElement("RealPoint", new XAttribute("time", "0"), new XAttribute("value", "0.5"), new XAttribute("interpolation", "linear")),
                            new XElement("RealPoint", new XAttribute("time", "2"), new XAttribute("value", "0.8"), new XAttribute("interpolation", "hold")))),
                    new XElement(
                        "BoolParameter",
                        new XAttribute("id", "p2"),
                        new XAttribute("name", "Enabled"),
                        new XAttribute("value", "true")),
                    new XElement(
                        "EnumParameter",
                        new XAttribute("id", "p3"),
                        new XAttribute("name", "Mode"),
                        new XAttribute("count", "2"),
                        new XAttribute("labels", "A B"),
                        new XAttribute("value", "1")))),
            new XElement(
                "Vst3Plugin",
                new XAttribute("id", "d2"),
                new XAttribute("deviceName", "Serum"),
                new XAttribute("deviceRole", "instrument"),
                new XAttribute("deviceID", "vst3:serum"),
                new XAttribute("pluginVersion", "1.2.3"),
                new XAttribute("loaded", "true"),
                new XElement(
                    "Parameters",
                    new XElement(
                        "RealParameter",
                        new XAttribute("id", "p4"),
                        new XAttribute("name", "Cutoff"),
                        new XAttribute("unit", "hertz"),
                        new XAttribute("min", "20"),
                        new XAttribute("max", "20000"),
                        new XAttribute("value", "440"))),
                new XElement("State", new XAttribute("path", "plugins/p1.vstpreset"))),
            new XElement(
                "ClapPlugin",
                new XAttribute("id", "d3"),
                new XAttribute("deviceName", "Test Delay"),
                new XAttribute("deviceRole", "audioFX"),
                new XAttribute("deviceID", "org.test.delay"),
                new XAttribute("pluginVersion", "1.0"),
                new XElement("State", new XAttribute("path", "plugins/p2.clapstate"))));
    }

    private static XElement BuildArrangement()
    {
        var notes = new XElement(
            "Notes",
            new XAttribute("id", "notes1"),
            BuildNote("0", "1", "0", "60", "0.787402", "0.5"),
            BuildNote("1", "0.5", "0", "64", "0.5", "0.5"));
        var warps = new XElement(
            "Warps",
            new XAttribute("id", "warps1"),
            new XAttribute("timeUnit", "beats"),
            new XAttribute("contentTimeUnit", "seconds"),
            new XElement("Warp", new XAttribute("time", "0"), new XAttribute("contentTime", "0")),
            new XElement("Warp", new XAttribute("time", "2"), new XAttribute("contentTime", "1.5")),
            new XElement(
                "Audio",
                new XAttribute("id", "audio1"),
                new XAttribute("algorithm", "stretch"),
                new XAttribute("channels", "2"),
                new XAttribute("duration", "2.5"),
                new XAttribute("sampleRate", "48000"),
                new XElement("File", new XAttribute("path", "audio/kick.wav"))));
        var clip1 = new XElement(
            "Clip",
            new XAttribute("id", "clip1"),
            new XAttribute("name", "Clip 1"),
            new XAttribute("time", "0"),
            new XAttribute("duration", "4"),
            new XAttribute("playStart", "0"),
            new XAttribute("loopStart", "0"),
            new XAttribute("loopEnd", "4"),
            new XAttribute("contentTimeUnit", "beats"),
            new XAttribute("fadeTimeUnit", "beats"),
            new XAttribute("fadeInTime", "0"),
            new XAttribute("fadeOutTime", "0"),
            new XAttribute("color", "#336699"),
            notes);
        var clip2 = new XElement(
            "Clip",
            new XAttribute("id", "clip2"),
            new XAttribute("name", "Audio Clip"),
            new XAttribute("time", "4"),
            new XAttribute("duration", "4"),
            new XAttribute("contentTimeUnit", "beats"),
            new XAttribute("fadeTimeUnit", "beats"),
            new XAttribute("fadeInTime", "0.01"),
            new XAttribute("fadeOutTime", "0.02"),
            new XAttribute("color", "#996633"),
            warps);
        var lanesT1 = new XElement(
            "Lanes",
            new XAttribute("id", "lanes-t1"),
            new XAttribute("track", "t1"),
            new XElement("Clips", new XAttribute("id", "clips1"), clip1, clip2));
        var lanesT2 = new XElement(
            "Lanes",
            new XAttribute("id", "lanes-t2"),
            new XAttribute("track", "t2"),
            new XElement("Clips", new XAttribute("id", "clips2")));
        var lanes = new XElement(
            "Lanes",
            new XAttribute("id", "lanes0"),
            new XAttribute("timeUnit", "beats"),
            lanesT1,
            lanesT2);
        var markers = new XElement(
            "Markers",
            new XAttribute("id", "markers1"),
            new XElement("Marker", new XAttribute("id", "m1"), new XAttribute("name", "Intro"), new XAttribute("time", "0")),
            new XElement("Marker", new XAttribute("id", "m2"), new XAttribute("name", "Verse"), new XAttribute("time", "8")));
        return new XElement(
            "Arrangement",
            new XAttribute("id", "arr1"),
            lanes,
            markers);
    }

    private static XElement BuildNote(string time, string duration, string channel, string key, string vel, string rel)
    {
        return new XElement(
            "Note",
            new XAttribute("time", time),
            new XAttribute("duration", duration),
            new XAttribute("channel", channel),
            new XAttribute("key", key),
            new XAttribute("vel", vel),
            new XAttribute("rel", rel));
    }
}
