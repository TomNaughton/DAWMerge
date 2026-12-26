using System.Text;
using System.Text.Json;
using ConflictResolutionEngine.Native.Codecs;
using ConflictResolutionEngine.Native.Text;
using ConflictResolutionEngine.PluginState.Vst3;

namespace ConflictResolutionEngine.PluginState.Envelope;

/// <summary>
/// Unwraps documented plugin-state envelopes only: <c>hex</c>/<c>base64</c> text encodings, <c>zlib</c>,
/// <c>gzip</c> and single-entry/<c>.vstpreset</c> <c>zip</c> layers (at most
/// <see cref="MaxDepth"/> layers), then sniffs the payload as a VST3 preset container, JSON, XML or
/// unknown bytes. Nothing is executed; unknown payloads stay opaque.
/// </summary>
public static class EnvelopeSniffer
{
    public const int MaxDepth = 8;
    public const int MaxUncompressedBytes = 64 << 20;
    public const string LayerHex = "hex";
    public const string LayerBase64 = "base64";
    public const string LayerZlib = "zlib";
    public const string LayerGzip = "gzip";
    public const string LayerZip = "zip";
    public const string VstPresetExtension = ".vstpreset";

    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    /// <summary>
    /// Runs the envelope pipeline over <paramref name="blob"/>, treating the bytes as native
    /// <paramref name="nativeEncoding"/> text when that encoding is <c>hex</c> or <c>base64</c>
    /// (invalid text keeps the raw bytes and records a note).
    /// </summary>
    public static StateEnvelope Sniff(byte[] blob, string nativeEncoding)
    {
        ArgumentNullException.ThrowIfNull(blob);
        ArgumentNullException.ThrowIfNull(nativeEncoding);
        var notes = new List<string>();
        var layers = new List<string>();
        var zipLayers = new List<EnvelopeZipInfo?>();
        var current = blob;
        var encoding = nativeEncoding.Trim().ToLowerInvariant();
        if (encoding is LayerHex or LayerBase64)
        {
            if (BlobTextDecoder.TryDecode(current, encoding, out var decoded, out var reason))
            {
                layers.Add(encoding);
                zipLayers.Add(null);
                current = decoded;
            }
            else
            {
                notes.Add($"{encoding}: {reason}; kept raw bytes");
            }
        }

        var depth = 0;
        while (depth < MaxDepth)
        {
            if (ZlibCodec.TryDecompress(current, out var inflated, MaxUncompressedBytes))
            {
                layers.Add(LayerZlib);
                zipLayers.Add(null);
                current = inflated;
                depth++;
                continue;
            }

            if (TryDecompressGzip(current, out var gunzipped))
            {
                layers.Add(LayerGzip);
                zipLayers.Add(null);
                current = gunzipped;
                depth++;
                continue;
            }

            if (TryUnwrapZip(current, notes, out var unzipped, out var zipInfo))
            {
                layers.Add(LayerZip);
                zipLayers.Add(zipInfo);
                current = unzipped;
                depth++;
                continue;
            }

            break;
        }

        if (depth == MaxDepth && LooksCompressed(current))
        {
            notes.Add($"envelope depth cap of {MaxDepth} reached; remaining layers left unopened");
        }

        var (kind, preset) = SniffPayload(current);
        return new StateEnvelope(current, string.Join('>', layers), layers, kind)
        {
            Notes = notes,
            Vst3Preset = preset,
            ZipLayers = zipLayers,
        };
    }

    /// <summary>
    /// Re-wraps <paramref name="payload"/> through the envelope layers of <paramref name="envelope"/>
    /// in reverse order so the result has the same native form as the sniffed blob.
    /// </summary>
    public static byte[] Rewrap(StateEnvelope envelope, byte[] payload)
    {
        ArgumentNullException.ThrowIfNull(envelope);
        ArgumentNullException.ThrowIfNull(payload);
        var current = payload;
        for (var index = envelope.Layers.Count - 1; index >= 0; index--)
        {
            var layer = envelope.Layers[index];
            current = layer switch
            {
                LayerZlib => ZlibCodec.Compress(current),
                LayerGzip => GzipCodec.Compress(current),
                LayerZip => RewrapZip(
                    index < envelope.ZipLayers.Count ? envelope.ZipLayers[index] : null,
                    current),
                LayerHex => Encoding.ASCII.GetBytes(Convert.ToHexStringLower(current)),
                LayerBase64 => Encoding.ASCII.GetBytes(Convert.ToBase64String(current)),
                _ => throw new InvalidOperationException($"Unknown envelope layer '{layer}'."),
            };
        }

        return current;
    }

    private static bool TryDecompressGzip(byte[] current, out byte[] decompressed)
    {
        decompressed = [];
        if (current.Length < 2 || current[0] != 0x1F || current[1] != 0x8B)
        {
            return false;
        }

        try
        {
            decompressed = GzipCodec.Decompress(current);
            return true;
        }
        catch (FormatException)
        {
            return false;
        }
    }

    private static bool TryUnwrapZip(byte[] current, List<string> notes, out byte[] payload, out EnvelopeZipInfo? info)
    {
        payload = [];
        info = null;
        if (current.Length < 4 || current[0] != 0x50 || current[1] != 0x4B || current[2] != 0x03 || current[3] != 0x04)
        {
            return false;
        }

        ZipProjectDocument document;
        try
        {
            document = ZipProjectDocument.Decode(current);
        }
        catch (FormatException)
        {
            return false;
        }

        var entry = SelectZipEntry(document);
        if (entry is null)
        {
            notes.Add($"zip: no single entry or '{VstPresetExtension}' entry; left unopened");
            return false;
        }

        payload = entry.IsText
            ? Encoding.UTF8.GetBytes(entry.Text ?? string.Empty)
            : entry.Bytes ?? [];
        info = new EnvelopeZipInfo(entry.Name, entry.LastWriteTime, entry.ExternalAttributes);
        return true;
    }

    private static ZipEntryDocument? SelectZipEntry(ZipProjectDocument document)
    {
        if (document.Entries.Count == 1)
        {
            return document.Entries[0];
        }

        foreach (var entry in document.Entries)
        {
            if (entry.Name.EndsWith(VstPresetExtension, StringComparison.OrdinalIgnoreCase))
            {
                return entry;
            }
        }

        return null;
    }

    private static byte[] RewrapZip(EnvelopeZipInfo? info, byte[] payload)
    {
        var entry = ZipEntryDocument.CreateBinary(
            info?.EntryName ?? "state.bin",
            payload,
            info?.LastWriteTime ?? ZipProjectDocument.NewEntryTimestamp,
            info?.ExternalAttributes ?? 0);
        return DeterministicZipWriter.Write([entry]);
    }

    private static bool LooksCompressed(byte[] current)
    {
        if (current.Length >= 2 && current[0] == 0x1F && current[1] == 0x8B)
        {
            return true;
        }

        if (current.Length >= 4 && current[0] == 0x50 && current[1] == 0x4B && current[2] == 0x03 && current[3] == 0x04)
        {
            return true;
        }

        return current.Length >= 2 && (current[0] & 0x0F) == 8 && (current[0] >> 4) <= 7;
    }

    private static (SniffedKind Kind, Vst3PresetContainer? Preset) SniffPayload(byte[] payload)
    {
        if (payload.Length >= Vst3PresetContainer.HeaderSize
            && Vst3PresetContainer.TryParse(payload, out var preset, out _)
            && preset is not null)
        {
            return (SniffedKind.Vst3Preset, preset);
        }

        if (!TryDecodeText(payload, out var text))
        {
            return (SniffedKind.Unknown, null);
        }

        var start = 0;
        while (start < text.Length && (text[start] == '\uFEFF' || char.IsWhiteSpace(text[start])))
        {
            start++;
        }

        if (start >= text.Length)
        {
            return (SniffedKind.Unknown, null);
        }

        var trimmed = text[start..];
        if (trimmed[0] is '{' or '[')
        {
            try
            {
                using var document = JsonDocument.Parse(trimmed);
                return (SniffedKind.Json, null);
            }
            catch (JsonException)
            {
                return (SniffedKind.Unknown, null);
            }
        }

        if (trimmed[0] == '<')
        {
            try
            {
                _ = LosslessXmlParser.Parse(text, "plugin-state");
                return (SniffedKind.Xml, null);
            }
            catch (FormatException)
            {
                return (SniffedKind.Unknown, null);
            }
        }

        return (SniffedKind.Unknown, null);
    }

    private static bool TryDecodeText(byte[] payload, out string text)
    {
        try
        {
            text = StrictUtf8.GetString(payload);
        }
        catch (DecoderFallbackException)
        {
            text = string.Empty;
            return false;
        }

        return text.IndexOf('\0') < 0;
    }
}
