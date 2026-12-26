using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using ConflictResolutionEngine.Formats.Reaper;
using ConflictResolutionEngine.Native.Codecs;

namespace ConflictResolutionEngine.Tests.Fixtures;

/// <summary>A synthetic MIDI note for <see cref="RppFixtureBuilder"/> (ticks relative to the item start).</summary>
public sealed record RppMidiNoteSpec(long OnTicks, long OffTicks, int Pitch, int Velocity, int Channel = 0);

/// <summary>A synthetic envelope point for <see cref="RppFixtureBuilder"/>.</summary>
public sealed record RppPointSpec(double Time, double Value, int Shape = 0, double Tension = 0.0);

/// <summary>Mutable chunk block used by <see cref="RppFixtureBuilder"/>; entries keep native line/chunk order.</summary>
internal sealed class RppFixtureBlock
{
    public RppFixtureBlock(string header)
    {
        Header = header;
    }

    public string Header { get; }

    public List<object> Entries { get; } = [];

    public List<RppPointSpec>? Points { get; set; }

    public bool AllowNoise { get; set; } = true;

    public void AddLine(string line)
    {
        Entries.Add(line);
    }

    public RppFixtureBlock AddBlock(string header)
    {
        var block = new RppFixtureBlock(header);
        Entries.Add(block);
        return block;
    }

    public RppFixtureBlock Clone()
    {
        var copy = new RppFixtureBlock(Header) { AllowNoise = AllowNoise, Points = Points?.ToList() };
        foreach (var entry in Entries)
        {
            copy.Entries.Add(entry is RppFixtureBlock block ? block.Clone() : entry);
        }

        return copy;
    }
}

/// <summary>
/// Synthetic REAPER <c>.rpp</c> builder for tests. Emits a <c>&lt;REAPER_PROJECT</c> text with
/// <c>TEMPO</c>, <c>TEMPOENVEX</c>, tracks (with folder nesting via nested <c>&lt;TRACK&gt;</c>
/// chunks), an <c>&lt;FXCHAIN&gt;</c> with <c>BYPASS</c>/<c>FXID</c> and base64 plugin payloads,
/// audio and MIDI items, an envelope and optional noise structs. All GUIDs are deterministic functions
/// of the seed and a label, so graphs are reproducible.
/// </summary>
public sealed class RppFixtureBuilder
{
    private readonly string _seed;
    private readonly RppFixtureBlock _root;
    private bool _noise;
    private string _noiseValue = "0";
    private int _ptSelected;
    private int _trackOrdinal;

    private RppFixtureBuilder(string seed, RppFixtureBlock root)
    {
        _seed = seed;
        _root = root;
    }

    internal string Seed => _seed;

    /// <summary>Deterministic braced GUID for <paramref name="label"/> under <paramref name="seed"/>.</summary>
    public static string GuidFor(string seed, string label)
    {
        return RppGuid.FormatFromSeed(seed + ":" + label);
    }

    /// <summary>Deterministic pseudo-random plugin state payload for tests.</summary>
    public static byte[] CreateStateBytes(string seed, string label, int length = 64)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(seed + ":" + label));
        var bytes = new byte[length];
        for (var index = 0; index < length; index++)
        {
            bytes[index] = (byte)(hash[index % hash.Length] ^ index);
        }

        return bytes;
    }

    /// <summary>Creates an empty project with the header, tempo, tempo envelope, loop, length and sample rate.</summary>
    public static RppFixtureBuilder Create(string seed = "fixture")
    {
        var root = new RppFixtureBlock("<REAPER_PROJECT 0.1 \"7.0/win64\" 1700000000");
        root.AddLine("RIPPLE 0");
        root.AddLine("TEMPO 120 4 4");
        var tempoEnvelope = root.AddBlock("<TEMPOENVEX");
        tempoEnvelope.AddLine("EGUID " + GuidFor(seed, "tempo-env"));
        tempoEnvelope.AddLine("ACT 1 -1");
        tempoEnvelope.AddLine("VIS 1 1 1");
        tempoEnvelope.AddLine("LANEHEIGHT 0 0");
        tempoEnvelope.AddLine("ARM 0");
        tempoEnvelope.AddLine("DEFSHAPE 0 -1 -1");
        tempoEnvelope.AddLine("PT 0 120 0 4 4");
        root.AddLine("LOOP 0 16");
        root.AddLine("PROJECT_LENGTH 16");
        root.AddLine("SAMPLERATE 48000 1 0");
        return new RppFixtureBuilder(seed, root);
    }

    /// <summary>Rich fixture: a Drums folder track with VST3+CLAP FX, audio+MIDI items, envelope and a child track, plus Bass.</summary>
    public static RppFixtureBuilder CreateRich(string seed = "fixture")
    {
        var builder = Create(seed);
        builder.WithTrack("Drums", GuidFor(seed, "drums"))
            .WithPluginVst3(
                "VST3: Test Synth (Synthetic)",
                @"C:\Plugins\test_synth.vst3",
                "Init Preset",
                CreateStateBytes(seed, "vst"),
                GuidFor(seed, "fx-vst"))
            .WithPluginClap(
                "CLAP: Test Delay (Synthetic)",
                @"C:\Plugins\test_delay.clap",
                "Preset A",
                CreateStateBytes(seed, "clap"),
                GuidFor(seed, "fx-clap"),
                bypassed: true)
            .WithAudioItem("Kick", 0, 4, "audio/kick.wav", GuidFor(seed, "item-kick"), notes: "item note")
            .WithMidiItem(
                "Notes",
                8,
                4,
                [new RppMidiNoteSpec(0, 480, 60, 100), new RppMidiNoteSpec(480, 1440, 64, 80)],
                GuidFor(seed, "item-midi"))
            .WithEnvelope("VOLENV2", new RppPointSpec(0, 1.0, 0, 0), new RppPointSpec(2, 0.5, 1, 0.25))
            .WithChildTrack("Drums Child", GuidFor(seed, "drums-child"));
        builder.WithTrack("Bass", GuidFor(seed, "bass"));
        return builder;
    }

    public RppFixtureBuilder Clone()
    {
        var clone = new RppFixtureBuilder(_seed, _root.Clone())
        {
            _noise = _noise,
            _noiseValue = _noiseValue,
            _ptSelected = _ptSelected,
            _trackOrdinal = _trackOrdinal,
        };
        return clone;
    }

    /// <summary>Enables noise structs inside every chunk (and the per-point <c>selected</c> flag value).</summary>
    public RppFixtureBuilder WithNoise(string value = "0", int ptSelected = 0)
    {
        _noise = true;
        _noiseValue = value;
        _ptSelected = ptSelected;
        return this;
    }

    /// <summary>Disables noise emission (the default).</summary>
    public RppFixtureBuilder WithoutNoise()
    {
        _noise = false;
        return this;
    }

    public RppTrackBuilder WithTrack(string name, string? guidToken = null, bool omitGuid = false)
    {
        var block = CreateTrackBlock(name, guidToken, omitGuid);
        _root.Entries.Add(block);
        return new RppTrackBuilder(this, block, name);
    }

    public string BuildText()
    {
        var builder = new StringBuilder();
        WriteBlock(builder, _root, 0);
        return builder.ToString();
    }

    public byte[] BuildBytes()
    {
        return Encoding.UTF8.GetBytes(BuildText());
    }

    internal RppFixtureBlock CreateTrackBlock(string name, string? guidToken, bool omitGuid)
    {
        var ordinal = _trackOrdinal++;
        var resolvedGuid = guidToken ?? GuidFor(_seed, string.Create(CultureInfo.InvariantCulture, $"track:{ordinal}:{name}"));
        var block = new RppFixtureBlock(omitGuid ? "<TRACK" : "<TRACK " + resolvedGuid);
        block.AddLine("NAME " + Quote(name));
        block.AddLine("PEAKCOL 16576");
        block.AddLine("BEAT 0");
        block.AddLine("VOLPAN 0.75 -0.25 1 -1");
        block.AddLine("MUTESOLO 0 0 0");
        block.AddLine("IPHASE 0");
        block.AddLine("ISBUS 0 0");
        block.AddLine("BUSCOMP 0 0 0 0 0");
        block.AddLine("WIDTH 1 0");
        block.AddLine("AUTOMODE 0");
        block.AddLine("MAINSEND 1 0");
        block.AddLine("TRACKID " + GuidFor(_seed, string.Create(CultureInfo.InvariantCulture, $"trackid:{ordinal}:{name}")));
        return block;
    }

    internal static string FormatDouble(double value)
    {
        return value.ToString("R", CultureInfo.InvariantCulture);
    }

    internal static string Quote(string value)
    {
        return "\"" + value + "\"";
    }

    private void WriteBlock(StringBuilder builder, RppFixtureBlock block, int depth)
    {
        var indent = new string(' ', depth * 2);
        var childIndent = new string(' ', (depth + 1) * 2);
        builder.Append(indent).Append(block.Header).Append('\n');
        foreach (var entry in block.Entries)
        {
            if (entry is string line)
            {
                builder.Append(childIndent).Append(line).Append('\n');
            }
            else if (entry is RppFixtureBlock child)
            {
                WriteBlock(builder, child, depth + 1);
            }
        }

        if (block.Points is not null)
        {
            foreach (var point in block.Points)
            {
                builder.Append(childIndent)
                    .Append("PT ")
                    .Append(FormatDouble(point.Time)).Append(' ')
                    .Append(FormatDouble(point.Value)).Append(' ')
                    .Append(point.Shape.ToString(CultureInfo.InvariantCulture)).Append(' ')
                    .Append(FormatDouble(point.Tension)).Append(' ')
                    .Append(_ptSelected.ToString(CultureInfo.InvariantCulture))
                    .Append('\n');
            }
        }

        if (_noise && block.AllowNoise)
        {
            foreach (var line in NoiseLines())
            {
                builder.Append(childIndent).Append(line).Append('\n');
            }
        }

        builder.Append(indent).Append(">\n");
    }

    private IEnumerable<string> NoiseLines()
    {
        foreach (var name in RppNoiseFields.Names)
        {
            yield return name + " " + _noiseValue;
        }

        yield return "RENDER_FILE \"render-" + _noiseValue + ".wav\"";
        yield return "RECORD_PATH \"record-" + _noiseValue + "\"";
    }
}

/// <summary>Fluent editor for one synthetic track chunk inside <see cref="RppFixtureBuilder"/>.</summary>
public sealed class RppTrackBuilder
{
    private readonly RppFixtureBuilder _fixture;
    private readonly RppFixtureBlock _block;
    private readonly string _name;
    private RppFixtureBlock? _fxChain;
    private RppFixtureBlock? _lastItem;
    private int _itemOrdinal;
    private int _envelopeOrdinal;
    private int _fxOrdinal;

    internal RppTrackBuilder(RppFixtureBuilder fixture, RppFixtureBlock block, string name)
    {
        _fixture = fixture;
        _block = block;
        _name = name;
    }

    public RppTrackBuilder WithPluginVst3(
        string pluginName,
        string pluginPath,
        string presetName,
        byte[] state,
        string? fxGuidToken = null,
        bool omitFxId = false,
        bool bypassed = false,
        int lineWidth = 76,
        string indent = "")
    {
        return AddPlugin("VST", pluginName, pluginPath, presetName, state, fxGuidToken, omitFxId, bypassed, lineWidth, indent);
    }

    public RppTrackBuilder WithPluginClap(
        string pluginName,
        string pluginPath,
        string presetName,
        byte[] state,
        string? fxGuidToken = null,
        bool omitFxId = false,
        bool bypassed = false,
        int lineWidth = 76,
        string indent = "")
    {
        return AddPlugin("CLAP", pluginName, pluginPath, presetName, state, fxGuidToken, omitFxId, bypassed, lineWidth, indent);
    }

    private RppTrackBuilder AddPlugin(
        string token,
        string pluginName,
        string pluginPath,
        string presetName,
        byte[] state,
        string? fxGuidToken,
        bool omitFxId,
        bool bypassed,
        int lineWidth,
        string indent)
    {
        var fxChain = EnsureFxChain();
        fxChain.AddLine("BYPASS " + (bypassed ? "1" : "0") + " 0 0");
        var plugin = fxChain.AddBlock(string.Create(
            CultureInfo.InvariantCulture,
            $"<{token} \"{pluginName}\" \"{pluginPath}\" \"{presetName}\" \"\" 1234"));
        plugin.AllowNoise = false;
        var encoded = Base64LinesCodec.Encode(state, lineWidth, string.Empty);
        if (encoded.Length > 0)
        {
            foreach (var line in encoded.Split('\n'))
            {
                plugin.AddLine(indent + line);
            }
        }

        fxChain.AddLine("FLOATPOS 0 0 0 0");
        if (!omitFxId)
        {
            fxChain.AddLine("FXID " + (fxGuidToken ?? RppFixtureBuilder.GuidFor(_fixture.Seed, string.Create(CultureInfo.InvariantCulture, $"fx:{_name}:{_fxOrdinal}"))));
        }

        fxChain.AddLine("WAK 0 0");
        _fxOrdinal++;
        return this;
    }

    private RppFixtureBlock EnsureFxChain()
    {
        if (_fxChain is not null)
        {
            return _fxChain;
        }

        _fxChain = _block.AddBlock("<FXCHAIN");
        _fxChain.AddLine("SHOW 0");
        _fxChain.AddLine("LASTSEL 0");
        _fxChain.AddLine("DOCKED 0");
        return _fxChain;
    }

    /// <summary>Adds an arbitrary chunk token/header/payload (for unknown or broken plugin chunks).</summary>
    public RppTrackBuilder WithRawPlugin(
        string token,
        string headerParams,
        IReadOnlyList<string> payloadLines,
        string? fxGuidToken = null,
        bool omitFxId = false,
        bool bypassed = false)
    {
        var fxChain = EnsureFxChain();
        fxChain.AddLine("BYPASS " + (bypassed ? "1" : "0") + " 0 0");
        var header = headerParams.Length == 0 ? "<" + token : "<" + token + " " + headerParams;
        var plugin = fxChain.AddBlock(header);
        plugin.AllowNoise = false;
        foreach (var line in payloadLines)
        {
            plugin.AddLine(line);
        }

        fxChain.AddLine("FLOATPOS 0 0 0 0");
        if (!omitFxId)
        {
            fxChain.AddLine("FXID " + (fxGuidToken ?? RppFixtureBuilder.GuidFor(_fixture.Seed, string.Create(CultureInfo.InvariantCulture, $"fx:{_name}:{_fxOrdinal}"))));
        }

        fxChain.AddLine("WAK 0 0");
        _fxOrdinal++;
        return this;
    }

    public RppTrackBuilder WithAudioItem(
        string name,
        double position,
        double length,
        string file,
        string? guidToken = null,
        bool omitGuid = false,
        double playbackRate = 1.0,
        double volume = 1.0,
        double pan = 0.0,
        double fadeIn = 0.01,
        double fadeOut = 0.02,
        string? notes = null)
    {
        var item = _block.AddBlock("<ITEM");
        item.AddLine("POSITION " + RppFixtureBuilder.FormatDouble(position));
        item.AddLine("SNAPOFFS 0");
        item.AddLine("LENGTH " + RppFixtureBuilder.FormatDouble(length));
        item.AddLine("LOOP 0");
        item.AddLine("MUTE 0 0");
        item.AddLine("FADEIN " + RppFixtureBuilder.FormatDouble(fadeIn) + " 0 0 1 0 0 0");
        item.AddLine("FADEOUT " + RppFixtureBuilder.FormatDouble(fadeOut) + " 0 0 1 0 0 0");
        item.AddLine("NAME " + RppFixtureBuilder.Quote(name));
        item.AddLine("VOLPAN " + RppFixtureBuilder.FormatDouble(volume) + " " + RppFixtureBuilder.FormatDouble(pan) + " 1 -1");
        item.AddLine("SOFFS 0");
        item.AddLine("PLAYRATE " + RppFixtureBuilder.FormatDouble(playbackRate) + " 1 0 -1 0 0.0025");
        if (notes is not null)
        {
            item.AddLine("NOTES " + RppFixtureBuilder.Quote(notes));
        }

        if (!omitGuid)
        {
            item.AddLine("GUID " + (guidToken ?? RppFixtureBuilder.GuidFor(_fixture.Seed, string.Create(CultureInfo.InvariantCulture, $"item:{_name}:{_itemOrdinal}"))));
        }

        var source = item.AddBlock("<SOURCE WAVE");
        source.AllowNoise = false;
        source.AddLine("FILE " + RppFixtureBuilder.Quote(file));
        _itemOrdinal++;
        _lastItem = item;
        return this;
    }

    public RppTrackBuilder WithMidiItem(
        string name,
        double position,
        double length,
        IReadOnlyList<RppMidiNoteSpec> notes,
        string? guidToken = null,
        bool omitGuid = false,
        int ppq = 960)
    {
        var item = _block.AddBlock("<ITEM");
        item.AddLine("POSITION " + RppFixtureBuilder.FormatDouble(position));
        item.AddLine("SNAPOFFS 0");
        item.AddLine("LENGTH " + RppFixtureBuilder.FormatDouble(length));
        item.AddLine("LOOP 0");
        item.AddLine("MUTE 0 0");
        item.AddLine("NAME " + RppFixtureBuilder.Quote(name));
        item.AddLine("PLAYRATE 1 1 0 -1 0 0.0025");
        if (!omitGuid)
        {
            item.AddLine("GUID " + (guidToken ?? RppFixtureBuilder.GuidFor(_fixture.Seed, string.Create(CultureInfo.InvariantCulture, $"item:{_name}:{_itemOrdinal}"))));
        }

        var source = item.AddBlock("<SOURCE MIDI");
        source.AllowNoise = false;
        source.AddLine(string.Create(CultureInfo.InvariantCulture, $"HASDATA 1 {ppq} QN"));
        source.AddLine("CCINTERP 32");
        source.AddLine("PATTERN 0 16");
        foreach (var line in BuildMidiEventLines(notes))
        {
            source.AddLine(line);
        }

        _itemOrdinal++;
        _lastItem = item;
        return this;
    }

    public RppTrackBuilder WithEnvelope(string token = "VOLENV2", params RppPointSpec[] points)
    {
        var envelope = _block.AddBlock("<" + token);
        envelope.AddLine("EGUID " + RppFixtureBuilder.GuidFor(_fixture.Seed, string.Create(CultureInfo.InvariantCulture, $"env:{_name}:{_envelopeOrdinal}")));
        envelope.AddLine("ACT 1 -1");
        envelope.AddLine("VIS 0 1 1");
        envelope.AddLine("LANEHEIGHT 0 0");
        envelope.AddLine("ARM 0");
        envelope.AddLine("DEFSHAPE 0 -1 -1");
        envelope.Points = [.. points];
        _envelopeOrdinal++;
        return this;
    }

    public RppTrackBuilder WithChildTrack(string name, string? guidToken = null, bool omitGuid = false)
    {
        var block = _fixture.CreateTrackBlock(name, guidToken, omitGuid);
        _block.Entries.Add(block);
        return new RppTrackBuilder(_fixture, block, name);
    }

    /// <summary>Adds a <c>&lt;STRETCHMARKERS</c> chunk to the most recently added item.</summary>
    public RppTrackBuilder WithStretchMarkers()
    {
        var item = _lastItem ?? throw new InvalidOperationException("Add an item before adding stretch markers.");
        var chunk = item.AddBlock("<STRETCHMARKERS");
        chunk.AddLine("SM 0 0 0 0");
        return this;
    }

    /// <summary>Adds a <c>&lt;TAKEFX</c> chunk to the most recently added item.</summary>
    public RppTrackBuilder WithTakeFx()
    {
        var item = _lastItem ?? throw new InvalidOperationException("Add an item before adding take FX.");
        var chunk = item.AddBlock("<TAKEFX");
        chunk.AddLine("BYPASS 0 0 0");
        return this;
    }

    private static IEnumerable<string> BuildMidiEventLines(IReadOnlyList<RppMidiNoteSpec> notes)
    {
        var events = new List<(long Ticks, int Order, byte Status, byte Data1, byte Data2)>();
        foreach (var note in notes)
        {
            var channel = (byte)(note.Channel & 0x0F);
            events.Add((note.OnTicks, 0, (byte)(0x90 | channel), (byte)note.Pitch, (byte)note.Velocity));
            events.Add((note.OffTicks, 1, (byte)(0x80 | channel), (byte)note.Pitch, 0));
        }

        events.Sort(static (left, right) =>
        {
            var byTicks = left.Ticks.CompareTo(right.Ticks);
            return byTicks != 0 ? byTicks : left.Order.CompareTo(right.Order);
        });
        var current = 0L;
        foreach (var evt in events)
        {
            var delta = evt.Ticks - current;
            current = evt.Ticks;
            yield return string.Create(
                CultureInfo.InvariantCulture,
                $"E {delta} {evt.Status:x2} {evt.Data1:x2} {evt.Data2:x2}");
        }
    }
}
