using System.IO.Compression;
using System.Text;
using ConflictResolutionEngine.Core.Abstractions;
using ConflictResolutionEngine.Native.Text;

namespace ConflictResolutionEngine.Tests.Native;

public sealed class ZipProjectDocumentTests
{
    private const string ProjectXml =
        "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<Project version=\"1.0\" id=\"dp:project\">\n  <Structure>\n    <Track id=\"dp:t1\" name=\"Drums\"/>\n  </Structure>\n</Project>\n";

    private static byte[] BuildZip(params (string Name, byte[] Content, DateTimeOffset Time, int Attributes)[] entries)
    {
        using var buffer = new MemoryStream();
        using (var archive = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, content, time, attributes) in entries)
            {
                var entry = archive.CreateEntry(name, CompressionLevel.Optimal);
                entry.LastWriteTime = time;
                entry.ExternalAttributes = attributes;
                using var target = entry.Open();
                target.Write(content, 0, content.Length);
            }
        }

        return buffer.ToArray();
    }

    private static (string Name, byte[] Content, DateTimeOffset Time, int Attributes)[] SampleEntries()
    {
        var time = new DateTimeOffset(2024, 5, 6, 7, 8, 10, TimeSpan.Zero);
        return
        [
            ("metadata.xml", Encoding.UTF8.GetBytes("<MetaData/>"), time, 0),
            ("project.xml", Encoding.UTF8.GetBytes(ProjectXml), time.AddSeconds(2), unchecked((int)0x81A40000)),
            ("audio/kick.wav", [0x52, 0x49, 0x46, 0x46, 0x00, 0x01, 0x02, 0x03], time.AddSeconds(4), unchecked((int)0x81A40000)),
            ("plugins/p1.vstpreset", [0x56, 0x53, 0x54, 0x33, 0x00, 0xFF, 0xFE], time.AddSeconds(6), 0),
        ];
    }

    [Fact]
    public void DecodeEncode_NoOp_PreservesOrderTimestampsAttributesAndBytes()
    {
        var entries = SampleEntries();
        var original = BuildZip(entries);
        var document = ZipProjectDocument.Decode(original);

        Dictionary<string, DateTimeOffset> expectedTimes;
        using (var originalArchive = new ZipArchive(new MemoryStream(original), ZipArchiveMode.Read))
        {
            expectedTimes = originalArchive.Entries.ToDictionary(
                static entry => entry.FullName,
                static entry => entry.LastWriteTime,
                StringComparer.Ordinal);
        }

        Assert.Equal(
            ["metadata.xml", "project.xml", "audio/kick.wav", "plugins/p1.vstpreset"],
            document.Entries.Select(static entry => entry.Name));
        foreach (var entry in document.Entries)
        {
            Assert.Equal(expectedTimes[entry.Name], entry.LastWriteTime);
        }

        var xmlEntry = document.TryGetEntry(ZipProjectDocument.ProjectXmlEntryName);
        Assert.NotNull(xmlEntry);
        Assert.True(xmlEntry.IsText);
        Assert.Equal(ProjectXml, xmlEntry.Text);
        Assert.NotNull(xmlEntry.Xml);
        Assert.Equal(ZipProjectDocument.ProjectXmlStreamId, xmlEntry.Xml.StreamId);
        Assert.Equal("zip:metadata.xml", document.Entries[0].StreamId);
        Assert.Null(document.Entries[2].StreamId);

        var wav = document.TryGetEntry("audio/kick.wav");
        Assert.NotNull(wav);
        Assert.False(wav.IsText);
        Assert.Equal(entries[2].Content, wav.Bytes);
        Assert.Equal(entries[2].Attributes, wav.ExternalAttributes);

        var encoded = document.Encode();
        Assert.Equal(encoded, document.Encode());

        // No data descriptors (general-purpose flag bit 3) and no extra fields in the first local header.
        Assert.Equal(0, encoded[6] & 0x08);
        Assert.Equal(0, encoded[28] | (encoded[29] << 8));

        var reencoded = ZipProjectDocument.Decode(encoded);
        Assert.Equal(4, reencoded.Entries.Count);
        Assert.Equal(entries[0].Content, Encoding.UTF8.GetBytes(reencoded.Entries[0].Text!));
        Assert.Equal(ProjectXml, reencoded.Entries[1].Text);
        Assert.Equal(entries[2].Content, reencoded.Entries[2].Bytes);
        Assert.Equal(entries[3].Content, reencoded.Entries[3].Bytes);
        foreach (var pair in document.Entries.Zip(reencoded.Entries))
        {
            Assert.Equal(pair.First.LastWriteTime, pair.Second.LastWriteTime);
            Assert.Equal(pair.First.ExternalAttributes, pair.Second.ExternalAttributes);
        }

        Assert.Equal(encoded, reencoded.Encode());
    }

    [Fact]
    public void ProjectXmlSplices_ApplyAndRoundTrip()
    {
        var document = ZipProjectDocument.Decode(BuildZip(SampleEntries()));
        var xml = document.TryGetEntry("project.xml")!.Xml!;
        var track = xml.FindByIndexPath("0/0");
        Assert.Equal("Track", track.Name);
        Assert.True(xml.TryGetAttributeSpan(track, "name", out var start, out var length));

        var patched = document.Apply(
            [new TextSplice(ZipProjectDocument.ProjectXmlStreamId, start, length, "Drums 2")]);

        var patchedXml = patched.TryGetEntry("project.xml")!.Xml!;
        Assert.Equal("Drums 2", patchedXml.FindByIndexPath("0/0").GetAttribute("name"));
        Assert.Contains("name=\"Drums 2\"", patchedXml.Text, StringComparison.Ordinal);
        Assert.Equal(patchedXml.Text, patched.Streams.Single(static stream => stream.Id == ZipProjectDocument.ProjectXmlStreamId).Text);

        var roundTripped = ZipProjectDocument.Decode(patched.Encode());
        Assert.Equal(patchedXml.Text, roundTripped.TryGetEntry("project.xml")!.Text);
        Assert.Equal("Drums 2", roundTripped.TryGetEntry("project.xml")!.Xml!.FindByIndexPath("0/0").GetAttribute("name"));
    }

    [Fact]
    public void Apply_RejectsUnknownStreamAndOverlaps()
    {
        var document = ZipProjectDocument.Decode(BuildZip(SampleEntries()));

        Assert.Throws<ArgumentException>(() => document.Apply([new TextSplice("zip:missing.xml", 0, 0, "x")]));
        Assert.Throws<ArgumentException>(() => document.Apply([new TextSplice("als:xml", 0, 0, "x")]));
        Assert.Throws<ArgumentException>(() => document.Apply(
        [
            new TextSplice(ZipProjectDocument.ProjectXmlStreamId, 0, 5, "AAAAA"),
            new TextSplice(ZipProjectDocument.ProjectXmlStreamId, 3, 2, "BB"),
        ]));
    }

    [Fact]
    public void ReplaceEntryBytes_AndAddEntry_RoundTrip()
    {
        var document = ZipProjectDocument.Decode(BuildZip(SampleEntries()));
        byte[] replacement = [1, 2, 3, 4, 5];
        byte[] addedBytes = [9, 8, 7];

        var replaced = document.ReplaceEntryBytes("plugins/p1.vstpreset", replacement);
        Assert.Equal(replacement, replaced.TryGetEntry("plugins/p1.vstpreset")!.Bytes);
        Assert.Equal(
            document.TryGetEntry("plugins/p1.vstpreset")!.LastWriteTime,
            replaced.TryGetEntry("plugins/p1.vstpreset")!.LastWriteTime);

        var added = replaced.AddEntry("plugins/p2.clapstate", addedBytes);
        Assert.Equal(5, added.Entries.Count);
        Assert.Equal("plugins/p2.clapstate", added.Entries[^1].Name);
        Assert.Equal(ZipProjectDocument.NewEntryTimestamp, added.Entries[^1].LastWriteTime);

        var round = ZipProjectDocument.Decode(added.Encode());
        Assert.Equal(5, round.Entries.Count);
        Assert.Equal(replacement, round.TryGetEntry("plugins/p1.vstpreset")!.Bytes);
        Assert.Equal(addedBytes, round.TryGetEntry("plugins/p2.clapstate")!.Bytes);

        Assert.Throws<KeyNotFoundException>(() => document.ReplaceEntryBytes("missing.bin", [1]));
        Assert.Throws<ArgumentException>(() => document.AddEntry("audio/kick.wav", [1]));
        Assert.Throws<FormatException>(() => document.AddEntry("../evil.bin", [1]));
    }

    [Theory]
    [InlineData("../evil.txt")]
    [InlineData("/abs.txt")]
    [InlineData("a/../../b.txt")]
    [InlineData("C:/windows/system32.txt")]
    [InlineData("./a.txt")]
    [InlineData("dir/")]
    [InlineData("a//b.txt")]
    public void Decode_RejectsUnsafeEntryNames(string name)
    {
        var bytes = BuildZip((name, Encoding.UTF8.GetBytes("x"), new DateTimeOffset(2024, 1, 1, 0, 0, 0, TimeSpan.Zero), 0));

        Assert.Throws<FormatException>(() => ZipProjectDocument.Decode(bytes));
    }

    [Fact]
    public void Decode_NormalizesBackslashSeparators()
    {
        byte[] content = [1, 2, 3];
        var bytes = BuildZip(("audio\\kick.wav", content, new DateTimeOffset(2024, 1, 1, 0, 0, 0, TimeSpan.Zero), 0));

        var document = ZipProjectDocument.Decode(bytes);
        var entry = Assert.Single(document.Entries);
        Assert.Equal("audio/kick.wav", entry.Name);
        Assert.Equal(content, entry.Bytes);
    }

    [Fact]
    public void Decode_EnforcesCapsAndRejectsMalformedArchive()
    {
        var time = new DateTimeOffset(2024, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var bytes = BuildZip(
            ("a.xml", Encoding.UTF8.GetBytes("<a/>"), time, 0),
            ("b.bin", new byte[64], time, 0),
            ("c.bin", new byte[64], time, 0));

        Assert.Throws<FormatException>(() => ZipProjectDocument.Decode(bytes, maxEntries: 2));
        Assert.Throws<FormatException>(() => ZipProjectDocument.Decode(bytes, maxEntryUncompressed: 32));
        Assert.Throws<FormatException>(() => ZipProjectDocument.Decode(bytes, maxTotalUncompressed: 100));
        Assert.Throws<ArgumentOutOfRangeException>(() => ZipProjectDocument.Decode(bytes, maxEntries: 0));
        Assert.Throws<FormatException>(() => ZipProjectDocument.Decode([1, 2, 3, 4, 5]));
    }
}
