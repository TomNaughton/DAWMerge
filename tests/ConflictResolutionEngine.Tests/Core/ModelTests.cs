using System.Text;
using ConflictResolutionEngine.Core.Model;

namespace ConflictResolutionEngine.Tests.Core;

public sealed class ModelTests
{
    [Fact]
    public void ContentHash_HexRoundTrip_AndStreaming()
    {
        var hash = ContentHash.OfString("dawmerge");
        var hex = hash.ToString();

        Assert.Equal(ContentHash.ByteLength * 2, hex.Length);
        Assert.All(hex, static character => Assert.True((character >= '0' && character <= '9') || (character >= 'a' && character <= 'f')));
        Assert.Equal(hex[..ContentHash.ShortHexLength], hash.ShortHex);

        Assert.True(ContentHash.TryParseHex(hex, out var parsed));
        Assert.Equal(hash, parsed);
        Assert.True(ContentHash.TryParseHex(hex.ToUpperInvariant(), out var upperParsed));
        Assert.Equal(hash, upperParsed);
        Assert.False(ContentHash.TryParseHex("zz", out _));
        Assert.False(ContentHash.TryParseHex(hex[..10], out _));

        var bytes = Encoding.UTF8.GetBytes("dawmerge");
        Assert.Equal(hash, ContentHash.Of(bytes));
        using var stream = new MemoryStream(bytes);
        Assert.Equal(hash, ContentHash.OfStream(stream));

        Assert.True(ContentHash.OfString("dawmerge") == hash);
        Assert.False(ContentHash.OfString("other") == hash);
    }

    [Fact]
    public void EntityPath_KeysDepthAndSegments()
    {
        var sessionId = new EntityId(EntityKind.Session, "als:liveset");
        var trackId = new EntityId(EntityKind.Track, "als:5");
        var root = new EntityPath(null, sessionId);
        var trackPath = new EntityPath(root, trackId);

        Assert.Equal(1, root.Depth);
        Assert.Equal(2, trackPath.Depth);
        Assert.Null(root.Parent);
        Assert.Equal(root, trackPath.Parent);

        var expected = new[] { sessionId, trackId };
        Assert.Equal(expected, trackPath.Segments);
        Assert.Equal(string.Concat(sessionId.ToString(), "/", trackId.ToString()), trackPath.KeyString());
    }

    [Fact]
    public void EntityId_NoneAndParseRoundTrip()
    {
        Assert.True(EntityId.None.IsNone);
        Assert.Equal(EntityKind.Session, EntityId.None.Kind);
        Assert.Equal(string.Empty, EntityId.None.LocalId);

        var id = new EntityId(EntityKind.Device, "als:13");
        Assert.True(EntityId.TryParse(id.ToString(), out var parsed));
        Assert.Equal(id, parsed);
        Assert.False(id.IsNone);

        Assert.True(EntityId.TryParse(EntityId.None.ToString(), out var noneParsed));
        Assert.Equal(EntityId.None, noneParsed);
        Assert.False(EntityId.TryParse("Track", out _));
        Assert.False(EntityId.TryParse("Nope:1", out _));
        Assert.False(EntityId.TryParse("", out _));
    }

    [Fact]
    public void FieldValueComparer_ExactAndTolerant()
    {
        var descriptor = new FieldDescriptor("volume", ValueUnit.LinearGain);
        var exact = FieldValueComparer.Exact;
        var tolerant = FieldValueComparer.Tolerant(descriptor);

        var value = new NumberFieldValue(0.5, ValueUnit.LinearGain, "0.5");
        var identical = new NumberFieldValue(0.5, ValueUnit.LinearGain, "0.5");
        var sameTextWithDifferentRaw = new NumberFieldValue(0.5, ValueUnit.LinearGain, "0.50");
        var nearlyEqual = new NumberFieldValue(0.5 + 1e-9, ValueUnit.LinearGain, "0.500000001");
        var veryDifferent = new NumberFieldValue(0.75, ValueUnit.LinearGain, "0.75");
        var differentUnit = new NumberFieldValue(0.5 + 1e-9, ValueUnit.Decibels, "0.500000001");

        Assert.True(exact.Equals(value, identical));
        Assert.False(exact.Equals(value, sameTextWithDifferentRaw));
        Assert.False(exact.Equals(value, nearlyEqual));
        Assert.True(tolerant.Equals(value, sameTextWithDifferentRaw));
        Assert.True(tolerant.Equals(value, nearlyEqual));
        Assert.False(tolerant.Equals(value, veryDifferent));
        Assert.False(tolerant.Equals(value, differentUnit));

        var relative = new FieldDescriptor("gain", RelativeEpsilon: 1e-3, AbsoluteEpsilon: 0);
        var relativeComparer = FieldValueComparer.Tolerant(relative);
        Assert.True(relativeComparer.Equals(
            new NumberFieldValue(1000.0, ValueUnit.None, "1000"),
            new NumberFieldValue(1000.5, ValueUnit.None, "1000.5")));
        Assert.False(relativeComparer.Equals(
            new NumberFieldValue(1000.0, ValueUnit.None, "1000"),
            new NumberFieldValue(1002.0, ValueUnit.None, "1002")));

        Assert.True(exact.Equals(new TextFieldValue("a"), new TextFieldValue("a")));
        Assert.False(exact.Equals(new TextFieldValue("a"), new TextFieldValue("b")));
        Assert.False(tolerant.Equals(new BoolFieldValue(true), new BoolFieldValue(false)));
        Assert.True(tolerant.Equals(NullFieldValue.Instance, new NullFieldValue()));
        Assert.False(tolerant.Equals(new ReferenceFieldValue(new EntityId(EntityKind.Track, "a")), new ReferenceFieldValue(new EntityId(EntityKind.Track, "b"))));

        Assert.True(
            exact.Equals(
                new BlobFieldValue(ContentHash.OfString("abc"), 3, "hex", "plugin-state", "616263"),
                new BlobFieldValue(ContentHash.OfString("abc"), 3, "hex", "plugin-state", "616263")));
        Assert.False(
            exact.Equals(
                new BlobFieldValue(ContentHash.OfString("abc"), 3, "hex", "plugin-state", "616263"),
                new BlobFieldValue(ContentHash.OfString("abc"), 3, "hex", "plugin-state", "616264")));
    }

    [Fact]
    public void FieldValueComparer_TolerantHashCode_CompatibleWithEquality()
    {
        var comparer = FieldValueComparer.Tolerant(new FieldDescriptor("volume"));
        var left = new NumberFieldValue(0.5, ValueUnit.LinearGain, "0.5");
        var right = new NumberFieldValue(0.5 + 1e-9, ValueUnit.LinearGain, "0.500000001");

        Assert.True(comparer.Equals(left, right));
        Assert.Equal(comparer.GetHashCode(left), comparer.GetHashCode(right));
    }

    [Fact]
    public void ProjectGraphBuilder_BuildsGraphWithPathsAndDisplayPaths()
    {
        var sessionId = new EntityId(EntityKind.Session, "als:liveset");
        var trackId = new EntityId(EntityKind.Track, "als:5");
        var clipId = new EntityId(EntityKind.Clip, "als:9");

        var builder = new ProjectGraphBuilder("ableton.als", "12", 1)
            .AddEntity(sessionId, EntityKind.Session, name: "Live Set")
            .AddEntity(trackId, EntityKind.Track, sessionId, "Drums")
            .AddEntity(clipId, EntityKind.Clip, trackId, "Kick")
            .AddChild(sessionId, trackId)
            .AddChild(trackId, clipId)
            .SetField(trackId, "volume", new NumberFieldValue(0.5, ValueUnit.LinearGain, "0.5"));

        var graph = builder.Build();

        Assert.Equal(sessionId, graph.RootId);
        Assert.Equal(3, graph.Entities.Count);
        Assert.Equal(3, graph.PathOf(clipId).Depth);
        Assert.Equal("session[als:liveset] \"Live Set\"/track[als:5] \"Drums\"", graph.DisplayPath(trackId));

        var children = graph.ChildrenOf(sessionId);
        Assert.Single(children);
        Assert.Equal(trackId, children[0].Id);

        var descendants = graph.Descendants(sessionId).ToArray();
        Assert.Equal(2, descendants.Length);
        Assert.Equal(trackId, descendants[0].Id);
        Assert.Equal(clipId, descendants[1].Id);

        var fields = graph.EnumerateFields().ToArray();
        Assert.Single(fields);
        Assert.Equal(trackId, fields[0].Entity.Id);
        Assert.Equal("volume", fields[0].FieldName);

        Assert.False(graph.TryGetEntity(new EntityId(EntityKind.Track, "missing"), out _));
        Assert.Throws<KeyNotFoundException>(() => graph.Entity(new EntityId(EntityKind.Track, "missing")));

        var renamed = graph.WithEntity(graph.Entity(trackId) with { Name = "Drums 2" });
        Assert.Equal("session[als:liveset] \"Live Set\"/track[als:5] \"Drums 2\"", renamed.DisplayPath(trackId));
    }

    [Fact]
    public void ProjectGraphBuilder_RejectsOrphanChildrenAndSymmetryViolations()
    {
        var sessionId = new EntityId(EntityKind.Session, "als:liveset");
        var trackId = new EntityId(EntityKind.Track, "als:5");

        var orphanBuilder = new ProjectGraphBuilder("ableton.als")
            .AddEntity(sessionId, EntityKind.Session)
            .AddEntity(trackId, EntityKind.Track, sessionId);
        var orphan = Assert.Throws<InvalidOperationException>(() => orphanBuilder.Build());
        Assert.Contains("Track:als:5", orphan.Message);

        var unparentedChildBuilder = new ProjectGraphBuilder("ableton.als")
            .AddEntity(sessionId, EntityKind.Session)
            .AddEntity(trackId, EntityKind.Track)
            .AddChild(sessionId, trackId);
        var unparented = Assert.Throws<InvalidOperationException>(() => unparentedChildBuilder.Build());
        Assert.Contains("Track:als:5", unparented.Message);
    }

    [Fact]
    public void ProjectGraphBuilder_RejectsDuplicateChildren()
    {
        var sessionId = new EntityId(EntityKind.Session, "als:liveset");
        var trackId = new EntityId(EntityKind.Track, "als:5");

        var builder = new ProjectGraphBuilder("ableton.als")
            .AddEntity(sessionId, EntityKind.Session)
            .AddEntity(trackId, EntityKind.Track, sessionId)
            .AddChild(sessionId, trackId);

        var exception = Assert.Throws<InvalidOperationException>(() => builder.AddChild(sessionId, trackId));
        Assert.Contains("Track:als:5", exception.Message);
    }

    [Fact]
    public void ProjectGraphBuilder_RejectsCyclesAndMultipleRoots()
    {
        var first = new EntityId(EntityKind.Track, "als:1");
        var second = new EntityId(EntityKind.Track, "als:2");

        var cycleBuilder = new ProjectGraphBuilder("ableton.als")
            .AddEntity(first, EntityKind.Track, second)
            .AddEntity(second, EntityKind.Track, first)
            .AddChild(first, second)
            .AddChild(second, first);
        Assert.Throws<InvalidOperationException>(() => cycleBuilder.Build());

        var selfParentBuilder = new ProjectGraphBuilder("ableton.als")
            .AddEntity(first, EntityKind.Track, first)
            .AddChild(first, first);
        Assert.Throws<InvalidOperationException>(() => selfParentBuilder.Build());

        var twoRootsBuilder = new ProjectGraphBuilder("ableton.als")
            .AddEntity(first, EntityKind.Track)
            .AddEntity(second, EntityKind.Track);
        Assert.Throws<InvalidOperationException>(() => twoRootsBuilder.Build());
    }

    [Fact]
    public void ProjectGraphBuilder_RejectsDanglingReferences_UnlessExternal()
    {
        var sessionId = new EntityId(EntityKind.Session, "als:liveset");
        var missingTrack = new EntityId(EntityKind.Track, "als:404");

        var builder = new ProjectGraphBuilder("ableton.als")
            .AddEntity(sessionId, EntityKind.Session)
            .SetField(sessionId, "selected", new ReferenceFieldValue(missingTrack));

        var exception = Assert.Throws<InvalidOperationException>(() => builder.Build());
        Assert.Contains("Track:als:404", exception.Message);

        builder.AddExternalReference(missingTrack);
        var graph = builder.Build();
        Assert.Contains(missingTrack, graph.ExternalReferences);
    }

    [Fact]
    public void TimelineProjection_ValueEqualityAndPreviewSupport()
    {
        var trackId = new EntityId(EntityKind.Track, "als:5");
        var clipId = new EntityId(EntityKind.Clip, "als:9");
        var noteId = new EntityId(EntityKind.MidiNote, "als:note:9:1");
        var clip = new TimelineClip(clipId, "Kick", TimelineContentKind.Audio, 0.0, 1.0, true, trackId);
        var note = new TimelineNote(noteId, clipId, 36, 0.0, 0.5, 100.0);
        var left = new TimelineProjection(
            [new TimelineTrack(trackId, "Drums", [clip], [note])],
            4.0);
        var right = new TimelineProjection(
            [new TimelineTrack(trackId, "Drums", [clip], [note])],
            4.0);

        Assert.Equal(left, right);
        Assert.Equal(left.GetHashCode(), right.GetHashCode());
        Assert.True(left.IsPreviewSupported);

        var differentLength = left with { LengthSeconds = 8.0 };
        Assert.NotEqual(left, differentLength);

        var unsupported = new TimelineProjection(
            [new TimelineTrack(trackId, "Drums", [clip], [note])],
            4.0,
            "ableton tempo map not lifted in v1");
        Assert.False(unsupported.IsPreviewSupported);
    }
}
