using ConflictResolutionEngine.Core.Abstractions;
using ConflictResolutionEngine.Core.Model;
using ConflictResolutionEngine.Formats.Ableton;
using ConflictResolutionEngine.Formats.DawProject;
using ConflictResolutionEngine.Native.Text;
using ConflictResolutionEngine.Tests.Core;

namespace ConflictResolutionEngine.Tests.Merge;

/// <summary>Native-level assertions that donor subtrees are imported with remapped ids.</summary>
public sealed class PatcherDonorImportTests
{
    [Fact]
    public void Als_AddedTrack_GetsFreshIntegerIdAndNoCollision()
    {
        var fixture = new AlsMergeFixture();
        var ours = fixture.EditTrackName(fixture.Base, fixture.TrackC, "Keys Ours");
        var theirs = fixture.AddTrack(fixture.Base, fixture.AddedTrackToken, "Synth");

        var result = MergeHarness.Run(fixture, ours, theirs);

        Assert.True(result.IsClean, result.ErrorMessage);
        Assert.True(result.SelfCheckPassed);
        var merged = fixture.Lift(result.MergedBytes);
        var addedId = FindTrackId(merged, "Synth");
        Assert.NotNull(addedId);
        Assert.NotEqual("als:" + fixture.AddedTrackToken, addedId!.Value.LocalId);
        Assert.DoesNotContain(new EntityId(EntityKind.Track, "als:" + fixture.AddedTrackToken), merged.Entities.Keys);
        var addedIds = merged.Entities.Keys.Where(id => id.Kind == EntityKind.Track).Select(static id => id.LocalId).ToList();
        Assert.Equal(4, addedIds.Count);
        Assert.Equal(4, addedIds.Distinct(StringComparer.Ordinal).Count());
    }

    [Fact]
    public void Als_AddedNote_NoteIdAndGeneratorAreHygienic()
    {
        var fixture = new AlsMergeFixture();
        var ours = fixture.EditTrackName(fixture.Base, fixture.TrackC, "Keys Ours");
        var theirs = fixture.AddTrailingNote(fixture.Base);

        var result = MergeHarness.Run(fixture, ours, theirs);

        Assert.True(result.IsClean, result.ErrorMessage);
        var merged = fixture.Lift(result.MergedBytes);
        var notes = MergeHarness.NoteIds(merged, fixture.ClipA);
        var added = notes.Single(id => MergeHarness.NumberField(merged, id, fixture.NotePitchField) == fixture.AddedNotePitch);
        var noteId = added.LocalId[(added.LocalId.LastIndexOf(':') + 1)..];
        Assert.DoesNotContain(notes, id => id != added && id.LocalId.EndsWith(":" + noteId, StringComparison.Ordinal));

        var document = Assert.IsType<AlsDocument>(fixture.Adapter.Codec.Decode(result.MergedBytes, fixture.FileName));
        var clip = FindElement(
            document.Xml.Root,
            element => element.Name == "MidiClip"
                && string.Equals(element.GetAttribute("Id"), "2", StringComparison.Ordinal))
            ?? throw new InvalidOperationException("MidiClip 2 not found.");
        var nextId = FindElement(clip, element => element.Name == "NextId")
            ?? throw new InvalidOperationException("NextId not found.");
        var next = int.Parse(nextId.GetAttribute("Value") ?? "0", System.Globalization.CultureInfo.InvariantCulture);
        Assert.True(next > int.Parse(noteId, System.Globalization.CultureInfo.InvariantCulture));
        Assert.Contains("NoteId=\"" + noteId + "\"", document.Xml.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void Rpp_AddedTrack_KeepsFreeDonorGuid()
    {
        var fixture = new RppMergeFixture();
        var ours = fixture.EditTrackName(fixture.Base, fixture.TrackC, "Keys Ours");
        var theirs = fixture.AddTrack(fixture.Base, fixture.AddedTrackToken, "Synth");

        var free = MergeHarness.Run(fixture, ours, theirs);
        Assert.True(free.IsClean, free.ErrorMessage);
        Assert.True(free.SelfCheckPassed);
        var merged = fixture.Lift(free.MergedBytes);
        var preserved = FindTrackId(merged, "Synth");
        Assert.NotNull(preserved);
        Assert.Equal("rpp:track:" + fixture.AddedTrackToken, preserved!.Value.LocalId);
        var trackIds = merged.Entities.Keys
            .Where(id => id.Kind == EntityKind.Track)
            .Select(static id => id.LocalId)
            .ToList();
        Assert.Equal(5, trackIds.Count);
        Assert.Equal(5, trackIds.Distinct(StringComparer.Ordinal).Count());
        Assert.Equal("Keys Ours", MergeHarness.TextField(merged, fixture.TrackC, "name"));
    }

    [Fact]
    public void DawProject_AddedTrackWithPluginState_CopiesArchiveEntryAndHashesBlob()
    {
        var fixture = new DawProjectMergeFixture();
        var stateBytes = new byte[] { 0x10, 0x20, 0x30, 0x40, 0x50, 0x60 };
        const string statePath = "plugins/imported.state";
        var ours = fixture.EditTrackName(fixture.Base, fixture.TrackC, "Keys Ours");
        var theirs = fixture.AddTrackWithPluginState(fixture.Base, fixture.AddedTrackToken, "Synth Plugin", statePath, stateBytes);

        var result = MergeHarness.Run(fixture, ours, theirs);

        Assert.True(result.IsClean, result.ErrorMessage);
        Assert.True(result.SelfCheckPassed);
        var merged = fixture.Lift(result.MergedBytes);
        var addedTrack = FindTrackId(merged, "Synth Plugin");
        Assert.Equal("dp:" + fixture.AddedTrackToken, addedTrack!.Value.LocalId);
        var device = merged.Entity(addedTrack.Value).Children
            .Select(id => merged.Entity(id))
            .Single(entity => entity.Kind == EntityKind.Device);
        var blob = MergeHarness.BlobField(merged, device.Id, "plugin.state");
        Assert.Equal(ContentHash.Of(stateBytes), blob.Hash);
        Assert.Equal(stateBytes.Length, blob.Length);

        var binaries = fixture.BinaryEntries(result.MergedBytes);
        Assert.True(binaries.TryGetValue(statePath, out var stored));
        Assert.Equal(stateBytes, stored);
    }

    private static EntityId? FindTrackId(ProjectGraph graph, string name)
    {
        foreach (var entity in graph.Entities.Values)
        {
            if (entity.Kind == EntityKind.Track
                && string.Equals(MergeHarness.TextField(graph, entity.Id, "name"), name, StringComparison.Ordinal))
            {
                return entity.Id;
            }
        }

        return null;
    }

    private static XmlElementNode? FindElement(XmlElementNode node, Func<XmlElementNode, bool> predicate)
    {
        if (predicate(node))
        {
            return node;
        }

        foreach (var child in node.ChildElements)
        {
            var found = FindElement(child, predicate);
            if (found is not null)
            {
                return found;
            }
        }

        return null;
    }
}