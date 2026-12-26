using System.Globalization;
using ConflictResolutionEngine.Core.Model;
using ConflictResolutionEngine.Native.Codecs;
using ConflictResolutionEngine.Native.Text;

namespace ConflictResolutionEngine.Formats.Ableton;

/// <summary>
/// Result of reading a <c>PluginDevice</c> wrapper. <see cref="State"/> is the opaque hex blob only;
/// its bytes are never decoded or interpreted. <see cref="IsOpaque"/> is true when the wrapper or
/// state cannot be structurally lifted.
/// </summary>
public sealed record AlsPluginStateExtraction(
    string? Format,
    string? PluginId,
    string? Name,
    string? Vendor,
    BlobFieldValue? State,
    bool IsOpaque,
    string? Reason);

/// <summary>
/// Extracts plugin identity and the opaque <c>ProcessorState</c> hex blob from a Live 12
/// <c>PluginDevice</c>. The state bytes are only hex-decoded and hashed (documented container
/// handling); nothing about their contents is guessed here.
/// </summary>
public static class AlsPluginStateExtractor
{
    public const string PluginFormatVst3 = "vst3";
    public const string PluginFormatVst2 = "vst2";
    public const string PluginFormatAu = "au";
    public const string PluginFormatBuiltin = "builtin";

    public static bool IsPluginDevice(XmlElementNode deviceElement)
    {
        ArgumentNullException.ThrowIfNull(deviceElement);
        return string.Equals(deviceElement.Name, "PluginDevice", StringComparison.Ordinal);
    }

    /// <summary>
    /// Returns <c>null</c> for a built-in device, otherwise the extraction result. Never throws for
    /// malformed plugin wrappers: those produce <see cref="AlsPluginStateExtraction.IsOpaque"/>.
    /// </summary>
    public static AlsPluginStateExtraction? Extract(XmlElementNode deviceElement)
    {
        ArgumentNullException.ThrowIfNull(deviceElement);
        if (!IsPluginDevice(deviceElement))
        {
            return null;
        }

        var wrapper = FindDescendant(deviceElement, "Vst3PluginInfo");
        string? format = null;
        if (wrapper is not null)
        {
            format = PluginFormatVst3;
        }
        else if ((wrapper = FindDescendant(deviceElement, "Vst2PluginInfo")) is not null)
        {
            format = PluginFormatVst2;
        }
        else if ((wrapper = FindDescendant(deviceElement, "AuPluginInfo")) is not null)
        {
            format = PluginFormatAu;
        }

        if (format is null || wrapper is null)
        {
            return new AlsPluginStateExtraction(null, null, null, null, null, IsOpaque: true, "unknown plugin wrapper");
        }

        var pluginId = ExtractPluginId(deviceElement, wrapper);
        var name = ExtractName(wrapper);
        var vendor = ExtractVendor(wrapper);
        var stateElement = FindDescendant(wrapper, "ProcessorState") ?? FindDescendant(deviceElement, "ProcessorState");
        if (stateElement is null)
        {
            return new AlsPluginStateExtraction(format, pluginId, name, vendor, null, IsOpaque: true, "missing ProcessorState");
        }

        var stateText = AlsFieldLocatorResolver.GetTextContent(stateElement);
        if (string.IsNullOrWhiteSpace(stateText))
        {
            return new AlsPluginStateExtraction(format, pluginId, name, vendor, null, IsOpaque: true, "empty ProcessorState");
        }

        byte[] bytes;
        try
        {
            bytes = HexLinesCodec.Decode(stateText);
        }
        catch (FormatException)
        {
            return new AlsPluginStateExtraction(format, pluginId, name, vendor, null, IsOpaque: true, "unparseable ProcessorState");
        }

        var blob = new BlobFieldValue(ContentHash.Of(bytes), bytes.LongLength, "hex", "plugin-state", stateText);
        return new AlsPluginStateExtraction(format, pluginId, name, vendor, blob, IsOpaque: false, null);
    }

    private static string? ExtractPluginId(XmlElementNode deviceElement, XmlElementNode wrapper)
    {
        var branch = FindDescendant(wrapper, "BranchDeviceId") ?? FindDescendant(deviceElement, "BranchDeviceId");
        var branchValue = branch?.GetAttribute("Value");
        if (!string.IsNullOrEmpty(branchValue))
        {
            return branchValue;
        }

        var uid = FindDescendant(wrapper, "Uid");
        if (uid is null)
        {
            return null;
        }

        var fields = new List<(int Index, string Value)>();
        foreach (var child in uid.ChildElements)
        {
            if (!child.Name.StartsWith("Fields.", StringComparison.Ordinal))
            {
                continue;
            }

            var suffix = child.Name["Fields.".Length..];
            if (!int.TryParse(suffix, NumberStyles.None, CultureInfo.InvariantCulture, out var index))
            {
                continue;
            }

            var value = child.GetAttribute("Value");
            if (!string.IsNullOrEmpty(value))
            {
                fields.Add((index, value));
            }
        }

        if (fields.Count == 0)
        {
            return null;
        }

        fields.Sort(static (left, right) => left.Index.CompareTo(right.Index));
        return string.Join(':', fields.Select(static field => field.Value));
    }

    private static string? ExtractName(XmlElementNode wrapper)
    {
        foreach (var candidate in new[] { "Name", "PluginName", "DeviceName" })
        {
            var value = FindDescendant(wrapper, candidate)?.GetAttribute("Value");
            if (!string.IsNullOrEmpty(value))
            {
                return value;
            }
        }

        return null;
    }

    private static string? ExtractVendor(XmlElementNode wrapper)
    {
        foreach (var candidate in new[] { "Vendor", "VendorName", "Manufacturer" })
        {
            var value = FindDescendant(wrapper, candidate)?.GetAttribute("Value");
            if (!string.IsNullOrEmpty(value))
            {
                return value;
            }
        }

        return null;
    }

    private static XmlElementNode? FindDescendant(XmlElementNode element, string name)
    {
        foreach (var child in element.ChildElements)
        {
            if (string.Equals(child.Name, name, StringComparison.Ordinal))
            {
                return child;
            }

            var nested = FindDescendant(child, name);
            if (nested is not null)
            {
                return nested;
            }
        }

        return null;
    }
}
