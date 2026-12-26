using System.Text;
using ConflictResolutionEngine.Core.Model;
using ConflictResolutionEngine.Native.Text;

namespace ConflictResolutionEngine.Formats.DawProject;

/// <summary>
/// Result of reading a DAWproject plugin element's <c>State</c> file reference. <see cref="State"/> is
/// the opaque entry bytes only; they are never interpreted. <see cref="IsOpaque"/> is true when the
/// state is external or the referenced ZIP entry is missing.
/// </summary>
public sealed record DawProjectPluginStateExtraction(
    string? Format,
    string? StatePath,
    BlobFieldValue? State,
    bool IsOpaque,
    bool IsExternal,
    string? Reason);

/// <summary>
/// Extracts plugin identity and the opaque state blob of a DAWproject plugin element
/// (<c>Vst2Plugin</c>, <c>Vst3Plugin</c>, <c>ClapPlugin</c>, <c>AuPlugin</c>) from the referenced ZIP
/// entry. Nothing about the bytes is guessed here.
/// </summary>
public static class DawProjectPluginStateExtractor
{
    /// <summary>
    /// Returns <c>null</c> when <paramref name="pluginElement"/> is not a plugin element, otherwise the
    /// extraction result. Malformed or external state produces <see cref="DawProjectPluginStateExtraction.IsOpaque"/>.
    /// </summary>
    public static DawProjectPluginStateExtraction? Extract(XmlElementNode pluginElement, ZipProjectDocument zip)
    {
        ArgumentNullException.ThrowIfNull(pluginElement);
        ArgumentNullException.ThrowIfNull(zip);
        var format = DawProjectSchema.PluginFormat(pluginElement.Name);
        if (format is null)
        {
            return null;
        }

        var state = DawProjectSchema.Child(pluginElement, "State");
        if (state is null)
        {
            return new DawProjectPluginStateExtraction(format, null, null, IsOpaque: true, IsExternal: false, "missing State element");
        }

        var path = state.GetAttribute("path");
        if (string.Equals(state.GetAttribute("external"), "true", StringComparison.OrdinalIgnoreCase))
        {
            return new DawProjectPluginStateExtraction(format, path, null, IsOpaque: true, IsExternal: true, "plugin state is external");
        }

        if (string.IsNullOrEmpty(path))
        {
            return new DawProjectPluginStateExtraction(format, null, null, IsOpaque: true, IsExternal: false, "State path is missing");
        }

        var entry = zip.TryGetEntry(path);
        if (entry is null)
        {
            return new DawProjectPluginStateExtraction(
                format,
                path,
                null,
                IsOpaque: true,
                IsExternal: false,
                $"state entry '{path}' is missing from the archive");
        }

        var bytes = entry.IsText
            ? Encoding.UTF8.GetBytes(entry.Text ?? string.Empty)
            : entry.Bytes ?? [];
        var blob = new BlobFieldValue(ContentHash.Of(bytes), bytes.LongLength, "binary", "plugin-state", null, bytes);
        return new DawProjectPluginStateExtraction(format, path, blob, IsOpaque: false, IsExternal: false, null);
    }
}
