using System.Buffers.Binary;
using System.Text;
using ConflictResolutionEngine.Core.Model;
using ConflictResolutionEngine.PluginState.Vst3;
using ConflictResolutionEngine.Tests.Fixtures;

namespace ConflictResolutionEngine.Tests.PluginState;

public sealed class Vst3PresetContainerTests
{
    [Fact]
    public void CanonicalPreset_RoundTripsByteIdentically()
    {
        var bytes = PluginStateFixtureBuilder.Vst3Preset(
            ("Comp", [1, 2, 3]),
            ("Cont", [4]),
            ("Prog", [5, 6]),
            ("Info", [7, 8, 9, 10]));

        Assert.True(Vst3PresetContainer.TryParse(bytes, out var container, out var error));
        Assert.Null(error);
        Assert.NotNull(container);
        Assert.Equal(PluginStateFixtureBuilder.DefaultClassId, container!.ClassId);
        Assert.Equal(1, container.Version);
        Assert.Equal(["Comp", "Cont", "Prog", "Info"], container.Chunks.Select(chunk => chunk.Id).ToArray());
        Assert.Equal(new byte[] { 5, 6 }, container.FindChunk("Prog")!.Data);

        Assert.Equal(bytes, container.ToBytes());
        var listOffset = BinaryPrimitives.ReadInt64LittleEndian(bytes.AsSpan(40, 8));
        Assert.Equal(48 + 3 + 1 + 2 + 4, listOffset);
        Assert.Equal("List", Encoding.ASCII.GetString(bytes, (int)listOffset, 4));
    }

    [Fact]
    public void NonCanonicalPreset_IsReLaidOutCanonically()
    {
        var fixtureBytes = DawProjectFixtureBuilder.BuildVstPresetBytes(DawProjectFixtureBuilder.CreateStateBytes("p1"));
        Assert.Equal(48L, BinaryPrimitives.ReadInt64LittleEndian(fixtureBytes.AsSpan(40, 8)));

        Assert.True(Vst3PresetContainer.TryParse(fixtureBytes, out var container, out var error));
        Assert.Null(error);
        Assert.NotNull(container);
        Assert.Equal(["Comp", "Cont", "Prog", "Info"], container!.Chunks.Select(chunk => chunk.Id).ToArray());

        var canonical = container.ToBytes();
        Assert.NotEqual(fixtureBytes, canonical);
        Assert.True(Vst3PresetContainer.TryParse(canonical, out var reparsed, out var reparseError));
        Assert.Null(reparseError);
        Assert.Equal(container.ClassId, reparsed!.ClassId);
        Assert.Equal(container.Chunks.Count, reparsed.Chunks.Count);
        for (var index = 0; index < container.Chunks.Count; index++)
        {
            Assert.Equal(container.Chunks[index].Id, reparsed.Chunks[index].Id);
            Assert.Equal(container.Chunks[index].Data, reparsed.Chunks[index].Data);
        }

        Assert.Equal(canonical, reparsed.ToBytes());
    }

    [Fact]
    public void MalformedInputs_AreRejectedWithoutThrowing()
    {
        var valid = PluginStateFixtureBuilder.Vst3Preset(("Comp", [1, 2, 3]), ("Info", [4]));
        var listOffset = (int)BinaryPrimitives.ReadInt64LittleEndian(valid.AsSpan(40, 8));

        AssertRejected([], "truncated");
        AssertRejected(valid[..20], "truncated");
        AssertRejected(new byte[60], "VST3");

        var badHeader = (byte[])valid.Clone();
        badHeader[0] = (byte)'X';
        AssertRejected(badHeader, "VST3");

        var badVersion = (byte[])valid.Clone();
        BinaryPrimitives.WriteInt32LittleEndian(badVersion.AsSpan(4, 4), 2);
        AssertRejected(badVersion, "version");

        var badClassId = (byte[])valid.Clone();
        badClassId[8] = 0x01;
        AssertRejected(badClassId, "ASCII");

        var badListOffset = (byte[])valid.Clone();
        BinaryPrimitives.WriteInt64LittleEndian(badListOffset.AsSpan(40, 8), valid.Length);
        AssertRejected(badListOffset, "offset");

        var badListId = (byte[])valid.Clone();
        badListId[listOffset] = (byte)'X';
        AssertRejected(badListId, "List");

        var tooManyChunks = (byte[])valid.Clone();
        BinaryPrimitives.WriteInt32LittleEndian(tooManyChunks.AsSpan(listOffset + 4, 4), 129);
        AssertRejected(tooManyChunks, "chunk count");

        AssertRejected(valid[..^4], "truncated");
    }

    [Fact]
    public void OverlappingAndOutOfBoundsChunks_AreRejected()
    {
        var valid = PluginStateFixtureBuilder.Vst3Preset(("Comp", [1, 2, 3, 4]), ("Cont", [5, 6, 7, 8]));
        var listOffset = (int)BinaryPrimitives.ReadInt64LittleEndian(valid.AsSpan(40, 8));
        var entriesStart = listOffset + 8;

        var overlapping = (byte[])valid.Clone();
        BinaryPrimitives.WriteInt64LittleEndian(overlapping.AsSpan(entriesStart + 20 + 4, 8), 48);
        AssertRejected(overlapping, "overlaps");

        var outOfBounds = (byte[])valid.Clone();
        BinaryPrimitives.WriteInt64LittleEndian(outOfBounds.AsSpan(entriesStart + 20 + 12, 8), 10_000);
        AssertRejected(outOfBounds, "outside");

        var intoHeader = (byte[])valid.Clone();
        BinaryPrimitives.WriteInt64LittleEndian(intoHeader.AsSpan(entriesStart + 4, 8), 8);
        AssertRejected(intoHeader, "outside");

        var intoList = (byte[])valid.Clone();
        BinaryPrimitives.WriteInt64LittleEndian(intoList.AsSpan(entriesStart + 4, 8), listOffset - 1);
        AssertRejected(intoList, "chunk list");
    }

    [Fact]
    public void TotalSizeCap_IsEnforced()
    {
        var valid = PluginStateFixtureBuilder.Vst3Preset(("Comp", [1, 2, 3]));

        Assert.False(Vst3PresetParser.TryParse(valid, out var container, out var error, maxBlobBytes: 32));
        Assert.Null(container);
        Assert.NotNull(error);
        Assert.Contains("cap", error, StringComparison.Ordinal);
        Assert.True(Vst3PresetContainer.TryParse(valid, out _, out _));
    }

    private static void AssertRejected(byte[] blob, string expectedFragment)
    {
        Assert.False(Vst3PresetContainer.TryParse(blob, out var container, out var error));
        Assert.Null(container);
        Assert.NotNull(error);
        Assert.Contains(expectedFragment, error, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void UnionMerge_CombinesDisjointChunkChanges()
    {
        var baseContainer = Parse(PluginStateFixtureBuilder.Vst3Preset(("Comp", [1]), ("Info", [2])));
        var ours = Parse(PluginStateFixtureBuilder.Vst3Preset(("Comp", [9]), ("Info", [2])));
        var theirs = Parse(PluginStateFixtureBuilder.Vst3Preset(("Comp", [1]), ("Info", [8])));

        var result = Vst3ChunkUnionMerger.TryMerge(baseContainer, ours, theirs);

        Assert.True(result.Success);
        Assert.Null(result.Reason);
        Assert.Empty(result.ConflictingChunkIds);
        Assert.NotNull(result.Merged);
        Assert.Equal(["Comp", "Info"], result.Merged!.Chunks.Select(chunk => chunk.Id).ToArray());
        Assert.Equal(new byte[] { 9 }, result.Merged.FindChunk("Comp")!.Data);
        Assert.Equal(new byte[] { 8 }, result.Merged.FindChunk("Info")!.Data);
    }

    [Fact]
    public void UnionMerge_SameChunkConflict_ReportsConflictingIds()
    {
        var baseContainer = Parse(PluginStateFixtureBuilder.Vst3Preset(("Comp", [1]), ("Info", [2])));
        var ours = Parse(PluginStateFixtureBuilder.Vst3Preset(("Comp", [7]), ("Info", [2])));
        var theirs = Parse(PluginStateFixtureBuilder.Vst3Preset(("Comp", [8]), ("Info", [2])));

        var result = Vst3ChunkUnionMerger.TryMerge(baseContainer, ours, theirs);

        Assert.False(result.Success);
        Assert.Null(result.Merged);
        Assert.Equal(["Comp"], result.ConflictingChunkIds);
        Assert.NotNull(result.Reason);
    }

    [Fact]
    public void UnionMerge_OrdersNewChunksOursFirstThenTheirsById()
    {
        var baseContainer = Parse(PluginStateFixtureBuilder.Vst3Preset(("Info", [0])));
        var ours = Parse(PluginStateFixtureBuilder.Vst3Preset(("Info", [0]), ("Prog", [1]), ("Cont", [2])));
        var theirs = Parse(PluginStateFixtureBuilder.Vst3Preset(("Info", [0]), ("Comp", [3]), ("Cont", [2])));

        var result = Vst3ChunkUnionMerger.TryMerge(baseContainer, ours, theirs);

        Assert.True(result.Success);
        Assert.Equal(["Info", "Cont", "Prog", "Comp"], result.Merged!.Chunks.Select(chunk => chunk.Id).ToArray());
        Assert.Equal(new byte[] { 2 }, result.Merged.FindChunk("Cont")!.Data);
        Assert.Equal(new byte[] { 1 }, result.Merged.FindChunk("Prog")!.Data);
        Assert.Equal(new byte[] { 3 }, result.Merged.FindChunk("Comp")!.Data);
    }

    [Fact]
    public void UnionMerge_RemovesChunkDeletedByOneSide()
    {
        var baseContainer = Parse(PluginStateFixtureBuilder.Vst3Preset(("Comp", [1]), ("Info", [2])));
        var ours = Parse(PluginStateFixtureBuilder.Vst3Preset(("Comp", [1])));
        var theirs = Parse(PluginStateFixtureBuilder.Vst3Preset(("Comp", [1]), ("Info", [2])));

        var result = Vst3ChunkUnionMerger.TryMerge(baseContainer, ours, theirs);

        Assert.True(result.Success);
        Assert.Equal(["Comp"], result.Merged!.Chunks.Select(chunk => chunk.Id).ToArray());
    }

    [Fact]
    public void UnionMerge_ClassIdMismatch_FailsWithoutChunkConflicts()
    {
        var baseContainer = Parse(PluginStateFixtureBuilder.Vst3Preset(("Comp", [1])));
        var ours = Parse(PluginStateFixtureBuilder.Vst3Preset(("Comp", [2])));
        var theirs = Parse(PluginStateFixtureBuilder.Vst3Preset(PluginStateFixtureBuilder.OtherClassId, ("Comp", [1])));

        var result = Vst3ChunkUnionMerger.TryMerge(baseContainer, ours, theirs);

        Assert.False(result.Success);
        Assert.Null(result.Merged);
        Assert.Empty(result.ConflictingChunkIds);
        Assert.NotNull(result.Reason);
        Assert.Contains("class id", result.Reason, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Introspector_ReportsChunkIdsSizesAndHashesOnly()
    {
        var bytes = PluginStateFixtureBuilder.Vst3Preset(("Comp", [1, 2, 3]), ("Info", [4, 5]));
        var container = Parse(bytes);

        var introspection = Vst3PresetIntrospector.Introspect(container);

        Assert.Equal("vst3.chunks", introspection.Method);
        Assert.Equal(PluginStateFixtureBuilder.DefaultClassId, introspection.ClassId);
        Assert.Equal(1, introspection.Version);
        Assert.Equal(2, introspection.Chunks.Count);
        Assert.Equal("Comp", introspection.Chunks[0].Id);
        Assert.Equal(3, introspection.Chunks[0].Size);
        Assert.Equal(ContentHash.Of(new byte[] { 1, 2, 3 }), introspection.Chunks[0].Hash);
        Assert.Equal("Info", introspection.Chunks[1].Id);
        Assert.Equal(ContentHash.Of(new byte[] { 4, 5 }), introspection.Chunks[1].Hash);

        Assert.NotNull(Vst3PresetIntrospector.TryIntrospect(bytes));
        Assert.Null(Vst3PresetIntrospector.TryIntrospect(Encoding.ASCII.GetBytes("plain text, not a preset container")));
    }

    [Fact]
    public void ChunkIds_KnowTheDocumentedIds()
    {
        Assert.Equal(["Comp", "Cont", "Prog", "Info"], Vst3ChunkIds.Known);
        Assert.True(Vst3ChunkIds.IsKnown(Vst3ChunkIds.Comp));
        Assert.True(Vst3ChunkIds.IsKnown(Vst3ChunkIds.Cont));
        Assert.True(Vst3ChunkIds.IsKnown(Vst3ChunkIds.Prog));
        Assert.True(Vst3ChunkIds.IsKnown(Vst3ChunkIds.Info));
        Assert.False(Vst3ChunkIds.IsKnown("Xxxx"));
    }

    private static Vst3PresetContainer Parse(byte[] bytes)
    {
        Assert.True(Vst3PresetContainer.TryParse(bytes, out var container, out var error));
        Assert.Null(error);
        return container!;
    }
}
