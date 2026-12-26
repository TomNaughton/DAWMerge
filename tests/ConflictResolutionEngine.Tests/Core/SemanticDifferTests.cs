using ConflictResolutionEngine.Core.Abstractions;
using ConflictResolutionEngine.Core.Diff;
using ConflictResolutionEngine.Core.Model;
using ConflictResolutionEngine.Formats.Ableton;
using ConflictResolutionEngine.Tests.Fixtures;

namespace ConflictResolutionEngine.Tests.Core;

public sealed class SemanticDifferTests
{
    private static readonly EntityId SessionId = new(EntityKind.Session, "session:1");

    [Fact]
    public void FieldAddRemoveModify_ReportsValuesDescriptorsAndDisplayStrings()
    {
        var left = BuildFieldGraph(isRight: false);
        var right = BuildFieldGraph(isRight: true);

        var diff = SemanticDiffer.Diff(left, right);

        var change = Assert.Single(diff.Changes);
        Assert.Equal(new EntityId(EntityKind.Track, "track:1"), change.EntityId);
        Assert.Equal(EntityKind.Track, change.Kind);
        Assert.Equal(EntityChangeType.Modified, change.ChangeType);
        Assert.Equal(["volume", "removed", "added"], change.Fields.Select(field => field.FieldName).ToArray());

        var volume = change.Fields[0];
        Assert.Equal(0.5011872053, ((NumberFieldValue)volume.Before!).Value);
        Assert.Equal(0.25, ((NumberFieldValue)volume.After!).Value);
        Assert.Equal("-6.0 dB (raw 0.5011872053)", volume.BeforeDisplay);
        Assert.Equal("-12.0 dB (raw 0.25)", volume.AfterDisplay);
        Assert.Equal(ValueUnit.LinearGain, volume.Descriptor.Unit);
        Assert.Null(volume.PluginState);

        var removed = change.Fields[1];
        Assert.NotNull(removed.Before);
        Assert.Null(removed.After);
        Assert.Equal("\"gone\"", removed.BeforeDisplay);
        Assert.Null(removed.AfterDisplay);

        var added = change.Fields[2];
        Assert.Null(added.Before);
        Assert.NotNull(added.After);
        Assert.Null(added.BeforeDisplay);
        Assert.Equal("true", added.AfterDisplay);

        Assert.Equal(new DiffSummary(0, 0, 1, 0, 0, 3, 0), diff.Summary);
        Assert.True(diff.HasChanges);
    }

    [Fact]
    public void AddedAndRemovedEntities_ReportTheirFields()
    {
        var left = BuildTracksGraph("test.format", ["A", "B"]);
        var right = BuildTracksGraph("test.format", ["A", "C"]);

        var diff = SemanticDiffer.Diff(left, right);

        var removed = diff.Changes.Single(change => change.ChangeType == EntityChangeType.Removed);
        Assert.Equal(new EntityId(EntityKind.Track, "track:B"), removed.EntityId);
        Assert.Equal(1, removed.BeforeIndex);
        Assert.Null(removed.AfterIndex);
        var removedName = Assert.Single(removed.Fields);
        Assert.Equal("name", removedName.FieldName);
        Assert.Equal("\"B\"", removedName.BeforeDisplay);
        Assert.Null(removedName.AfterDisplay);

        var added = diff.Changes.Single(change => change.ChangeType == EntityChangeType.Added);
        Assert.Equal(new EntityId(EntityKind.Track, "track:C"), added.EntityId);
        Assert.Equal(1, added.AfterIndex);
        Assert.Null(added.BeforeIndex);
        var addedName = Assert.Single(added.Fields);
        Assert.Equal("name", addedName.FieldName);
        Assert.Null(addedName.BeforeDisplay);
        Assert.Equal("\"C\"", addedName.AfterDisplay);

        Assert.Equal(1, diff.Summary.Added);
        Assert.Equal(1, diff.Summary.Removed);
        Assert.Equal(2, diff.Summary.FieldChanges);
    }

    private static ProjectGraph BuildFieldGraph(bool isRight)
    {
        var trackId = new EntityId(EntityKind.Track, "track:1");
        var builder = new ProjectGraphBuilder("test.format", "1", 1)
            .AddEntity(SessionId, EntityKind.Session)
            .AddEntity(trackId, EntityKind.Track, SessionId, "Drums")
            .AddChild(SessionId, trackId)
            .SetField(trackId, "stable", new TextFieldValue("same"));
        if (!isRight)
        {
            builder
                .SetField(trackId, "volume", new NumberFieldValue(0.5011872053, ValueUnit.LinearGain, "0.5011872053"))
                .SetField(trackId, "removed", new TextFieldValue("gone"));
        }
        else
        {
            builder
                .SetField(trackId, "volume", new NumberFieldValue(0.25, ValueUnit.LinearGain, "0.25"))
                .SetField(trackId, "added", new BoolFieldValue(true));
        }

        return builder.Build();
    }

    private static ProjectGraph BuildTracksGraph(string formatId, string[] names)
    {
        var builder = new ProjectGraphBuilder(formatId, "1", 1)
            .AddEntity(SessionId, EntityKind.Session);
        foreach (var name in names)
        {
            var id = new EntityId(EntityKind.Track, "track:" + name);
            builder
                .AddEntity(id, EntityKind.Track, SessionId, name)
                .AddChild(SessionId, id)
                .SetField(id, "name", new TextFieldValue(name));
        }

        return builder.Build();
    }

    [Fact]
    public void Reorder_IsDetected_AndInsertionAloneIsNotAReorder()
    {
        var left = BuildTracksGraph("test.format", ["A", "B", "C"]);
        var reordered = BuildTracksGraph("test.format", ["C", "A", "B"]);

        var reorderDiff = SemanticDiffer.Diff(left, reordered);

        Assert.Equal(3, reorderDiff.Changes.Count);
        Assert.All(reorderDiff.Changes, change => Assert.Equal(EntityChangeType.Reordered, change.ChangeType));
        var a = reorderDiff.Changes.Single(change => change.EntityId.LocalId == "track:A");
        Assert.Equal(0, a.BeforeIndex);
        Assert.Equal(1, a.AfterIndex);
        var c = reorderDiff.Changes.Single(change => change.EntityId.LocalId == "track:C");
        Assert.Equal(2, c.BeforeIndex);
        Assert.Equal(0, c.AfterIndex);
        Assert.Equal(3, reorderDiff.Summary.Reordered);

        var inserted = BuildTracksGraph("test.format", ["X", "A", "B", "C"]);
        var insertDiff = SemanticDiffer.Diff(left, inserted);
        var added = Assert.Single(insertDiff.Changes);
        Assert.Equal(EntityChangeType.Added, added.ChangeType);
        Assert.Equal(new EntityId(EntityKind.Track, "track:X"), added.EntityId);
        Assert.Equal(0, insertDiff.Summary.Reordered);

        var noReorder = SemanticDiffer.Diff(left, reordered, new DiffOptions(DetectReorders: false));
        Assert.Empty(noReorder.Changes);
    }

    [Fact]
    public void Move_ReportsParentChange()
    {
        var left = BuildMoveGraph(clipUnderTrackA: true);
        var right = BuildMoveGraph(clipUnderTrackA: false);

        var diff = SemanticDiffer.Diff(left, right);

        var change = Assert.Single(diff.Changes);
        Assert.Equal(new EntityId(EntityKind.Clip, "clip:1"), change.EntityId);
        Assert.Equal(EntityChangeType.Moved, change.ChangeType);
        Assert.Equal(new EntityId(EntityKind.Track, "track:A"), change.PreviousParent);
        Assert.Equal(new EntityId(EntityKind.Track, "track:B"), change.Parent);
        Assert.Equal(1, diff.Summary.Moved);
    }

    [Fact]
    public void PluginStateChange_ReportsHashAndLength()
    {
        byte[] beforeBytes = [1, 2, 3];
        byte[] afterBytes = [4, 5, 6, 7];
        var beforeBlob = new BlobFieldValue(ContentHash.Of(beforeBytes), beforeBytes.LongLength, "hex", "plugin-state", "010203");
        var afterBlob = new BlobFieldValue(ContentHash.Of(afterBytes), afterBytes.LongLength, "hex", "plugin-state", "04050607");
        var left = BuildSingleFieldGraph("plugin.state", beforeBlob);
        var right = BuildSingleFieldGraph("plugin.state", afterBlob);

        var diff = SemanticDiffer.Diff(left, right);

        var field = Assert.Single(Assert.Single(diff.Changes).Fields);
        Assert.NotNull(field.PluginState);
        Assert.Equal("plugin.state", field.PluginState!.FieldName);
        Assert.Equal("hex", field.PluginState.NativeEncoding);
        Assert.Equal("plugin-state", field.PluginState.MediaType);
        Assert.Equal(beforeBlob.Hash, field.PluginState.BeforeHash);
        Assert.Equal(afterBlob.Hash, field.PluginState.AfterHash);
        Assert.Equal(3L, field.PluginState.BeforeLength);
        Assert.Equal(4L, field.PluginState.AfterLength);
        Assert.Equal("blob sha256:" + beforeBlob.Hash.ShortHex + "… (3 bytes, hex)", field.BeforeDisplay);
        Assert.Equal(1, diff.Summary.PluginStateChanges);

        var addedDiff = SemanticDiffer.Diff(BuildSingleFieldGraph(null, null), right);
        var addedField = Assert.Single(Assert.Single(addedDiff.Changes).Fields);
        Assert.Null(addedField.PluginState!.BeforeHash);
        Assert.Null(addedField.PluginState.BeforeLength);
        Assert.Equal(afterBlob.Hash, addedField.PluginState.AfterHash);
    }

    private static ProjectGraph BuildMoveGraph(bool clipUnderTrackA)
    {
        var trackA = new EntityId(EntityKind.Track, "track:A");
        var trackB = new EntityId(EntityKind.Track, "track:B");
        var clip = new EntityId(EntityKind.Clip, "clip:1");
        var builder = new ProjectGraphBuilder("test.format", "1", 1)
            .AddEntity(SessionId, EntityKind.Session)
            .AddEntity(trackA, EntityKind.Track, SessionId, "A")
            .AddEntity(trackB, EntityKind.Track, SessionId, "B")
            .AddChild(SessionId, trackA)
            .AddChild(SessionId, trackB);
        var parent = clipUnderTrackA ? trackA : trackB;
        builder
            .AddEntity(clip, EntityKind.Clip, parent, "Clip 1")
            .AddChild(parent, clip);
        return builder.Build();
    }

    private static ProjectGraph BuildSingleFieldGraph(string? fieldName, FieldValue? value)
    {
        var track = new EntityId(EntityKind.Track, "track:1");
        var builder = new ProjectGraphBuilder("test.format", "1", 1)
            .AddEntity(SessionId, EntityKind.Session)
            .AddEntity(track, EntityKind.Track, SessionId, "Drums")
            .AddChild(SessionId, track);
        if (fieldName is not null && value is not null)
        {
            builder.SetField(track, fieldName, value);
        }

        return builder.Build();
    }

    [Fact]
    public void TolerantComparison_SuppressesSubEpsilonNumericChanges()
    {
        var left = BuildSingleFieldGraph("volume", new NumberFieldValue(0.5, ValueUnit.LinearGain, "0.5"));
        var right = BuildSingleFieldGraph("volume", new NumberFieldValue(0.5 + 1e-9, ValueUnit.LinearGain, "0.500000001"));

        Assert.Empty(SemanticDiffer.Diff(left, right).Changes);
        Assert.Empty(SemanticDiffer.Diff(left, right, DiffOptions.Default).Changes);

        var exact = SemanticDiffer.Diff(left, right, new DiffOptions(Tolerant: false));
        Assert.Single(Assert.Single(exact.Changes).Fields);

        var different = BuildSingleFieldGraph("volume", new NumberFieldValue(0.51, ValueUnit.LinearGain, "0.51"));
        Assert.Single(SemanticDiffer.Diff(left, different).Changes);
    }

    [Fact]
    public void Diff_IsDeterministic_AndRejectsFormatMismatch()
    {
        var left = BuildTracksGraph("test.format", ["A", "B"]);
        var right = BuildTracksGraph("test.format", ["B", "C"]);

        var first = SemanticDiffer.Diff(left, right);
        var second = SemanticDiffer.Diff(left, right);

        Assert.Equal(
            first.Changes.Select(change => (change.EntityId, change.ChangeType, change.Fields.Count, change.KeyPath)),
            second.Changes.Select(change => (change.EntityId, change.ChangeType, change.Fields.Count, change.KeyPath)));
        Assert.Equal(first.Summary, second.Summary);

        var otherFormat = BuildTracksGraph("other.format", ["A"]);
        Assert.Throws<ArgumentException>(() => SemanticDiffer.Diff(left, otherFormat));
    }

    [Fact]
    public void Diff_OnAlsGraphs_ReportsSingleChangedField()
    {
        var (left, _) = LiftAls(SmallAlsFixture(0.5011872053));
        var (right, _) = LiftAls(SmallAlsFixture(0.25));

        var diff = SemanticDiffer.Diff(left, right);

        var change = Assert.Single(diff.Changes);
        Assert.Equal(new EntityId(EntityKind.Track, "als:5"), change.EntityId);
        Assert.Equal(EntityKind.Track, change.Kind);
        Assert.Equal(EntityChangeType.Modified, change.ChangeType);
        Assert.Equal("Session:als:liveset/Track:als:5", change.KeyPath);
        var field = Assert.Single(change.Fields);
        Assert.Equal("volume", field.FieldName);
        Assert.Equal("-6.0 dB (raw 0.5011872053)", field.BeforeDisplay);
        Assert.Equal("-12.0 dB (raw 0.25)", field.AfterDisplay);
        Assert.Equal(ValueUnit.LinearGain, field.Descriptor.Unit);
    }

    [Fact]
    public void SemanticTextProjection_IsStable_AndShowsChangedField()
    {
        byte[] state = [0xAA, 0xBB, 0xCC, 0xDD];
        var builder = AlsFixtureBuilder.Create();
        builder.WithTrack("Drums", "MidiTrack", 5)
            .SetVolume(0.5011872053)
            .WithPluginDevice("Serum", "device:vst3:audiofx:00000000-0000-0000-0000-000000000000:01", state, 13);
        var (graph, _) = LiftAls(builder);

        var text = SemanticTextProjection.Format(graph);
        var second = SemanticTextProjection.Format(graph);

        Assert.Equal(text, second);
        Assert.Equal(-1, text.IndexOf('\r', StringComparison.Ordinal));
        Assert.True(text.EndsWith('\n'));
        var lines = text.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Contains("session[als:liveset] | ableton.majorVersion = \"5\"", lines);
        Assert.Contains("track[als:5] \"Drums\" | volume = -6.0 dB (raw 0.5011872053)", lines);
        Assert.Contains(
            "track[als:5] \"Drums\"/device[als:13] \"Serum\" | plugin.state = blob sha256:"
                + ContentHash.Of(state).ShortHex + "… (4 bytes, hex)",
            lines);

        var (changedGraph, _) = LiftAls(SmallAlsFixture(0.25));
        var changedText = SemanticTextProjection.Format(changedGraph);
        Assert.Contains(
            "track[als:5] \"Drums\" | volume = -12.0 dB (raw 0.25)",
            changedText,
            StringComparison.Ordinal);
        Assert.NotEqual(text, changedText);
    }

    private static AlsFixtureBuilder SmallAlsFixture(double volume)
    {
        var builder = AlsFixtureBuilder.Create();
        builder.WithTrack("Drums", "MidiTrack", 5).SetVolume(volume);
        return builder;
    }

    private static (ProjectGraph Graph, AbletonAlsAdapter Adapter) LiftAls(AlsFixtureBuilder builder)
    {
        var adapter = new AbletonAlsAdapter();
        var document = adapter.Codec.Decode(builder.BuildBytes(), "project.als");
        var graph = adapter.Lift(document, LiftOptions.Default, CancellationToken.None);
        return (graph, adapter);
    }
}
