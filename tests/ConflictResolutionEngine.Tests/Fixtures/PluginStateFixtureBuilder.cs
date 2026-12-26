using System.Text;
using ConflictResolutionEngine.Core.Model;
using ConflictResolutionEngine.Native.Codecs;
using ConflictResolutionEngine.Native.Text;
using ConflictResolutionEngine.PluginState.Vst3;

namespace ConflictResolutionEngine.Tests.Fixtures;

/// <summary>
/// Synthetic plugin-state payload builders shared by the step 11 tests: text encodings, documented
/// compression layers, single-entry ZIP envelopes, VST3 preset containers and ALS-style
/// <c>ProcessorState</c> carriers. Everything is synthetic and deterministic.
/// </summary>
public static class PluginStateFixtureBuilder
{
    public const string DefaultClassId = "DawmergeTestComponentClassId0001";
    public const string OtherClassId = "OtherTestComponentClassId0000002";

    public static byte[] Utf8(string text)
    {
        return Encoding.UTF8.GetBytes(text);
    }

    public static byte[] Json(string text)
    {
        return Encoding.UTF8.GetBytes(text);
    }

    public static byte[] Xml(string text)
    {
        return Encoding.UTF8.GetBytes(text);
    }

    public static byte[] Hex(byte[] bytes)
    {
        return Encoding.ASCII.GetBytes(Convert.ToHexStringLower(bytes));
    }

    public static byte[] Base64(byte[] bytes)
    {
        return Encoding.ASCII.GetBytes(Convert.ToBase64String(bytes));
    }

    public static byte[] Zlib(byte[] payload)
    {
        return ZlibCodec.Compress(payload);
    }

    public static byte[] Gzip(byte[] payload)
    {
        return GzipCodec.Compress(payload);
    }

    public static byte[] ZipSingle(string entryName, byte[] bytes)
    {
        return DeterministicZipWriter.Write(
        [
            ZipEntryDocument.CreateBinary(entryName, bytes, ZipProjectDocument.NewEntryTimestamp),
        ]);
    }

    public static byte[] ZipEntries(params (string Name, byte[] Bytes)[] entries)
    {
        var documents = new List<ZipEntryDocument>(entries.Length);
        var seconds = 0;
        foreach (var entry in entries)
        {
            documents.Add(ZipEntryDocument.CreateBinary(
                entry.Name,
                entry.Bytes,
                ZipProjectDocument.NewEntryTimestamp.AddSeconds(seconds)));
            seconds++;
        }

        return DeterministicZipWriter.Write(documents);
    }

    public static byte[] Vst3Preset(params (string Id, byte[] Data)[] chunks)
    {
        return Vst3Preset(DefaultClassId, chunks);
    }

    public static byte[] Vst3Preset(string classId, params (string Id, byte[] Data)[] chunks)
    {
        var list = new List<Vst3Chunk>(chunks.Length);
        foreach (var chunk in chunks)
        {
            list.Add(new Vst3Chunk(chunk.Id, [.. chunk.Data]));
        }

        return new Vst3PresetContainer(Vst3PresetContainer.SupportedVersion, classId, list).ToBytes();
    }

    /// <summary>Blob whose <see cref="BlobFieldValue.RawText"/> is its hex text (ALS-style) and whose hash covers the decoded bytes.</summary>
    public static BlobFieldValue HexBlob(byte[] decodedBytes)
    {
        return new BlobFieldValue(
            ContentHash.Of(decodedBytes),
            decodedBytes.LongLength,
            "hex",
            "plugin-state",
            Convert.ToHexStringLower(decodedBytes));
    }

    /// <summary>Blob with an explicit raw text and a hash over the decoded bytes (lets tests pick equivalent-but-different raw text).</summary>
    public static BlobFieldValue Blob(byte[] decodedBytes, string rawText, string nativeEncoding)
    {
        return new BlobFieldValue(
            ContentHash.Of(decodedBytes),
            decodedBytes.LongLength,
            nativeEncoding,
            "plugin-state",
            rawText);
    }

    /// <summary>UTF-8 text blob (JSON/XML) whose hash and raw text cover the text bytes.</summary>
    public static BlobFieldValue TextBlob(string text)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        return new BlobFieldValue(ContentHash.Of(bytes), bytes.LongLength, "utf8", "plugin-state", text);
    }

    /// <summary>Binary blob carrying its bytes with no textual form (DAWproject-style).</summary>
    public static BlobFieldValue BinaryBlob(byte[] bytes)
    {
        return new BlobFieldValue(ContentHash.Of(bytes), bytes.LongLength, "binary", "plugin-state", null, bytes);
    }

    /// <summary>Builds an ALS-style <c>ProcessorState</c> carrier: unknown payload → zlib → hex text.</summary>
    public static (byte[] DecodedBytes, string HexText) AlsProcessorState(byte[] unknownPayload)
    {
        var decoded = ZlibCodec.Compress(unknownPayload);
        return (decoded, Convert.ToHexStringLower(decoded));
    }
}
