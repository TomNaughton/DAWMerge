using ConflictResolutionEngine.Core.Abstractions;
using ConflictResolutionEngine.Core.Diff;
using ConflictResolutionEngine.Core.Model;

namespace ConflictResolutionEngine.Tests.Formats;

/// <summary>
/// Shared conformance suite run against every format adapter (ALS, RPP, DAWproject). The suite is
/// format-agnostic: each <see cref="IAdapterTestFixture"/> supplies native scenario bytes and
/// explicit capability flags. Capability gaps are asserted, never skipped silently.
/// </summary>
public abstract class FormatAdapterConformanceTests
{
    protected abstract IAdapterTestFixture CreateFixture();

    private static string FileName(IAdapterTestFixture fixture)
    {
        return "project" + fixture.Adapter.Codec.Extensions[0];
    }

    private static (ProjectGraph Graph, NativeDocument Document) Lift(IAdapterTestFixture fixture, byte[] bytes)
    {
        var document = fixture.Adapter.Codec.Decode(bytes, FileName(fixture));
        var graph = fixture.Adapter.Lift(document, LiftOptions.Default, CancellationToken.None);
        return (graph, document);
    }

    private static ProjectGraph LiftGraph(IAdapterTestFixture fixture, byte[] bytes)
    {
        return Lift(fixture, bytes).Graph;
    }

    [Fact]
    public void DecodeEncode_NoOp_IsByteIdentical()
    {
        var fixture = CreateFixture();
        var bytes = fixture.BuildBase();

        Assert.True(fixture.Adapter.Codec.CanHandle(bytes, FileName(fixture)));

        var document = fixture.Adapter.Codec.Decode(bytes, FileName(fixture));

        Assert.Equal(bytes, fixture.Adapter.Codec.Encode(document));
        Assert.Equal(bytes, fixture.Adapter.Codec.Encode(document.Apply([])));
    }

    [Fact]
    public void Lift_AllEntitiesReachable_UniqueIds_ParentSymmetry()
    {
        var fixture = CreateFixture();
        var (graph, _) = Lift(fixture, fixture.BuildBase());

        Assert.NotEmpty(graph.Entities);
        Assert.Equal(graph.Entities.Count, graph.Paths.Count);
        Assert.True(graph.Entities.ContainsKey(graph.RootId));
        Assert.Equal(graph.Entities.Count, graph.Entities.Keys.Distinct().Count());

        foreach (var entity in graph.Entities.Values)
        {
            Assert.NotEqual(default, entity.NativeDigest);
            Assert.NotNull(entity.Locator);

            if (entity.Parent is { } parentId)
            {
                var parent = graph.Entity(parentId);
                Assert.Contains(entity.Id, parent.Children);
            }

            foreach (var childId in entity.Children)
            {
                Assert.Equal(entity.Id, graph.Entity(childId).Parent);
            }
        }
    }

    [Fact]
    public void Lift_EveryFieldLocatorResolves()
    {
        var fixture = CreateFixture();
        var (graph, document) = Lift(fixture, fixture.BuildBase());

        var failures = fixture.FindLocatorFailures(graph, document);

        Assert.True(failures.Count == 0, fixture.Name + " locator failures:\n" + string.Join("\n", failures));
    }

    [Fact]
    public void NoiseEdit_DoesNotChangeGraphOrDigest()
    {
        var fixture = CreateFixture();
        var (baseGraph, _) = Lift(fixture, fixture.BuildBase());
        var (noiseGraph, _) = Lift(fixture, fixture.BuildNoiseEdited());

        Assert.Equal(baseGraph.Entities.Count, noiseGraph.Entities.Count);
        foreach (var entity in baseGraph.Entities.Values)
        {
            var other = noiseGraph.Entity(entity.Id);
            Assert.Equal(entity.NativeDigest, other.NativeDigest);
            Assert.Equal(entity.IsOpaque, other.IsOpaque);
            Assert.Equal(entity.Children, other.Children);
            AssertFieldsEqual(entity, other);
        }
    }

    [Fact]
    public void FieldEdit_ProducesExactlyOneFieldDiff()
    {
        var fixture = CreateFixture();
        var before = LiftGraph(fixture, fixture.BuildBase());
        var scenario = fixture.BuildFieldEdit();
        var after = LiftGraph(fixture, scenario.EditedBytes);

        var diff = SemanticDiffer.Diff(before, after);
        var fieldChanges = diff.Changes
            .SelectMany(change => change.Fields.Select(field => (Change: change, Field: field)))
            .ToList();

        Assert.Single(fieldChanges);
        var entry = fieldChanges[0];
        Assert.Equal(scenario.EntityId, entry.Change.EntityId);
        Assert.Equal(scenario.FieldName, entry.Field.FieldName);
        Assert.Equal(EntityChangeType.Modified, entry.Change.ChangeType);
        Assert.NotEqual(entry.Field.BeforeDisplay, entry.Field.AfterDisplay);
    }

    [Fact]
    public void AddRemoveReorderTracks_ReflectedInDiff()
    {
        var fixture = CreateFixture();
        var baseGraph = LiftGraph(fixture, fixture.BuildBase());

        AssertStructuralChange(fixture, baseGraph, fixture.BuildAddTrack());
        AssertStructuralChange(fixture, baseGraph, fixture.BuildRemoveTrack());

        var reorder = fixture.BuildReorderTracks();
        if (fixture.SupportsNativeReorder)
        {
            AssertStructuralChange(fixture, baseGraph, reorder);
        }
        else
        {
            Assert.Equal(fixture.BuildBase(), reorder.EditedBytes);
        }
    }

    [Fact]
    public void AddNote_ChangeVelocity_MovePitch_ReflectedInDiff()
    {
        var fixture = CreateFixture();
        var baseGraph = LiftGraph(fixture, fixture.BuildBase());

        if (!fixture.SupportsMidiNotes)
        {
            var addUnsupported = fixture.BuildAddNote();
            Assert.Equal(fixture.BuildBase(), addUnsupported.EditedBytes);
            return;
        }

        var addScenario = fixture.BuildAddNote();
        var addGraph = LiftGraph(fixture, addScenario.EditedBytes);
        var addDiff = SemanticDiffer.Diff(baseGraph, addGraph);
        var added = Assert.Single(addDiff.Changes, change =>
            change.Kind == EntityKind.MidiNote && change.ChangeType == EntityChangeType.Added);
        var addedNote = addGraph.Entity(added.EntityId);
        Assert.Equal(addScenario.ExpectedPitch, NotePitch(fixture, addedNote));
        Assert.Equal(addScenario.ExpectedVelocity, NoteVelocity(fixture, addedNote), 6);

        var velocityScenario = fixture.BuildChangeVelocity();
        Assert.Equal(fixture.NoteVelocityField, velocityScenario.ChangedFieldName);
        AssertNoteEditReflected(fixture, baseGraph, velocityScenario);

        var pitchScenario = fixture.BuildMovePitch();
        Assert.Equal(fixture.NotePitchField, pitchScenario.ChangedFieldName);
        AssertNoteEditReflected(fixture, baseGraph, pitchScenario);
    }

    [Fact]
    public void PluginStateEdit_ProducesBlobChangeWithEncodingAndIdentity()
    {
        var fixture = CreateFixture();
        var scenario = fixture.BuildPluginStateEdit();
        if (!fixture.SupportsPluginState)
        {
            Assert.Null(scenario);
            return;
        }

        Assert.NotNull(scenario);
        var before = LiftGraph(fixture, fixture.BuildBase());
        var after = LiftGraph(fixture, scenario!.EditedBytes);
        var beforeDevice = before.Entity(scenario.DeviceId);
        var afterDevice = after.Entity(scenario.DeviceId);
        Assert.False(beforeDevice.IsOpaque);
        Assert.False(afterDevice.IsOpaque);

        var beforeBlob = Assert.IsType<BlobFieldValue>(beforeDevice.Fields["plugin.state"]);
        var afterBlob = Assert.IsType<BlobFieldValue>(afterDevice.Fields["plugin.state"]);
        Assert.Equal(scenario.ExpectedEncoding, beforeBlob.NativeEncoding);
        Assert.Equal(scenario.ExpectedEncoding, afterBlob.NativeEncoding);
        Assert.NotEqual(beforeBlob.Hash, afterBlob.Hash);

        var diff = SemanticDiffer.Diff(before, after);
        var change = Assert.Single(diff.Changes, item => item.EntityId == scenario.DeviceId);
        var field = Assert.Single(change.Fields, item => item.FieldName == "plugin.state");
        Assert.NotNull(field.PluginState);
        Assert.Equal(scenario.ExpectedEncoding, field.PluginState!.NativeEncoding);
        Assert.NotEqual(field.PluginState.BeforeHash, field.PluginState.AfterHash);
    }

    [Fact]
    public void OpaqueRegionEdit_ChangesDigest_WithoutSemanticDiff()
    {
        var fixture = CreateFixture();
        var baseGraph = LiftGraph(fixture, fixture.BuildBase());
        var opaqueGraph = LiftGraph(fixture, fixture.BuildOpaqueEdited());

        Assert.Equal(baseGraph.Entities.Count, opaqueGraph.Entities.Count);
        Assert.True(baseGraph.Entities.ContainsKey(fixture.OpaqueEditedEntityId));

        var diff = SemanticDiffer.Diff(baseGraph, opaqueGraph);
        Assert.Empty(diff.Changes);

        var changedDigests = 0;
        foreach (var entity in baseGraph.Entities.Values)
        {
            var other = opaqueGraph.Entity(entity.Id);
            AssertFieldsEqual(entity, other);
            if (entity.Id == fixture.OpaqueEditedEntityId)
            {
                Assert.NotEqual(entity.NativeDigest, other.NativeDigest);
                changedDigests++;
            }
            else
            {
                Assert.Equal(entity.NativeDigest, other.NativeDigest);
            }
        }

        Assert.Equal(1, changedDigests);
    }

    [Fact]
    public void TimelineProjection_MatchesSpec_OrReportsUnsupported()
    {
        var fixture = CreateFixture();
        var graph = LiftGraph(fixture, fixture.BuildBase());

        var timeline = fixture.Adapter.ProjectTimeline(graph, CancellationToken.None);

        Assert.NotNull(timeline);
        if (!fixture.SupportsPreview)
        {
            Assert.False(timeline!.IsPreviewSupported);
            Assert.False(string.IsNullOrEmpty(timeline.PreviewUnsupportedReason));
            Assert.NotEmpty(timeline.Tracks);
            Assert.NotEmpty(timeline.Tracks.SelectMany(track => track.Clips));
            return;
        }

        Assert.Null(timeline!.PreviewUnsupportedReason);
        Assert.NotEmpty(timeline.Tracks);
        Assert.True(timeline.LengthSeconds > 0.0);
        var clips = timeline.Tracks.SelectMany(track => track.Clips).ToList();
        Assert.NotEmpty(clips);
        Assert.Contains(clips, clip => clip.Kind == TimelineContentKind.Audio);
        Assert.Contains(clips, clip => clip.IsPreviewSupported);
        if (fixture.SupportsMidiNotes)
        {
            Assert.NotEmpty(timeline.Tracks.SelectMany(track => track.Notes));
        }

        foreach (var clip in clips)
        {
            if (!clip.IsPreviewSupported)
            {
                Assert.False(string.IsNullOrEmpty(clip.PreviewUnsupportedReason));
            }
        }
    }

    [Fact]
    public void SemanticTextProjection_IsDeterministic_AndShowsChangedField()
    {
        var fixture = CreateFixture();
        var baseGraph = LiftGraph(fixture, fixture.BuildBase());
        var scenario = fixture.BuildFieldEdit();
        var editedGraph = LiftGraph(fixture, scenario.EditedBytes);

        var baseText = SemanticTextProjection.Format(baseGraph);
        var editedText = SemanticTextProjection.Format(editedGraph);

        Assert.Equal(baseText, SemanticTextProjection.Format(LiftGraph(fixture, fixture.BuildBase())));
        Assert.Equal(editedText, SemanticTextProjection.Format(editedGraph));
        Assert.NotEqual(baseText, editedText);

        var baseLines = baseText.Split('\n');
        var editedLines = editedText.Split('\n');
        var changedLines = editedLines.Except(baseLines).ToList();
        Assert.Contains(changedLines, line => line.Contains(scenario.FieldName, StringComparison.Ordinal));
    }

    [Fact]
    public void ApplyZeroOperations_ReturnsOriginalBytes()
    {
        var fixture = CreateFixture();
        var bytes = fixture.BuildBase();
        var (graph, document) = Lift(fixture, bytes);
        var context = new NativePatchContext(
            graph,
            graph,
            graph,
            graph,
            [],
            new Dictionary<EntityId, EntityId>(),
            PatchOptions.Default);

        var result = fixture.Adapter.Apply(document, context, CancellationToken.None);

        Assert.True(result.Succeeded);
        Assert.Empty(result.Issues);
        Assert.Same(document, result.Document);
        Assert.Equal(bytes, result.Document.Encode());
    }

    private static void AssertStructuralChange(
        IAdapterTestFixture fixture,
        ProjectGraph baseGraph,
        StructuralScenario scenario)
    {
        var editedGraph = LiftGraph(fixture, scenario.EditedBytes);
        var diff = SemanticDiffer.Diff(baseGraph, editedGraph);
        var change = Assert.Single(diff.Changes, item => item.EntityId == scenario.TrackId);
        Assert.Equal(EntityKind.Track, change.Kind);
        Assert.Equal(scenario.ExpectedChangeType, change.ChangeType);
    }

    private static void AssertNoteEditReflected(
        IAdapterTestFixture fixture,
        ProjectGraph baseGraph,
        NoteScenario scenario)
    {
        var editedGraph = LiftGraph(fixture, scenario.EditedBytes);
        var diff = SemanticDiffer.Diff(baseGraph, editedGraph);
        Assert.Contains(diff.Changes, change => change.Kind == EntityKind.MidiNote);

        var matches = editedGraph.Entities.Values
            .Where(entity => entity.Kind == EntityKind.MidiNote && entity.Parent == scenario.ClipId)
            .Where(entity => NotePitch(fixture, entity) == scenario.ExpectedPitch
                && Math.Abs(NoteVelocity(fixture, entity) - scenario.ExpectedVelocity) < 1e-6)
            .ToList();
        Assert.NotEmpty(matches);

        var baseMatches = baseGraph.Entities.Values
            .Where(entity => entity.Kind == EntityKind.MidiNote && entity.Parent == scenario.ClipId)
            .Where(entity => NotePitch(fixture, entity) == scenario.ExpectedPitch
                && Math.Abs(NoteVelocity(fixture, entity) - scenario.ExpectedVelocity) < 1e-6)
            .ToList();
        Assert.Empty(baseMatches);
    }

    private static int NotePitch(IAdapterTestFixture fixture, ProjectEntity note)
    {
        return (int)Math.Round(NoteNumber(fixture, note, fixture.NotePitchField), MidpointRounding.AwayFromZero);
    }

    private static double NoteVelocity(IAdapterTestFixture fixture, ProjectEntity note)
    {
        return NoteNumber(fixture, note, fixture.NoteVelocityField);
    }

    private static double NoteNumber(IAdapterTestFixture fixture, ProjectEntity note, string fieldName)
    {
        Assert.True(
            note.Fields.TryGetValue(fieldName, out var value),
            $"{fixture.Name}: note '{note.Id}' has no '{fieldName}'.");
        return Assert.IsType<NumberFieldValue>(value).Value;
    }

    private static void AssertFieldsEqual(ProjectEntity expected, ProjectEntity actual)
    {
        Assert.Equal(expected.Fields.Count, actual.Fields.Count);
        foreach (var pair in expected.Fields)
        {
            Assert.True(
                actual.Fields.TryGetValue(pair.Key, out var value),
                $"Missing field '{pair.Key}' on '{actual.Id}'.");
            Assert.Equal(FieldValueDisplay.Format(pair.Value), FieldValueDisplay.Format(value));
        }
    }
}
