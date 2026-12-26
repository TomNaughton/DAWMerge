using System.Text;
using ConflictResolutionEngine.Core.Abstractions;
using ConflictResolutionEngine.Core.Diff;
using ConflictResolutionEngine.Core.Model;
using ConflictResolutionEngine.Formats.Reaper;
using ConflictResolutionEngine.Native.Text;
using ConflictResolutionEngine.Tests.Fixtures;

namespace ConflictResolutionEngine.Tests.Formats;

/// <summary>Conformance fixture for the REAPER RPP adapter.</summary>
public sealed class RppAdapterTestFixture : IAdapterTestFixture
{
    private const string Seed = "conformance";

    public string Name => "reaper.rpp";

    public IProjectAdapter Adapter { get; } = new ReaperRppAdapter();

    public bool SupportsPreview => true;

    public bool SupportsMidiNotes => true;

    public bool SupportsPluginState => true;

    public bool SupportsNativeReorder => true;

    public string NotePitchField => "note.pitch";

    public string NoteVelocityField => "note.velocity";

    public EntityId OpaqueEditedEntityId => TrackId("drums");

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
        return CreateBaseBuilder().Clone().WithNoise("0", ptSelected: 0).BuildBytes();
    }

    public byte[] BuildOpaqueEdited()
    {
        var text = ReplaceFirst(CreateBaseText(), "BEAT 0\n", "BEAT 0\n    CUSTOMDATA 42\n");
        return Encoding.UTF8.GetBytes(text);
    }

    public FieldEditScenario BuildFieldEdit()
    {
        var text = ReplaceFirst(CreateBaseText(), "NAME \"Drums\"", "NAME \"Drums Edited\"");
        return new FieldEditScenario(Encoding.UTF8.GetBytes(text), TrackId("drums"), "name");
    }

    public StructuralScenario BuildAddTrack()
    {
        var addedBuilder = RppFixtureBuilder.Create(Seed);
        addedBuilder.WithTrack("Synth", GuidFor("conformance-added"));
        var addedText = addedBuilder.BuildText();
        var blockStart = addedText.IndexOf("  <TRACK ", StringComparison.Ordinal);
        var blockEnd = addedText.IndexOf("\n  >\n", blockStart, StringComparison.Ordinal) + "\n  >\n".Length;
        var block = addedText[blockStart..blockEnd];

        var baseText = CreateBaseText();
        var insertAt = baseText.LastIndexOf(">\n", StringComparison.Ordinal);
        var edited = baseText[..insertAt] + block + baseText[insertAt..];
        return new StructuralScenario(
            Encoding.UTF8.GetBytes(edited),
            TrackId("conformance-added"),
            EntityChangeType.Added);
    }

    public StructuralScenario BuildRemoveTrack()
    {
        var text = RemoveTrackBlock(CreateBaseText(), "bass");
        return new StructuralScenario(Encoding.UTF8.GetBytes(text), TrackId("bass"), EntityChangeType.Removed);
    }

    public StructuralScenario BuildReorderTracks()
    {
        var baseText = CreateBaseText();
        var bassBlock = ExtractTrackBlock(baseText, "bass");
        var without = RemoveTrackBlock(baseText, "bass");
        var drumsHeader = "  <TRACK " + GuidFor("drums");
        var insertAt = without.IndexOf(drumsHeader, StringComparison.Ordinal);
        var reordered = without.Insert(insertAt, bassBlock);
        return new StructuralScenario(Encoding.UTF8.GetBytes(reordered), TrackId("bass"), EntityChangeType.Reordered);
    }

    public NoteScenario BuildAddNote()
    {
        var text = ReplaceFirst(
            CreateBaseText(),
            "E 960 80 40 00\n",
            "E 960 80 40 00\n        E 0 90 43 5a\n        E 480 80 43 00\n");
        return new NoteScenario(Encoding.UTF8.GetBytes(text), ItemId("item-midi"), 67, 90.0, NoteVelocityField);
    }

    public NoteScenario BuildChangeVelocity()
    {
        var text = ReplaceFirst(CreateBaseText(), "E 0 90 3c 64", "E 0 90 3c 65");
        return new NoteScenario(Encoding.UTF8.GetBytes(text), ItemId("item-midi"), 60, 101.0, NoteVelocityField);
    }

    public NoteScenario BuildMovePitch()
    {
        var text = ReplaceFirst(CreateBaseText(), "E 0 90 3c 64", "E 0 90 3d 64");
        text = ReplaceFirst(text, "E 0 80 3c 00", "E 0 80 3d 00");
        return new NoteScenario(Encoding.UTF8.GetBytes(text), ItemId("item-midi"), 61, 100.0, NotePitchField);
    }

    public PluginStateScenario? BuildPluginStateEdit()
    {
        var codec = new RppCodec();
        var document = Assert.IsType<LosslessChunkDocument>(codec.Decode(BuildBase(), "project.rpp"));
        var chunk = FindFirstChunk(document, "VST");
        var blob = RppPluginChunkCodec.ExtractBlob(chunk);
        var changed = blob.Bytes.ToArray();
        changed[0] ^= 0xFF;
        var patched = document.Apply([RppPluginChunkCodec.RewriteBlob(chunk, changed)]);
        return new PluginStateScenario(codec.Encode(patched), DeviceId("fx-vst"), "base64");
    }

    public IReadOnlyList<string> FindLocatorFailures(ProjectGraph graph, NativeDocument document)
    {
        var failures = new List<string>();
        if (document is not LosslessChunkDocument chunkDocument)
        {
            failures.Add($"Expected a chunk document, got '{document.GetType().Name}'.");
            return failures;
        }

        foreach (var entity in graph.Entities.Values)
        {
            if (entity.Locator is null)
            {
                failures.Add($"Entity '{entity.Id}' has no locator.");
                continue;
            }

            if (!string.Equals(entity.Locator.StreamId, RppCodec.StreamId, StringComparison.Ordinal))
            {
                failures.Add($"Entity '{entity.Id}' locator stream id is '{entity.Locator.StreamId}'.");
            }

            if (chunkDocument.FindByPath(entity.Locator.NodePath) is null)
            {
                failures.Add($"Entity '{entity.Id}' locator '{entity.Locator.NodePath}' did not resolve.");
                continue;
            }

            foreach (var pair in entity.Fields)
            {
                if (RppSchema.IsDerivedField(entity.Kind, pair.Key) || RppSchema.IsMidiNoteField(entity.Kind, pair.Key))
                {
                    continue;
                }

                if (!RppSchema.TryResolveFieldSpan(
                        chunkDocument,
                        entity.Locator,
                        entity.Kind,
                        pair.Key,
                        out var span,
                        out var error)
                    || span.Length <= 0)
                {
                    failures.Add($"Span for '{pair.Key}' on '{entity.Id}' did not resolve: {error}.");
                }
            }
        }

        return failures;
    }

    private static RppFixtureBuilder CreateBaseBuilder()
    {
        return RppFixtureBuilder.CreateRich(Seed);
    }

    private static string CreateBaseText()
    {
        return CreateBaseBuilder().BuildText();
    }

    private static string GuidFor(string label)
    {
        return RppFixtureBuilder.GuidFor(Seed, label);
    }

    private static EntityId TrackId(string label)
    {
        return new EntityId(EntityKind.Track, "rpp:track:" + GuidFor(label));
    }

    private static EntityId DeviceId(string label)
    {
        return new EntityId(EntityKind.Device, "rpp:fx:" + GuidFor(label));
    }

    private static EntityId ItemId(string label)
    {
        return new EntityId(EntityKind.Clip, "rpp:item:" + GuidFor(label));
    }

    private static string ReplaceFirst(string text, string oldValue, string newValue)
    {
        var index = text.IndexOf(oldValue, StringComparison.Ordinal);
        Assert.True(index >= 0, $"Text '{oldValue}' was not found.");
        return text[..index] + newValue + text[(index + oldValue.Length)..];
    }

    private static string ExtractTrackBlock(string text, string label)
    {
        var header = "  <TRACK " + GuidFor(label);
        var start = text.IndexOf(header, StringComparison.Ordinal);
        Assert.True(start >= 0, $"Track block for '{label}' was not found.");
        var end = text.IndexOf("\n  >\n", start, StringComparison.Ordinal) + "\n  >\n".Length;
        return text[start..end];
    }

    private static string RemoveTrackBlock(string text, string label)
    {
        var header = "  <TRACK " + GuidFor(label);
        var start = text.IndexOf(header, StringComparison.Ordinal);
        Assert.True(start >= 0, $"Track block for '{label}' was not found.");
        var end = text.IndexOf("\n  >\n", start, StringComparison.Ordinal) + "\n  >\n".Length;
        return text.Remove(start, end - start);
    }

    private static RppChunkNode FindFirstChunk(LosslessChunkDocument document, string token)
    {
        foreach (var node in document.Nodes)
        {
            var found = FindChunk(node, token);
            if (found is not null)
            {
                return found;
            }
        }

        throw new InvalidOperationException($"Chunk '<{token}>' was not found.");
    }

    private static RppChunkNode? FindChunk(RppNode node, string token)
    {
        if (node is not RppChunkNode chunk)
        {
            return null;
        }

        if (string.Equals(chunk.Token, token, StringComparison.Ordinal))
        {
            return chunk;
        }

        foreach (var child in chunk.ChildChunks)
        {
            var found = FindChunk(child, token);
            if (found is not null)
            {
                return found;
            }
        }

        return null;
    }
}
