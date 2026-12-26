using System.Text;
using ConflictResolutionEngine.PluginState.Envelope;
using ConflictResolutionEngine.Tests.Fixtures;

namespace ConflictResolutionEngine.Tests.PluginState;

public sealed class EnvelopeSnifferTests
{
    [Fact]
    public void Sniff_HexDecodesToRawBytes()
    {
        byte[] bytes = [0xDE, 0xAD, 0xBE, 0xEF];

        var envelope = EnvelopeSniffer.Sniff(PluginStateFixtureBuilder.Hex(bytes), "hex");

        Assert.Equal(["hex"], envelope.Layers);
        Assert.Equal("hex", envelope.EncodingChain);
        Assert.Equal(bytes, envelope.Payload);
        Assert.Equal(SniffedKind.Unknown, envelope.Kind);
        Assert.Empty(envelope.Notes);
    }

    [Fact]
    public void Sniff_HexThenZlibYieldsJsonPayload()
    {
        var payload = PluginStateFixtureBuilder.Json("{\"gain\":0.5}");
        var zlib = PluginStateFixtureBuilder.Zlib(payload);

        var envelope = EnvelopeSniffer.Sniff(PluginStateFixtureBuilder.Hex(zlib), "hex");

        Assert.Equal(["hex", "zlib"], envelope.Layers);
        Assert.Equal("hex>zlib", envelope.EncodingChain);
        Assert.Equal(payload, envelope.Payload);
        Assert.Equal(SniffedKind.Json, envelope.Kind);
        Assert.Null(envelope.Vst3Preset);
    }

    [Fact]
    public void Sniff_Base64ThenGzipYieldsXmlPayload()
    {
        var payload = PluginStateFixtureBuilder.Xml("<state><gain>0.5</gain></state>");
        var gzip = PluginStateFixtureBuilder.Gzip(payload);

        var envelope = EnvelopeSniffer.Sniff(PluginStateFixtureBuilder.Base64(gzip), "base64");

        Assert.Equal(["base64", "gzip"], envelope.Layers);
        Assert.Equal("base64>gzip", envelope.EncodingChain);
        Assert.Equal(payload, envelope.Payload);
        Assert.Equal(SniffedKind.Xml, envelope.Kind);
    }

    [Fact]
    public void Sniff_SingleEntryZip_IsUnwrapped()
    {
        var payload = PluginStateFixtureBuilder.Json("{\"gain\":0.25}");
        var zip = PluginStateFixtureBuilder.ZipSingle("state.json", payload);

        var envelope = EnvelopeSniffer.Sniff(zip, "binary");

        Assert.Equal(["zip"], envelope.Layers);
        Assert.Equal("zip", envelope.EncodingChain);
        Assert.Equal(payload, envelope.Payload);
        Assert.Equal(SniffedKind.Json, envelope.Kind);
    }

    [Fact]
    public void Sniff_MultiEntryZip_UsesVstPresetEntry()
    {
        var preset = PluginStateFixtureBuilder.Vst3Preset(("Comp", [1, 2, 3]));
        var zip = PluginStateFixtureBuilder.ZipEntries(("readme.txt", PluginStateFixtureBuilder.Utf8("notes")), ("preset.vstpreset", preset));

        var envelope = EnvelopeSniffer.Sniff(zip, "binary");

        Assert.Equal(["zip"], envelope.Layers);
        Assert.Equal(preset, envelope.Payload);
        Assert.Equal(SniffedKind.Vst3Preset, envelope.Kind);
        Assert.NotNull(envelope.Vst3Preset);
        Assert.Equal("Comp", Assert.Single(envelope.Vst3Preset!.Chunks).Id);
    }

    [Fact]
    public void Sniff_MultiEntryZipWithoutPreset_StaysOpaque()
    {
        var zip = PluginStateFixtureBuilder.ZipEntries(("a.bin", [1]), ("b.bin", [2]));

        var envelope = EnvelopeSniffer.Sniff(zip, "binary");

        Assert.Empty(envelope.Layers);
        Assert.Equal(zip, envelope.Payload);
        Assert.Equal(SniffedKind.Unknown, envelope.Kind);
        Assert.NotEmpty(envelope.Notes);
    }

    [Fact]
    public void Sniff_PlainTextPayloads_AreClassified()
    {
        var json = PluginStateFixtureBuilder.Json("[1,2,3]");
        var xml = PluginStateFixtureBuilder.Xml("<?xml version=\"1.0\"?><root />");
        var opaque = PluginStateFixtureBuilder.Utf8("not a self-describing payload");

        Assert.Equal(SniffedKind.Json, EnvelopeSniffer.Sniff(json, "binary").Kind);
        Assert.Equal(SniffedKind.Xml, EnvelopeSniffer.Sniff(xml, "binary").Kind);

        var unknown = EnvelopeSniffer.Sniff(opaque, "binary");
        Assert.Equal(SniffedKind.Unknown, unknown.Kind);
        Assert.Empty(unknown.Layers);
    }

    [Fact]
    public void Sniff_Vst3Preset_IsRecognisedWithoutLayers()
    {
        var preset = PluginStateFixtureBuilder.Vst3Preset(("Comp", [1]), ("Info", [2]));

        var envelope = EnvelopeSniffer.Sniff(preset, "binary");

        Assert.Equal(SniffedKind.Vst3Preset, envelope.Kind);
        Assert.Empty(envelope.Layers);
        Assert.Equal(preset, envelope.Payload);
        Assert.Equal(2, envelope.Vst3Preset!.Chunks.Count);
    }

    [Fact]
    public void Sniff_DepthCap_StopsAfterEightCompressionLayers()
    {
        var payload = PluginStateFixtureBuilder.Json("{\"gain\":0.5}");
        var nested = payload;
        for (var index = 0; index < 10; index++)
        {
            nested = PluginStateFixtureBuilder.Zlib(nested);
        }

        var envelope = EnvelopeSniffer.Sniff(nested, "binary");

        Assert.Equal(EnvelopeSniffer.MaxDepth, envelope.Layers.Count);
        Assert.All(envelope.Layers, layer => Assert.Equal("zlib", layer));
        Assert.Equal(SniffedKind.Unknown, envelope.Kind);
        Assert.Contains(envelope.Notes, note => note.Contains("depth cap", StringComparison.Ordinal));
        Assert.NotEqual(payload, envelope.Payload);
    }

    [Fact]
    public void Sniff_InvalidTextEncodings_KeepRawBytesWithNote()
    {
        var invalidHex = PluginStateFixtureBuilder.Utf8("zz-not-hex");
        var hex = EnvelopeSniffer.Sniff(invalidHex, "hex");
        Assert.Empty(hex.Layers);
        Assert.Equal(invalidHex, hex.Payload);
        Assert.Contains(hex.Notes, note => note.Contains("kept raw bytes", StringComparison.Ordinal));

        var invalidBase64 = PluginStateFixtureBuilder.Utf8("not base64 at all!!");
        var base64 = EnvelopeSniffer.Sniff(invalidBase64, "base64");
        Assert.Empty(base64.Layers);
        Assert.Equal(invalidBase64, base64.Payload);
        Assert.NotEmpty(base64.Notes);

        byte[] binary = [0x78, 0x9C, 0x00, 0xFF];
        var binaryWithHex = EnvelopeSniffer.Sniff(binary, "hex");
        Assert.Equal(binary, binaryWithHex.Payload);
        Assert.DoesNotContain("hex", binaryWithHex.Layers);
        Assert.NotEmpty(binaryWithHex.Notes);
    }

    [Fact]
    public void Sniff_EncodingChain_IsDeterministic()
    {
        var payload = PluginStateFixtureBuilder.Json("{\"gain\":0.5}");
        var blob = PluginStateFixtureBuilder.Hex(PluginStateFixtureBuilder.Zlib(payload));

        var first = EnvelopeSniffer.Sniff(blob, "hex");
        var second = EnvelopeSniffer.Sniff(blob, "hex");

        Assert.Equal("hex>zlib", first.EncodingChain);
        Assert.Equal(first.EncodingChain, second.EncodingChain);
        Assert.Equal(first.Layers, second.Layers);
        Assert.Equal(first.Payload, second.Payload);
        Assert.Equal(first.Kind, second.Kind);
    }

    [Fact]
    public void Rewrap_ReappliesLayersInReverse()
    {
        var first = PluginStateFixtureBuilder.Json("{\"gain\":0.5}");
        var second = PluginStateFixtureBuilder.Json("{\"gain\":0.75}");

        var zlibEnvelope = EnvelopeSniffer.Sniff(PluginStateFixtureBuilder.Zlib(first), "binary");
        var rewrappedZlib = EnvelopeSniffer.Rewrap(zlibEnvelope, second);
        var zlibAgain = EnvelopeSniffer.Sniff(rewrappedZlib, "binary");
        Assert.Equal(["zlib"], zlibAgain.Layers);
        Assert.Equal(second, zlibAgain.Payload);
        Assert.Equal(SniffedKind.Json, zlibAgain.Kind);

        var hexEnvelope = EnvelopeSniffer.Sniff(
            PluginStateFixtureBuilder.Hex(PluginStateFixtureBuilder.Zlib(first)),
            "hex");
        var rewrappedHex = EnvelopeSniffer.Rewrap(hexEnvelope, second);
        var hexAgain = EnvelopeSniffer.Sniff(rewrappedHex, "hex");
        Assert.Equal(["hex", "zlib"], hexAgain.Layers);
        Assert.Equal(second, hexAgain.Payload);

        var zipEnvelope = EnvelopeSniffer.Sniff(PluginStateFixtureBuilder.ZipSingle("state.json", first), "binary");
        var rewrappedZip = EnvelopeSniffer.Rewrap(zipEnvelope, second);
        var zipAgain = EnvelopeSniffer.Sniff(rewrappedZip, "binary");
        Assert.Equal(["zip"], zipAgain.Layers);
        Assert.Equal(second, zipAgain.Payload);
    }

    [Fact]
    public void BlobTextDecoder_ReportsReasonsForInvalidText()
    {
        Assert.False(BlobTextDecoder.TryDecode(PluginStateFixtureBuilder.Utf8("xyz"), "hex", out _, out var hexReason));
        Assert.NotNull(hexReason);
        Assert.False(BlobTextDecoder.TryDecode(PluginStateFixtureBuilder.Utf8("abc"), "base64", out _, out var base64Reason));
        Assert.NotNull(base64Reason);
        Assert.False(BlobTextDecoder.TryDecode([0xFF, 0xFE], "hex", out _, out var utf8Reason));
        Assert.NotNull(utf8Reason);
        Assert.True(BlobTextDecoder.TryDecode(Encoding.ASCII.GetBytes("0a0B"), "hex", out var decoded, out var reason));
        Assert.Null(reason);
        Assert.Equal(new byte[] { 0x0A, 0x0B }, decoded);
    }
}
