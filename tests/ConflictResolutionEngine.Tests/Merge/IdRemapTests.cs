using ConflictResolutionEngine.Core.Abstractions;
using ConflictResolutionEngine.Core.Model;
using ConflictResolutionEngine.Formats.Ableton;
using ConflictResolutionEngine.Formats.DawProject;
using ConflictResolutionEngine.Formats.Reaper;
using ConflictResolutionEngine.Native.Text;
using ConflictResolutionEngine.Tests.Core;

namespace ConflictResolutionEngine.Tests.Merge;

public sealed class IdRemapTests
{
    private static ProjectGraph GraphWith(params EntityId[] ids)
    {
        var root = new EntityId(EntityKind.Session, "session:1");
        var builder = new ProjectGraphBuilder("test.format", "1", 1)
            .AddEntity(root, EntityKind.Session, name: "root", nativeDigest: ContentHash.OfString("root"));
        foreach (var id in ids)
        {
            builder.AddEntity(id, id.Kind, root, null, null, ContentHash.OfString(id.LocalId), false);
            builder.AddChild(root, id);
        }

        return builder.Build();
    }

    private static ProjectGraph MergeGraph() => MergeTestGraphs.Build([MergeTestGraphs.Track("als:5")]);

    [Fact]
    public void AlsIdAllocator_AllocatesFreshIdsForDonorAndKeepsOursIds()
    {
        var graph = MergeGraph();
        var first = new AlsIdAllocator(graph);
        var second = new AlsIdAllocator(graph);
        var donorTrack = new EntityId(EntityKind.Track, "als:30");

        var allocated = first.Allocate(EntityKind.Track, donorTrack, DonorSide.Theirs);
        var repeated = second.Allocate(EntityKind.Track, donorTrack, DonorSide.Theirs);

        Assert.Equal(allocated, repeated);
        Assert.NotEqual(donorTrack, allocated);
        Assert.StartsWith("als:", allocated.LocalId, StringComparison.Ordinal);
        Assert.Equal(donorTrack, first.Allocate(EntityKind.Track, donorTrack, DonorSide.Ours));
    }

    [Fact]
    public void AlsIdAllocator_NoteEnvelopeAndEventIdsFollowMappedOwners()
    {
        var allocator = new AlsIdAllocator(MergeGraph());
        var clip = allocator.Allocate(EntityKind.Clip, new EntityId(EntityKind.Clip, "als:2"), DonorSide.Theirs);
        var clipText = clip.LocalId[4..];
        var note = allocator.Allocate(EntityKind.MidiNote, new EntityId(EntityKind.MidiNote, "als:note:2:1"), DonorSide.Theirs);
        Assert.StartsWith($"als:note:{clipText}:", note.LocalId, StringComparison.Ordinal);

        var track = allocator.Allocate(EntityKind.Track, new EntityId(EntityKind.Track, "als:9"), DonorSide.Theirs);
        var envelope = allocator.Allocate(
            EntityKind.AutomationEnvelope,
            new EntityId(EntityKind.AutomationEnvelope, "als:env:als:9:14"),
            DonorSide.Theirs);
        Assert.Equal("als:env:" + track.LocalId + ":14", envelope.LocalId);

        var automationEvent = allocator.Allocate(
            EntityKind.AutomationEvent,
            new EntityId(EntityKind.AutomationEvent, "als:evt:als:9:14:7"),
            DonorSide.Theirs);
        Assert.StartsWith("als:evt:" + track.LocalId + ":14:", automationEvent.LocalId, StringComparison.Ordinal);
    }

    [Fact]
    public void AlsReferenceRemapper_RewritesIdsNotesAndNextId()
    {
        var fixture = new AlsMergeFixture();
        var document = Assert.IsType<AlsDocument>(fixture.Adapter.Codec.Decode(fixture.Base, fixture.FileName));
        var graph = fixture.Adapter.Lift(document, LiftOptions.Default, CancellationToken.None);
        var track = graph.Entity(fixture.TrackA);
        var trackRaw = document.Xml.Text.Substring(track.Locator!.Start, track.Locator.Length);
        var map = new Dictionary<EntityId, EntityId>
        {
            [fixture.TrackA] = new(EntityKind.Track, "als:99"),
            [new EntityId(EntityKind.Device, "als:13")] = new(EntityKind.Device, "als:96"),
            [fixture.PluginDevice] = new(EntityKind.Device, "als:98"),
            [fixture.ClipA] = new(EntityKind.Clip, "als:97"),
            [fixture.NoteA1] = new(EntityKind.MidiNote, "als:note:97:55"),
        };
        var issues = new List<string>();

        var remapped = AlsReferenceRemapper.RemapFragment(trackRaw, map, graph, fixture.TrackA, issues);

        Assert.Empty(issues);
        Assert.Contains("<MidiTrack Id=\"99\"", remapped, StringComparison.Ordinal);
        Assert.Contains("Id=\"96\"", remapped, StringComparison.Ordinal);
        Assert.Contains("Id=\"98\"", remapped, StringComparison.Ordinal);
        Assert.Contains("Id=\"97\"", remapped, StringComparison.Ordinal);
        Assert.Contains("NoteId=\"55\"", remapped, StringComparison.Ordinal);
        Assert.Contains("NextId Value=\"56\"", remapped, StringComparison.Ordinal);
        Assert.Equal("MidiTrack", LosslessXmlParser.Parse(remapped, "check").Root.Name);
    }

    [Fact]
    public void RppGuidDerive_IsDeterministic()
    {
        var donor = new EntityId(EntityKind.Track, "rpp:track:{11111111-1111-1111-1111-111111111111}");
        var first = RppGuid.Derive(EntityKind.Track, donor, DonorSide.Theirs);
        var second = RppGuid.Derive(EntityKind.Track, donor, DonorSide.Theirs);
        var third = RppGuid.Derive(EntityKind.Track, donor, DonorSide.Theirs, 1);

        Assert.Equal(first, second);
        Assert.NotEqual(first, third);
        Assert.True(RppGuid.TryParse(first, out _));
    }

    [Fact]
    public void RppIdAllocator_PreservesFreeIdsAndDerivesCollidingGuids()
    {
        const string existing = "{AAAAAAAA-AAAA-AAAA-AAAA-AAAAAAAAAAAA}";
        const string free = "{BBBBBBBB-BBBB-BBBB-BBBB-BBBBBBBBBBBB}";
        const string clip = "{CCCCCCCC-CCCC-CCCC-CCCC-CCCCCCCCCCCC}";
        var graph = GraphWith(
            new EntityId(EntityKind.Track, "rpp:track:" + existing),
            new EntityId(EntityKind.Clip, "rpp:item:" + clip));
        var allocator = new RppIdAllocator(graph);

        var kept = allocator.Allocate(
            EntityKind.Track,
            new EntityId(EntityKind.Track, "rpp:track:" + free),
            DonorSide.Theirs);
        Assert.Equal("rpp:track:" + free, kept.LocalId);

        var collided = allocator.Allocate(
            EntityKind.Track,
            new EntityId(EntityKind.Track, "rpp:track:" + existing),
            DonorSide.Theirs);
        Assert.StartsWith("rpp:track:", collided.LocalId, StringComparison.Ordinal);
        Assert.NotEqual("rpp:track:" + existing, collided.LocalId);
        Assert.True(RppGuid.TryParse(collided.LocalId["rpp:track:".Length..], out _));

        var remappedClip = allocator.Allocate(
            EntityKind.Clip,
            new EntityId(EntityKind.Clip, "rpp:item:" + clip),
            DonorSide.Theirs);
        Assert.NotEqual("rpp:item:" + clip, remappedClip.LocalId);
        var newClipGuid = remappedClip.LocalId["rpp:item:".Length..];
        var note = allocator.Allocate(
            EntityKind.MidiNote,
            new EntityId(EntityKind.MidiNote, "~n:note:rpp:item:" + clip + ":0:60"),
            DonorSide.Theirs);
        Assert.Equal("~n:note:rpp:item:" + newClipGuid + ":0:60", note.LocalId);
    }

    [Fact]
    public void DawProjectIdAllocator_AllocatesFreshIdOnCollisionAndRemapsNotes()
    {
        var graph = GraphWith(
            new EntityId(EntityKind.Track, "dp:t1"),
            new EntityId(EntityKind.Clip, "dp:clip1"));
        var allocator = new DawProjectIdAllocator(graph);

        var collided = allocator.Allocate(EntityKind.Track, new EntityId(EntityKind.Track, "dp:t1"), DonorSide.Theirs);
        var free = allocator.Allocate(EntityKind.Track, new EntityId(EntityKind.Track, "dp:t9"), DonorSide.Theirs);
        var clip = allocator.Allocate(EntityKind.Clip, new EntityId(EntityKind.Clip, "dp:clip1"), DonorSide.Theirs);
        Assert.NotEqual("dp:t1", collided.LocalId);
        Assert.StartsWith("dp:id", collided.LocalId, StringComparison.Ordinal);
        Assert.Equal("dp:t9", free.LocalId);
        Assert.NotEqual("dp:clip1", clip.LocalId);

        var hash = ContentHash.OfString("0|60|0|1|0.787402").ShortHex;
        var note = allocator.Allocate(
            EntityKind.MidiNote,
            new EntityId(EntityKind.MidiNote, "~n:note:dp:clip1:" + hash),
            DonorSide.Theirs);
        Assert.Equal("~n:note:" + clip.LocalId + ":" + hash, note.LocalId);
    }

    [Fact]
    public void DawProjectReferenceRemapper_RemapsIdsAndReferences()
    {
        var fixture = new DawProjectMergeFixture();
        var document = Assert.IsType<ZipProjectDocument>(fixture.Adapter.Codec.Decode(fixture.Base, fixture.FileName));
        var projectXml = document.TryGetEntry(ZipProjectDocument.ProjectXmlEntryName)!.Xml!;
        var graph = fixture.Adapter.Lift(document, LiftOptions.Default, CancellationToken.None);
        var track = graph.Entity(fixture.TrackA);
        var trackRaw = projectXml.Text.Substring(track.Locator!.Start, track.Locator.Length);
        var lane = TryFindElement(
                projectXml.Root,
                element => element.Name == "Lanes"
                    && string.Equals(element.GetAttribute("track"), "t1", StringComparison.Ordinal))
            ?? throw new InvalidOperationException("Lanes element not found.");
        var laneRaw = projectXml.Text.Substring(lane.Start, lane.Length);
        var clip = graph.Entity(fixture.ClipA);
        var clipRaw = projectXml.Text.Substring(clip.Locator!.Start, clip.Locator.Length);

        var trackMap = new Dictionary<EntityId, EntityId>
        {
            [fixture.TrackA] = new(EntityKind.Track, "dp:id9"),
            [new EntityId(EntityKind.Device, "dp:d1")] = new(EntityKind.Device, "dp:id8"),
            [new EntityId(EntityKind.DeviceParameter, "dp:p1")] = new(EntityKind.DeviceParameter, "dp:id7"),
        };
        var remappedTrack = DawProjectReferenceRemapper.RemapFragment(trackRaw, trackMap, graph, fixture.TrackA);
        Assert.Contains("id=\"id9\"", remappedTrack, StringComparison.Ordinal);
        Assert.Contains("id=\"id8\"", remappedTrack, StringComparison.Ordinal);
        Assert.Contains("id=\"id7\"", remappedTrack, StringComparison.Ordinal);

        var laneMap = new Dictionary<EntityId, EntityId>
        {
            [fixture.TrackA] = new(EntityKind.Track, "dp:id9"),
        };
        var remappedLane = DawProjectReferenceRemapper.RemapFragment(laneRaw, laneMap, graph, fixture.TrackA);
        Assert.Contains("track=\"id9\"", remappedLane, StringComparison.Ordinal);

        var clipMap = new Dictionary<EntityId, EntityId>
        {
            [fixture.ClipA] = new(EntityKind.Clip, "dp:id7"),
        };
        var remappedClip = DawProjectReferenceRemapper.RemapFragment(clipRaw, clipMap, graph, fixture.ClipA);
        Assert.Contains("id=\"id7\"", remappedClip, StringComparison.Ordinal);
    }

    private static XmlElementNode? TryFindElement(XmlElementNode node, Func<XmlElementNode, bool> predicate)
    {
        if (predicate(node))
        {
            return node;
        }

        foreach (var child in node.ChildElements)
        {
            var found = TryFindElement(child, predicate);
            if (found is not null)
            {
                return found;
            }
        }

        return null;
    }
}