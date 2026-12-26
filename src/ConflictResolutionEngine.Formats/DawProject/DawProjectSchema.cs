using System.Globalization;
using System.Text;
using ConflictResolutionEngine.Core.Model;
using ConflictResolutionEngine.Native.Text;

namespace ConflictResolutionEngine.Formats.DawProject;

/// <summary>
/// Schema facts pinned from the DAWproject <c>Project.xsd</c> (Bitwig, MIT) plus the shared field
/// readers used by both <see cref="DawProjectLifter"/> and the conformance field-locator resolver.
/// </summary>
public static class DawProjectSchema
{
    public const string FormatId = "dawproject";
    public const int AdapterVersion = 1;

    /// <summary>Local id of the project/session entity (<c>dp:project</c>).</summary>
    public const string SessionEntityId = "dp:project";

    /// <summary>Element name of the built-in device wrapper.</summary>
    public const string BuiltinDeviceElementName = "BuiltinDevice";

    /// <summary>Plugin element names in the DAWproject schema.</summary>
    public static IReadOnlyList<string> PluginElementNames { get; } =
        ["Vst2Plugin", "Vst3Plugin", "ClapPlugin", "AuPlugin"];

    /// <summary>Typed parameter element names in the DAWproject schema.</summary>
    public static IReadOnlyList<string> ParameterElementNames { get; } =
        ["RealParameter", "BoolParameter", "EnumParameter", "IntegerParameter", "TimeSignatureParameter"];

    /// <summary>The DAWproject unit enumeration mapped to <see cref="ValueUnit"/>.</summary>
    public static IReadOnlyDictionary<string, ValueUnit> Units { get; } =
        new Dictionary<string, ValueUnit>(StringComparer.Ordinal)
        {
            ["linear"] = ValueUnit.LinearGain,
            ["normalized"] = ValueUnit.None,
            ["percent"] = ValueUnit.Percent,
            ["decibel"] = ValueUnit.Decibels,
            ["hertz"] = ValueUnit.Hertz,
            ["semitones"] = ValueUnit.Semitones,
            ["seconds"] = ValueUnit.Seconds,
            ["beats"] = ValueUnit.Beats,
            ["bpm"] = ValueUnit.Tempo,
        };

    private static readonly HashSet<string> PluginSet = new(PluginElementNames, StringComparer.Ordinal);
    private static readonly HashSet<string> ParameterSet = new(ParameterElementNames, StringComparer.Ordinal);

    /// <summary>True when <paramref name="elementName"/> is a DAWproject plugin element.</summary>
    public static bool IsPluginElement(string elementName)
    {
        ArgumentNullException.ThrowIfNull(elementName);
        return PluginSet.Contains(elementName);
    }

    /// <summary>True when <paramref name="elementName"/> is the built-in device element.</summary>
    public static bool IsBuiltinDeviceElement(string elementName)
    {
        ArgumentNullException.ThrowIfNull(elementName);
        return string.Equals(elementName, BuiltinDeviceElementName, StringComparison.Ordinal);
    }

    /// <summary>True when <paramref name="elementName"/> is a typed parameter element.</summary>
    public static bool IsParameterElement(string elementName)
    {
        ArgumentNullException.ThrowIfNull(elementName);
        return ParameterSet.Contains(elementName);
    }

    /// <summary>Maps a plugin element name to its <c>plugin.format</c> token.</summary>
    public static string? PluginFormat(string elementName)
    {
        ArgumentNullException.ThrowIfNull(elementName);
        return elementName switch
        {
            "Vst2Plugin" => "vst2",
            "Vst3Plugin" => "vst3",
            "ClapPlugin" => "clap",
            "AuPlugin" => "au",
            _ => null,
        };
    }

    /// <summary>Maps a DAWproject unit attribute to <see cref="ValueUnit"/>.</summary>
    public static ValueUnit MapUnit(string? unit)
    {
        return unit is not null && Units.TryGetValue(unit, out var value) ? value : ValueUnit.None;
    }

    /// <summary>True when a field is presentation-only (for example <c>color</c>).</summary>
    public static bool IsCosmeticField(EntityKind kind, string fieldName)
    {
        ArgumentNullException.ThrowIfNull(fieldName);
        return string.Equals(fieldName, "color", StringComparison.Ordinal)
            && kind is EntityKind.Track or EntityKind.Device or EntityKind.Clip or EntityKind.Scene;
    }

    private static IReadOnlyList<string> SessionFields { get; } =
        ["version", "applicationName", "applicationVersion", "tempo", "timeSignature", "timeSignatureUnit"];

    private static IReadOnlyList<string> TrackFields { get; } =
        ["name", "contentType", "loaded", "role", "mixer.volume", "mixer.pan", "mixer.mute", "mixer.solo", "color"];

    private static IReadOnlyList<string> DeviceFields { get; } =
        ["device.kind", "device.name", "device.role", "color", "plugin.version", "plugin.format", "plugin.statePath", "plugin.state"];

    private static IReadOnlyList<string> ParameterFields { get; } =
        ["value", "unit", "min", "max", "name", "enumValues"];

    private static IReadOnlyList<string> AutomationEventFields { get; } = ["time", "value", "interpolation"];

    private static IReadOnlyList<string> ClipFields { get; } =
    [
        "clip.time", "clip.duration", "clip.playStart", "clip.loopStart", "clip.loopEnd", "clip.name",
        "clip.fadeInTime", "clip.fadeOutTime", "clip.contentType", "color",
        "audio.algorithm", "audio.channels", "audio.duration", "audio.sampleRate", "audio.filePath",
    ];

    private static IReadOnlyList<string> NoteFields { get; } =
        ["note.time", "note.duration", "note.key", "note.vel", "note.rel", "note.channel"];

    private static IReadOnlyList<string> SceneFields { get; } = ["name", "color"];

    private static IReadOnlyList<string> MarkerFields { get; } = ["marker.name", "marker.time"];

    /// <summary>Fixed field names of each entity kind in schema order (clip warp fields are dynamic).</summary>
    public static IReadOnlyList<string> FieldOrder(EntityKind kind)
    {
        return kind switch
        {
            EntityKind.Session => SessionFields,
            EntityKind.Track => TrackFields,
            EntityKind.Device => DeviceFields,
            EntityKind.DeviceParameter => ParameterFields,
            EntityKind.AutomationEvent => AutomationEventFields,
            EntityKind.Clip => ClipFields,
            EntityKind.MidiNote => NoteFields,
            EntityKind.Scene => SceneFields,
            EntityKind.Locator => MarkerFields,
            _ => [],
        };
    }

    /// <summary>
    /// Resolves a lifted field back to its native value from the ZIP document and the entity's
    /// locator. Used by the conformance suite to prove every lifted field has a live native locator.
    /// </summary>
    public static bool TryResolveField(
        ZipProjectDocument document,
        ProjectEntity entity,
        string fieldName,
        out FieldValue? value,
        out string? error)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(entity);
        ArgumentNullException.ThrowIfNull(fieldName);
        value = null;
        error = null;
        var xmlEntry = document.TryGetEntry(ZipProjectDocument.ProjectXmlEntryName);
        if (xmlEntry?.Xml is null)
        {
            error = "project.xml entry is missing";
            return false;
        }

        if (entity.Locator is null)
        {
            error = "entity has no native locator";
            return false;
        }

        XmlElementNode element;
        try
        {
            element = xmlEntry.Xml.FindByIndexPath(entity.Locator.NodePath);
        }
        catch (KeyNotFoundException exception)
        {
            error = exception.Message;
            return false;
        }

        var index = new DawProjectXmlIndex(xmlEntry.Xml.Root);
        return TryReadField(index, document, element, entity.Kind, fieldName, out value, out error);
    }

    /// <summary>Reads one lifted field value from an entity element using the shared schema rules.</summary>
    internal static bool TryReadField(
        DawProjectXmlIndex index,
        ZipProjectDocument? zip,
        XmlElementNode element,
        EntityKind kind,
        string fieldName,
        out FieldValue? value,
        out string? error)
    {
        value = null;
        error = null;
        return kind switch
        {
            EntityKind.Session => TryReadSessionField(index, element, fieldName, out value, out error),
            EntityKind.Track => TryReadTrackField(index, element, fieldName, out value, out error),
            EntityKind.Device => TryReadDeviceField(index, zip, element, fieldName, out value, out error),
            EntityKind.DeviceParameter => TryReadParameterField(element, fieldName, out value, out error),
            EntityKind.AutomationEvent => TryReadAutomationEventField(element, fieldName, out value, out error),
            EntityKind.Clip => TryReadClipField(index, element, fieldName, out value, out error),
            EntityKind.MidiNote => TryReadNoteField(index, element, fieldName, out value, out error),
            EntityKind.Scene => TryReadSceneField(element, fieldName, out value, out error),
            EntityKind.Locator => TryReadMarkerField(element, fieldName, out value, out error),
            _ => Fail($"unsupported entity kind '{kind}'", out value, out error),
        };
    }

    internal static IReadOnlyList<string> EnumerateWarpFieldNames(XmlElementNode clipElement)
    {
        var warps = Child(clipElement, "Warps");
        if (warps is null)
        {
            return [];
        }

        var names = new List<string> { "warp.count" };
        var warpIndex = 0;
        foreach (var warp in warps.ChildElements)
        {
            if (!string.Equals(warp.Name, "Warp", StringComparison.Ordinal))
            {
                continue;
            }

            if (warp.GetAttribute("time") is not null)
            {
                names.Add(string.Create(CultureInfo.InvariantCulture, $"warp[{warpIndex}].time"));
            }

            if (warp.GetAttribute("contentTime") is not null)
            {
                names.Add(string.Create(CultureInfo.InvariantCulture, $"warp[{warpIndex}].contentTime"));
            }

            warpIndex++;
        }

        return names;
    }

    internal static string? ClipTimeUnitName(XmlElementNode clipElement, DawProjectXmlIndex index)
    {
        var direct = clipElement.GetAttribute("timeUnit");
        if (!string.IsNullOrEmpty(direct))
        {
            return direct;
        }

        var lanes = index.Ancestor(clipElement, "Lanes");
        while (lanes is not null)
        {
            var unit = lanes.GetAttribute("timeUnit");
            if (!string.IsNullOrEmpty(unit))
            {
                return unit;
            }

            lanes = index.Ancestor(lanes, "Lanes");
        }

        return "beats";
    }

    internal static string? ClipContentTimeUnitName(XmlElementNode clipElement, DawProjectXmlIndex index)
    {
        var direct = clipElement.GetAttribute("contentTimeUnit");
        return string.IsNullOrEmpty(direct) ? ClipTimeUnitName(clipElement, index) : direct;
    }

    internal static string? ClipFadeTimeUnitName(XmlElementNode clipElement, DawProjectXmlIndex index)
    {
        var direct = clipElement.GetAttribute("fadeTimeUnit");
        return string.IsNullOrEmpty(direct) ? ClipTimeUnitName(clipElement, index) : direct;
    }

    internal static XmlElementNode? ClipAudioElement(XmlElementNode clipElement)
    {
        var direct = Child(clipElement, "Audio");
        if (direct is not null)
        {
            return direct;
        }

        var warps = Child(clipElement, "Warps");
        return warps is null ? null : Child(warps, "Audio");
    }

    internal static XmlElementNode? Child(XmlElementNode? parent, string name)
    {
        if (parent is null)
        {
            return null;
        }

        foreach (var child in parent.ChildElements)
        {
            if (string.Equals(child.Name, name, StringComparison.Ordinal))
            {
                return child;
            }
        }

        return null;
    }

    private static bool Fail(string message, out FieldValue? value, out string? error)
    {
        value = null;
        error = message;
        return false;
    }

    private static bool TryReadSessionField(
        DawProjectXmlIndex index,
        XmlElementNode root,
        string fieldName,
        out FieldValue? value,
        out string? error)
    {
        value = null;
        error = null;
        var transport = Child(root, "Transport");
        switch (fieldName)
        {
            case "version":
                return TryText(root.GetAttribute("version"), out value);
            case "applicationName":
                return TryText(Child(root, "Application")?.GetAttribute("name"), out value);
            case "applicationVersion":
                return TryText(Child(root, "Application")?.GetAttribute("version"), out value);
            case "tempo":
            {
                var tempo = Child(transport, "Tempo");
                return tempo is not null && TryNumberAttr(tempo, "value", ValueUnit.Tempo, out value);
            }

            case "timeSignature":
            {
                var signature = Child(transport, "TimeSignature");
                var numerator = signature?.GetAttribute("numerator");
                var denominator = signature?.GetAttribute("denominator");
                if (string.IsNullOrEmpty(numerator) || string.IsNullOrEmpty(denominator))
                {
                    return false;
                }

                value = new TextFieldValue(numerator + "/" + denominator);
                return true;
            }

            case "timeSignatureUnit":
                return TryText(Child(transport, "TimeSignature")?.GetAttribute("timeSignatureUnit"), out value);
            default:
                return Fail($"unknown session field '{fieldName}'", out value, out error);
        }
    }

    private static bool TryReadTrackField(
        DawProjectXmlIndex index,
        XmlElementNode track,
        string fieldName,
        out FieldValue? value,
        out string? error)
    {
        value = null;
        error = null;
        var channel = Child(track, "Channel");
        switch (fieldName)
        {
            case "name":
                return TryText(track.GetAttribute("name"), out value);
            case "contentType":
                return TryText(track.GetAttribute("contentType"), out value);
            case "loaded":
                return TryBoolAttr(track, "loaded", out value);
            case "role":
                return TryText(channel?.GetAttribute("role"), out value);
            case "mixer.volume":
                return TryReadParameterChildValue(channel, "Volume", out value);
            case "mixer.pan":
                return TryReadParameterChildValue(channel, "Pan", out value);
            case "mixer.mute":
                return TryReadBoolParameterChild(channel, "Mute", out value);
            case "mixer.solo":
            {
                var soloElement = Child(channel, "Solo");
                if (soloElement is not null)
                {
                    return TryBoolAttr(soloElement, "value", out value);
                }

                return channel is not null && TryBoolAttr(channel, "solo", out value);
            }

            case "color":
                return TryText(track.GetAttribute("color"), out value);
            default:
                return Fail($"unknown track field '{fieldName}'", out value, out error);
        }
    }

    private static bool TryReadDeviceField(
        DawProjectXmlIndex index,
        ZipProjectDocument? zip,
        XmlElementNode device,
        string fieldName,
        out FieldValue? value,
        out string? error)
    {
        value = null;
        error = null;
        var isPlugin = IsPluginElement(device.Name);
        switch (fieldName)
        {
            case "device.kind":
                value = new TextFieldValue(device.Name);
                return true;
            case "device.name":
                return TryText(device.GetAttribute("deviceName") ?? device.GetAttribute("name"), out value);
            case "device.role":
                return TryText(device.GetAttribute("deviceRole"), out value);
            case "color":
                return TryText(device.GetAttribute("color"), out value);
            case "plugin.version":
                return isPlugin && TryText(device.GetAttribute("pluginVersion"), out value);
            case "plugin.format":
            {
                var format = PluginFormat(device.Name);
                if (format is null)
                {
                    return false;
                }

                value = new TextFieldValue(format);
                return true;
            }

            case "plugin.statePath":
                return isPlugin && TryText(Child(device, "State")?.GetAttribute("path"), out value);
            case "plugin.state":
                return TryReadPluginState(device, zip, out value, out error);
            default:
                return Fail($"unknown device field '{fieldName}'", out value, out error);
        }
    }

    private static bool TryReadPluginState(
        XmlElementNode device,
        ZipProjectDocument? zip,
        out FieldValue? value,
        out string? error)
    {
        value = null;
        error = null;
        if (!IsPluginElement(device.Name))
        {
            return Fail("not a plugin device", out value, out error);
        }

        var state = Child(device, "State");
        if (state is null)
        {
            return Fail("State element is missing", out value, out error);
        }

        if (string.Equals(state.GetAttribute("external"), "true", StringComparison.OrdinalIgnoreCase))
        {
            return Fail("state is external", out value, out error);
        }

        var path = state.GetAttribute("path");
        if (string.IsNullOrEmpty(path))
        {
            return Fail("State path is missing", out value, out error);
        }

        if (zip is null)
        {
            return Fail("ZIP document is required for plugin state", out value, out error);
        }

        var entry = zip.TryGetEntry(path);
        if (entry is null)
        {
            return Fail($"state entry '{path}' is missing from the archive", out value, out error);
        }

        var bytes = entry.IsText
            ? Encoding.UTF8.GetBytes(entry.Text ?? string.Empty)
            : entry.Bytes ?? [];
        value = new BlobFieldValue(ContentHash.Of(bytes), bytes.LongLength, "binary", "plugin-state", null, bytes);
        return true;
    }

    private static bool TryReadParameterField(
        XmlElementNode parameter,
        string fieldName,
        out FieldValue? value,
        out string? error)
    {
        value = null;
        error = null;
        switch (fieldName)
        {
            case "value":
            {
                var raw = parameter.GetAttribute("value");
                if (string.IsNullOrEmpty(raw))
                {
                    return Fail("value attribute is missing", out value, out error);
                }

                if (string.Equals(parameter.Name, "BoolParameter", StringComparison.Ordinal))
                {
                    if (!bool.TryParse(raw, out var boolean))
                    {
                        return Fail($"'{raw}' is not a boolean", out value, out error);
                    }

                    value = new BoolFieldValue(boolean);
                    return true;
                }

                var unit = string.Equals(parameter.Name, "RealParameter", StringComparison.Ordinal)
                    ? MapUnit(parameter.GetAttribute("unit"))
                    : ValueUnit.None;
                if (double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var number))
                {
                    value = new NumberFieldValue(number, unit, raw);
                    return true;
                }

                value = new TextFieldValue(raw);
                return true;
            }

            case "unit":
                return TryText(parameter.GetAttribute("unit"), out value);
            case "min":
                return TryScalarAttr(parameter, "min", out value);
            case "max":
                return TryScalarAttr(parameter, "max", out value);
            case "name":
                return TryText(parameter.GetAttribute("name"), out value);
            case "enumValues":
                return TryText(parameter.GetAttribute("labels") ?? parameter.GetAttribute("count"), out value);
            default:
                return Fail($"unknown parameter field '{fieldName}'", out value, out error);
        }
    }

    private static bool TryReadAutomationEventField(
        XmlElementNode point,
        string fieldName,
        out FieldValue? value,
        out string? error)
    {
        value = null;
        error = null;
        switch (fieldName)
        {
            case "time":
                return TryNumberAttr(point, "time", ValueUnit.None, out value);
            case "value":
                return TryScalarAttr(point, "value", out value);
            case "interpolation":
                return TryText(point.GetAttribute("interpolation"), out value);
            default:
                return Fail($"unknown automation event field '{fieldName}'", out value, out error);
        }
    }

    private static bool TryReadClipField(
        DawProjectXmlIndex index,
        XmlElementNode clip,
        string fieldName,
        out FieldValue? value,
        out string? error)
    {
        value = null;
        error = null;
        if (fieldName.StartsWith("warp.", StringComparison.Ordinal)
            || fieldName.StartsWith("warp[", StringComparison.Ordinal))
        {
            return TryReadClipWarpField(clip, fieldName, out value, out error);
        }

        var timeUnit = MapUnit(ClipTimeUnitName(clip, index));
        var fadeUnit = MapUnit(ClipFadeTimeUnitName(clip, index));
        var audio = ClipAudioElement(clip);
        switch (fieldName)
        {
            case "clip.time":
                return TryNumberAttr(clip, "time", timeUnit, out value);
            case "clip.duration":
                return TryNumberAttr(clip, "duration", timeUnit, out value);
            case "clip.playStart":
                return TryNumberAttr(clip, "playStart", timeUnit, out value);
            case "clip.loopStart":
                return TryNumberAttr(clip, "loopStart", timeUnit, out value);
            case "clip.loopEnd":
                return TryNumberAttr(clip, "loopEnd", timeUnit, out value);
            case "clip.name":
                return TryText(clip.GetAttribute("name"), out value);
            case "clip.fadeInTime":
                return TryNumberAttr(clip, "fadeInTime", fadeUnit, out value);
            case "clip.fadeOutTime":
                return TryNumberAttr(clip, "fadeOutTime", fadeUnit, out value);
            case "clip.contentType":
            {
                var contentType = DeriveClipContentType(clip);
                if (contentType is null)
                {
                    return Fail("clip has no content child", out value, out error);
                }

                value = new TextFieldValue(contentType);
                return true;
            }

            case "color":
                return TryText(clip.GetAttribute("color"), out value);
            case "audio.algorithm":
                return audio is not null && TryText(audio.GetAttribute("algorithm"), out value, optional: true);
            case "audio.channels":
                return audio is not null && TryNumberAttr(audio, "channels", ValueUnit.None, out value);
            case "audio.duration":
                return audio is not null && TryNumberAttr(audio, "duration", ValueUnit.Seconds, out value);
            case "audio.sampleRate":
                return audio is not null && TryNumberAttr(audio, "sampleRate", ValueUnit.Hertz, out value);
            case "audio.filePath":
                return TryText(Child(audio, "File")?.GetAttribute("path"), out value);
            default:
                return Fail($"unknown clip field '{fieldName}'", out value, out error);
        }
    }

    private static bool TryReadClipWarpField(
        XmlElementNode clip,
        string fieldName,
        out FieldValue? value,
        out string? error)
    {
        value = null;
        error = null;
        var warps = Child(clip, "Warps");
        if (warps is null)
        {
            return Fail("Warps element is missing", out value, out error);
        }

        var warpElements = new List<XmlElementNode>();
        foreach (var child in warps.ChildElements)
        {
            if (string.Equals(child.Name, "Warp", StringComparison.Ordinal))
            {
                warpElements.Add(child);
            }
        }

        if (string.Equals(fieldName, "warp.count", StringComparison.Ordinal))
        {
            var count = warpElements.Count;
            value = new NumberFieldValue(count, ValueUnit.None, count.ToString(CultureInfo.InvariantCulture));
            return true;
        }

        var openBracket = fieldName.IndexOf('[', StringComparison.Ordinal);
        var closeBracket = fieldName.IndexOf(']', StringComparison.Ordinal);
        if (openBracket <= 0 || closeBracket <= openBracket + 1)
        {
            return Fail($"malformed warp field '{fieldName}'", out value, out error);
        }

        var indexText = fieldName[(openBracket + 1)..closeBracket];
        if (!int.TryParse(indexText, NumberStyles.None, CultureInfo.InvariantCulture, out var warpIndex)
            || warpIndex < 0
            || warpIndex >= warpElements.Count)
        {
            return Fail($"warp index '{indexText}' is out of range", out value, out error);
        }

        var warp = warpElements[warpIndex];
        if (fieldName.EndsWith(".time", StringComparison.Ordinal))
        {
            return TryNumberAttr(warp, "time", MapUnit(warps.GetAttribute("timeUnit")), out value);
        }

        if (fieldName.EndsWith(".contentTime", StringComparison.Ordinal))
        {
            return TryNumberAttr(warp, "contentTime", MapUnit(warps.GetAttribute("contentTimeUnit")), out value);
        }

        return Fail($"unknown warp field '{fieldName}'", out value, out error);
    }

    private static bool TryReadNoteField(
        DawProjectXmlIndex index,
        XmlElementNode note,
        string fieldName,
        out FieldValue? value,
        out string? error)
    {
        value = null;
        error = null;
        var clip = index.Ancestor(note, "Clip");
        var contentUnit = clip is null ? ValueUnit.None : MapUnit(ClipContentTimeUnitName(clip, index));
        switch (fieldName)
        {
            case "note.time":
                return TryNumberAttr(note, "time", contentUnit, out value);
            case "note.duration":
                return TryNumberAttr(note, "duration", contentUnit, out value);
            case "note.key":
                return TryNumberAttr(note, "key", ValueUnit.MidiPitch, out value);
            case "note.vel":
                return TryNumberAttr(note, "vel", ValueUnit.None, out value);
            case "note.rel":
                return TryNumberAttr(note, "rel", ValueUnit.None, out value);
            case "note.channel":
                return TryNumberAttr(note, "channel", ValueUnit.None, out value);
            default:
                return Fail($"unknown note field '{fieldName}'", out value, out error);
        }
    }

    private static bool TryReadSceneField(XmlElementNode scene, string fieldName, out FieldValue? value, out string? error)
    {
        value = null;
        error = null;
        switch (fieldName)
        {
            case "name":
                return TryText(scene.GetAttribute("name"), out value);
            case "color":
                return TryText(scene.GetAttribute("color"), out value);
            default:
                return Fail($"unknown scene field '{fieldName}'", out value, out error);
        }
    }

    private static bool TryReadMarkerField(XmlElementNode marker, string fieldName, out FieldValue? value, out string? error)
    {
        value = null;
        error = null;
        switch (fieldName)
        {
            case "marker.name":
                return TryText(marker.GetAttribute("name"), out value);
            case "marker.time":
                return TryNumberAttr(marker, "time", ValueUnit.None, out value);
            default:
                return Fail($"unknown marker field '{fieldName}'", out value, out error);
        }
    }

    private static string? DeriveClipContentType(XmlElementNode clip)
    {
        if (Child(clip, "Notes") is not null)
        {
            return "notes";
        }

        if (Child(clip, "Audio") is not null || Child(clip, "Warps") is not null)
        {
            return "audio";
        }

        return Child(clip, "Clips") is not null ? "clips" : null;
    }

    private static bool TryReadParameterChildValue(XmlElementNode? channel, string childName, out FieldValue? value)
    {
        value = null;
        var element = Child(channel, childName);
        return element is not null
            && TryNumberAttr(element, "value", MapUnit(element.GetAttribute("unit")), out value);
    }

    private static bool TryReadBoolParameterChild(XmlElementNode? channel, string childName, out FieldValue? value)
    {
        value = null;
        var element = Child(channel, childName);
        return element is not null && TryBoolAttr(element, "value", out value);
    }

    private static bool TryText(string? raw, out FieldValue? value, bool optional = false)
    {
        value = null;
        if (raw is null || (raw.Length == 0 && !optional))
        {
            return false;
        }

        value = new TextFieldValue(raw);
        return true;
    }

    private static bool TryNumberAttr(XmlElementNode element, string attributeName, ValueUnit unit, out FieldValue? value)
    {
        value = null;
        var raw = element.GetAttribute(attributeName);
        if (string.IsNullOrEmpty(raw)
            || !double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var number))
        {
            return false;
        }

        value = new NumberFieldValue(number, unit, raw);
        return true;
    }

    private static bool TryBoolAttr(XmlElementNode element, string attributeName, out FieldValue? value)
    {
        value = null;
        var raw = element.GetAttribute(attributeName);
        if (string.IsNullOrEmpty(raw) || !bool.TryParse(raw, out var boolean))
        {
            return false;
        }

        value = new BoolFieldValue(boolean);
        return true;
    }

    private static bool TryScalarAttr(XmlElementNode element, string attributeName, out FieldValue? value)
    {
        value = null;
        var raw = element.GetAttribute(attributeName);
        if (string.IsNullOrEmpty(raw))
        {
            return false;
        }

        if (bool.TryParse(raw, out var boolean))
        {
            value = new BoolFieldValue(boolean);
            return true;
        }

        if (double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var number))
        {
            value = new NumberFieldValue(number, ValueUnit.None, raw);
            return true;
        }

        value = new TextFieldValue(raw);
        return true;
    }
}
