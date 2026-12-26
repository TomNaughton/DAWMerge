using System.Xml.Linq;
using ConflictResolutionEngine.Core.Abstractions;
using ConflictResolutionEngine.Core.Diff;
using ConflictResolutionEngine.Core.Model;
using ConflictResolutionEngine.Formats.DawProject;
using ConflictResolutionEngine.Native.Text;
using ConflictResolutionEngine.Tests.Fixtures;

namespace ConflictResolutionEngine.Tests.Formats;

/// <summary>Conformance fixture for the DAWproject adapter.</summary>
public sealed class DawProjectAdapterTestFixture : IAdapterTestFixture
{
    private static readonly EntityId DrumsTrackId = new(EntityKind.Track, "dp:t1");
    private static readonly EntityId BassTrackId = new(EntityKind.Track, "dp:t2");
    private static readonly EntityId MidiClipId = new(EntityKind.Clip, "dp:clip1");
    private static readonly EntityId PluginDeviceId = new(EntityKind.Device, "dp:d2");

    public string Name => "dawproject";

    public IProjectAdapter Adapter { get; } = new DawProjectAdapter();

    public bool SupportsPreview => true;

    public bool SupportsMidiNotes => true;

    public bool SupportsPluginState => true;

    public bool SupportsNativeReorder => true;

    public string NotePitchField => "note.key";

    public string NoteVelocityField => "note.vel";

    public EntityId OpaqueEditedEntityId => DrumsTrackId;

    public byte[] BuildBase()
    {
        return CreateBaseBuilder().BuildBytes();
    }

    public byte[] BuildOurs()
    {
        return BuildFieldEdit().EditedBytes;
    }

    public byte[] BuildTheirs()
    {
        return BuildAddTrack().EditedBytes;
    }

    public byte[] BuildNoiseEdited()
    {
        var builder = CreateBaseBuilder().Clone();
        foreach (var element in builder.Root.DescendantsAndSelf())
        {
            foreach (var name in DawProjectNoiseFields.AttributeNames)
            {
                if (element.Attribute(name) is null)
                {
                    element.SetAttributeValue(name, "noise");
                }
            }
        }

        builder.Root.Add(new XElement("LomId", new XAttribute("value", "noise")));
        return builder.BuildBytes();
    }

    public byte[] BuildOpaqueEdited()
    {
        var builder = CreateBaseBuilder().Clone();
        FindTrack(builder.Root, "t1").Add(new XElement("TrackDelay", new XAttribute("value", "99")));
        return builder.BuildBytes();
    }

    public FieldEditScenario BuildFieldEdit()
    {
        var builder = CreateBaseBuilder().Clone();
        FindTrack(builder.Root, "t1").SetAttributeValue("name", "Drums Edited");
        return new FieldEditScenario(builder.BuildBytes(), DrumsTrackId, "name");
    }

    public StructuralScenario BuildAddTrack()
    {
        var builder = CreateBaseBuilder().Clone();
        builder.Root.Element("Structure")!.Add(new XElement(
            "Track",
            new XAttribute("id", "t3"),
            new XAttribute("name", "Synth"),
            new XAttribute("contentType", "notes"),
            new XAttribute("loaded", "true"),
            new XElement("Channel", new XAttribute("id", "c3"), new XAttribute("role", "regular"))));
        return new StructuralScenario(builder.BuildBytes(), new EntityId(EntityKind.Track, "dp:t3"), EntityChangeType.Added);
    }

    public StructuralScenario BuildRemoveTrack()
    {
        var builder = CreateBaseBuilder().Clone();
        FindTrack(builder.Root, "t2").Remove();
        return new StructuralScenario(builder.BuildBytes(), BassTrackId, EntityChangeType.Removed);
    }

    public StructuralScenario BuildReorderTracks()
    {
        var builder = CreateBaseBuilder().Clone();
        var drums = FindTrack(builder.Root, "t1");
        var bass = FindTrack(builder.Root, "t2");
        bass.Remove();
        drums.AddBeforeSelf(bass);
        return new StructuralScenario(builder.BuildBytes(), BassTrackId, EntityChangeType.Reordered);
    }

    public NoteScenario BuildAddNote()
    {
        var builder = CreateBaseBuilder().Clone();
        var clip = FindClip(builder.Root, "clip1");
        clip.Element("Notes")!.Add(new XElement(
            "Note",
            new XAttribute("time", "3"),
            new XAttribute("duration", "0.5"),
            new XAttribute("channel", "0"),
            new XAttribute("key", "67"),
            new XAttribute("vel", "0.8"),
            new XAttribute("rel", "0.5")));
        return new NoteScenario(builder.BuildBytes(), MidiClipId, 67, 0.8, NoteVelocityField);
    }

    public NoteScenario BuildChangeVelocity()
    {
        var builder = CreateBaseBuilder().Clone();
        FindNote(builder.Root, "clip1", "60", "0").SetAttributeValue("vel", "0.9");
        return new NoteScenario(builder.BuildBytes(), MidiClipId, 60, 0.9, NoteVelocityField);
    }

    public NoteScenario BuildMovePitch()
    {
        var builder = CreateBaseBuilder().Clone();
        FindNote(builder.Root, "clip1", "60", "0").SetAttributeValue("key", "61");
        return new NoteScenario(builder.BuildBytes(), MidiClipId, 61, 0.787402, NotePitchField);
    }

    public PluginStateScenario? BuildPluginStateEdit()
    {
        var builder = CreateBaseBuilder().Clone();
        builder.WithEntry(
            "plugins/p1.vstpreset",
            DawProjectFixtureBuilder.BuildVstPresetBytes(DawProjectFixtureBuilder.CreateStateBytes("p1-changed")));
        return new PluginStateScenario(builder.BuildBytes(), PluginDeviceId, "binary");
    }

    public IReadOnlyList<string> FindLocatorFailures(ProjectGraph graph, NativeDocument document)
    {
        var failures = new List<string>();
        if (document is not ZipProjectDocument zip)
        {
            failures.Add($"Expected a ZIP project document, got '{document.GetType().Name}'.");
            return failures;
        }

        var xmlEntry = zip.TryGetEntry(ZipProjectDocument.ProjectXmlEntryName);
        if (xmlEntry?.Xml is null)
        {
            failures.Add("project.xml entry is missing or not XML.");
            return failures;
        }

        foreach (var entity in graph.Entities.Values)
        {
            if (entity.Locator is null)
            {
                failures.Add($"Entity '{entity.Id}' has no locator.");
                continue;
            }

            if (!string.Equals(entity.Locator.StreamId, ZipProjectDocument.ProjectXmlStreamId, StringComparison.Ordinal))
            {
                failures.Add($"Entity '{entity.Id}' locator stream id is '{entity.Locator.StreamId}'.");
            }

            if (xmlEntry.Xml.TryFindByIndexPath(entity.Locator.NodePath) is null)
            {
                failures.Add($"Entity '{entity.Id}' locator '{entity.Locator.NodePath}' did not resolve.");
                continue;
            }

            foreach (var pair in entity.Fields)
            {
                if (!DawProjectSchema.TryResolveField(zip, entity, pair.Key, out var value, out var error) || value is null)
                {
                    failures.Add($"Locator for '{pair.Key}' on '{entity.Id}' did not resolve: {error}.");
                    continue;
                }

                if (!string.Equals(
                        FieldValueDisplay.Format(value),
                        FieldValueDisplay.Format(pair.Value),
                        StringComparison.Ordinal))
                {
                    failures.Add($"Locator value mismatch for '{pair.Key}' on '{entity.Id}'.");
                }
            }
        }

        return failures;
    }

    private static DawProjectFixtureBuilder CreateBaseBuilder()
    {
        return DawProjectFixtureBuilder.CreateRich();
    }

    private static XElement FindTrack(XElement root, string id)
    {
        return root.Descendants("Track")
            .First(element => string.Equals(element.Attribute("id")?.Value, id, StringComparison.Ordinal));
    }

    private static XElement FindClip(XElement root, string id)
    {
        return root.Descendants("Clip")
            .First(element => string.Equals(element.Attribute("id")?.Value, id, StringComparison.Ordinal));
    }

    private static XElement FindNote(XElement root, string clipId, string key, string time)
    {
        return FindClip(root, clipId).Element("Notes")!.Elements("Note")
            .First(element => string.Equals(element.Attribute("key")?.Value, key, StringComparison.Ordinal)
                && string.Equals(element.Attribute("time")?.Value, time, StringComparison.Ordinal));
    }
}
