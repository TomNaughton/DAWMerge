using ConflictResolutionEngine.Core.Model;

namespace ConflictResolutionEngine.Formats.Ableton;

/// <summary>
/// Data table of the Live 12 subset lifted from an <c>.als</c> file: every field that comes from
/// XML has a <see cref="AlsFieldLocator"/> row keyed by entity kind and field name. A handful of
/// fields are derived from the element itself (<see cref="IsDerivedField"/>): kind names, plugin
/// format, clip slot id and MIDI note pitch (read from the enclosing <c>MidiKey</c>).
/// </summary>
public static class AlsSchema
{
    public const string FormatId = AlsCodec.FormatIdValue;
    public const int AdapterVersion = 1;

    public const string ParameterPrefix = "p.";
    public const string SendPrefix = "send.";

    /// <summary>Row table <c>(EntityKind, fieldName) → locator</c>; pinned by schema tests.</summary>
    public static IReadOnlyDictionary<(EntityKind Kind, string FieldName), AlsFieldLocator> FieldLocators { get; } =
        BuildFieldLocators();

    /// <summary>Optional unit hints for built-in device parameters keyed by relative element path.</summary>
    public static IReadOnlyDictionary<string, ValueUnit> ParameterUnits { get; } =
        new Dictionary<string, ValueUnit>(StringComparer.Ordinal)
        {
            ["Threshold/Manual"] = ValueUnit.Decibels,
            ["Ratio/Manual"] = ValueUnit.Ratio,
        };

    /// <summary>True for fields computed from the element itself rather than a locator row.</summary>
    public static bool IsDerivedField(EntityKind kind, string fieldName)
    {
        return (kind, fieldName) switch
        {
            (EntityKind.Track, "track.kind") => true,
            (EntityKind.Device, "device.kind") => true,
            (EntityKind.Device, "plugin.format") => true,
            (EntityKind.Clip, "clip.kind") => true,
            (EntityKind.Clip, "clip.slotId") => true,
            (EntityKind.MidiNote, "note.pitch") => true,
            (EntityKind.AutomationEvent, "event.kind") => true,
            _ => false,
        };
    }

    /// <summary>Returns the locator row for a field, or <c>null</c> when none is defined.</summary>
    public static AlsFieldLocator? GetFieldLocator(EntityKind kind, string fieldName)
    {
        return FieldLocators.TryGetValue((kind, fieldName), out var locator) ? locator : null;
    }

    /// <summary>True for dynamic built-in parameter fields (<c>p.&lt;relativeElementPath&gt;</c>).</summary>
    public static bool IsDynamicParameterField(string fieldName)
    {
        ArgumentNullException.ThrowIfNull(fieldName);
        return fieldName.StartsWith(ParameterPrefix, StringComparison.Ordinal);
    }

    /// <summary>True for dynamic track send fields (<c>send.&lt;holderId&gt;</c>).</summary>
    public static bool IsSendField(string fieldName)
    {
        ArgumentNullException.ThrowIfNull(fieldName);
        return fieldName.StartsWith(SendPrefix, StringComparison.Ordinal) && fieldName.Length > SendPrefix.Length;
    }

    /// <summary>Builds the locator for a dynamic built-in parameter field path.</summary>
    public static AlsFieldLocator BuildParameterLocator(string relativePath)
    {
        ArgumentException.ThrowIfNullOrEmpty(relativePath);
        return AlsFieldLocator.ElementValue(relativePath, "Value");
    }

    /// <summary>Builds the locator for a track send field.</summary>
    public static AlsFieldLocator BuildSendLocator(string holderId)
    {
        ArgumentException.ThrowIfNullOrEmpty(holderId);
        return AlsFieldLocator.ElementValue(
            string.Create(System.Globalization.CultureInfo.InvariantCulture, $"DeviceChain/Mixer/Sends/TrackSendHolder[Id={holderId}]/Send/Manual"),
            "Value",
            AlsFieldValueType.Number,
            ValueUnit.LinearGain,
            optional: true);
    }

    private static Dictionary<(EntityKind Kind, string FieldName), AlsFieldLocator> BuildFieldLocators()
    {
        var map = new Dictionary<(EntityKind Kind, string FieldName), AlsFieldLocator>();
        AddSession(map);
        AddTrack(map);
        AddDevice(map);
        AddClip(map);
        AddNote(map);
        AddAutomationEvent(map);
        AddSceneAndLocator(map);
        return map;
    }

    private static void Add(
        Dictionary<(EntityKind Kind, string FieldName), AlsFieldLocator> map,
        EntityKind kind,
        string fieldName,
        AlsFieldLocator locator)
    {
        map.Add((kind, fieldName), locator);
    }

    private static void AddSession(Dictionary<(EntityKind Kind, string FieldName), AlsFieldLocator> map)
    {
        Add(map, EntityKind.Session, "ableton.majorVersion", AlsFieldLocator.AttributeValue("/", "MajorVersion"));
        Add(map, EntityKind.Session, "ableton.minorVersion", AlsFieldLocator.AttributeValue("/", "MinorVersion"));
        Add(map, EntityKind.Session, "ableton.schemaChangeCount", AlsFieldLocator.AttributeValue("/", "SchemaChangeCount", AlsFieldValueType.Number));
        Add(map, EntityKind.Session, "creator", AlsFieldLocator.AttributeValue("/", "Creator", optional: true));
        Add(map, EntityKind.Session, "revision", AlsFieldLocator.AttributeValue("/", "Revision", optional: true));
    }

    private static void AddTrack(Dictionary<(EntityKind Kind, string FieldName), AlsFieldLocator> map)
    {
        Add(map, EntityKind.Track, "name", AlsFieldLocator.ElementValue("Name/EffectiveName", "Value"));
        Add(map, EntityKind.Track, "color", AlsFieldLocator.ElementValue("Color", "Value", optional: true));
        Add(map, EntityKind.Track, "muted", AlsFieldLocator.ElementValue("DeviceChain/Mixer/On/Manual", "Value", AlsFieldValueType.Bool, optional: true));
        Add(map, EntityKind.Track, "soloed", AlsFieldLocator.ElementValue("DeviceChain/Mixer/SoloSink", "Value", AlsFieldValueType.Bool, optional: true));
        Add(map, EntityKind.Track, "volume", AlsFieldLocator.ElementValue("DeviceChain/Mixer/Volume/Manual", "Value", AlsFieldValueType.Number, ValueUnit.LinearGain, optional: true));
        Add(map, EntityKind.Track, "pan", AlsFieldLocator.ElementValue("DeviceChain/Mixer/Pan/Manual", "Value", AlsFieldValueType.Number, optional: true));
        Add(map, EntityKind.Track, "speakerOn", AlsFieldLocator.ElementValue("DeviceChain/Mixer/Speaker/Manual", "Value", AlsFieldValueType.Bool, optional: true));
    }

    private static void AddDevice(Dictionary<(EntityKind Kind, string FieldName), AlsFieldLocator> map)
    {
        Add(map, EntityKind.Device, "enabled", AlsFieldLocator.ElementValue("On/Manual", "Value", AlsFieldValueType.Bool, optional: true));
        Add(map, EntityKind.Device, "name", AlsFieldLocator.ElementValue("UserName", "Value", optional: true));
        Add(map, EntityKind.Device, "presetName", AlsFieldLocator.ElementValue("PresetName", "Value", optional: true));
        Add(map, EntityKind.Device, "plugin.name", AlsFieldLocator.ElementValue("PluginDesc/Vst3PluginInfo/Name", "Value", optional: true));
        Add(map, EntityKind.Device, "plugin.vendor", AlsFieldLocator.ElementValue("PluginDesc/Vst3PluginInfo/Vendor", "Value", optional: true));
        Add(map, EntityKind.Device, "plugin.id", AlsFieldLocator.ElementValue("PluginDesc/Vst3PluginInfo/BranchDeviceId", "Value", optional: true));
        Add(map, EntityKind.Device, "plugin.state", AlsFieldLocator.BlobHex("PluginDesc/Vst3PluginInfo/Preset/Vst3Preset/ProcessorState", optional: true));
    }

    private static void AddClip(Dictionary<(EntityKind Kind, string FieldName), AlsFieldLocator> map)
    {
        Add(map, EntityKind.Clip, "clip.name", AlsFieldLocator.ElementValue("Name", "Value", optional: true));
        Add(map, EntityKind.Clip, "clip.start", AlsFieldLocator.ElementValue("CurrentStart", "Value", AlsFieldValueType.Number, ValueUnit.Beats));
        Add(map, EntityKind.Clip, "clip.end", AlsFieldLocator.ElementValue("CurrentEnd", "Value", AlsFieldValueType.Number, ValueUnit.Beats));
        Add(map, EntityKind.Clip, "clip.loopStart", AlsFieldLocator.ElementValue("Loop/LoopStart", "Value", AlsFieldValueType.Number, ValueUnit.Beats, optional: true));
        Add(map, EntityKind.Clip, "clip.loopEnd", AlsFieldLocator.ElementValue("Loop/LoopEnd", "Value", AlsFieldValueType.Number, ValueUnit.Beats, optional: true));
        Add(map, EntityKind.Clip, "clip.loopOn", AlsFieldLocator.ElementValue("Loop/LoopOn", "Value", AlsFieldValueType.Bool, optional: true));
        Add(map, EntityKind.Clip, "clip.disabled", AlsFieldLocator.ElementValue("Disabled", "Value", AlsFieldValueType.Bool, optional: true));
        Add(map, EntityKind.Clip, "clip.warped", AlsFieldLocator.ElementValue("IsWarped", "Value", AlsFieldValueType.Bool, optional: true));
        Add(map, EntityKind.Clip, "clip.color", AlsFieldLocator.ElementValue("Color", "Value", optional: true));
        Add(map, EntityKind.Clip, "clip.velocityAmount", AlsFieldLocator.ElementValue("VelocityAmount", "Value", AlsFieldValueType.Number, optional: true));
        Add(map, EntityKind.Clip, "audio.filePath", AlsFieldLocator.ElementValue("SampleRef/FileRef/Path", "Value", optional: true));
        Add(map, EntityKind.Clip, "audio.relativePath", AlsFieldLocator.ElementValue("SampleRef/FileRef/RelativePath", "Value", optional: true));
    }

    private static void AddNote(Dictionary<(EntityKind Kind, string FieldName), AlsFieldLocator> map)
    {
        Add(map, EntityKind.MidiNote, "note.time", AlsFieldLocator.AttributeValue(string.Empty, "Time", AlsFieldValueType.Number, ValueUnit.Beats));
        Add(map, EntityKind.MidiNote, "note.duration", AlsFieldLocator.AttributeValue(string.Empty, "Duration", AlsFieldValueType.Number, ValueUnit.Beats));
        Add(map, EntityKind.MidiNote, "note.velocity", AlsFieldLocator.AttributeValue(string.Empty, "Velocity", AlsFieldValueType.Number));
        Add(map, EntityKind.MidiNote, "note.offVelocity", AlsFieldLocator.AttributeValue(string.Empty, "OffVelocity", AlsFieldValueType.Number));
        Add(map, EntityKind.MidiNote, "note.enabled", AlsFieldLocator.AttributeValue(string.Empty, "IsEnabled", AlsFieldValueType.Bool, optional: true));
    }

    private static void AddAutomationEvent(Dictionary<(EntityKind Kind, string FieldName), AlsFieldLocator> map)
    {
        Add(map, EntityKind.AutomationEvent, "event.time", AlsFieldLocator.AttributeValue(string.Empty, "Time", AlsFieldValueType.Number, ValueUnit.Beats));
        Add(map, EntityKind.AutomationEvent, "event.value", AlsFieldLocator.AttributeValue(string.Empty, "Value", AlsFieldValueType.Number));
    }

    private static void AddSceneAndLocator(Dictionary<(EntityKind Kind, string FieldName), AlsFieldLocator> map)
    {
        Add(map, EntityKind.Scene, "name", AlsFieldLocator.ElementValue("Name", "Value", optional: true));
        Add(map, EntityKind.Scene, "time", AlsFieldLocator.ElementValue("Time", "Value", AlsFieldValueType.Number, ValueUnit.Beats, optional: true));
        Add(map, EntityKind.Locator, "name", AlsFieldLocator.ElementValue("Name", "Value", optional: true));
        Add(map, EntityKind.Locator, "time", AlsFieldLocator.ElementValue("Time", "Value", AlsFieldValueType.Number, ValueUnit.Beats, optional: true));
    }

}
