using ConflictResolutionEngine.Core.Abstractions;
using ConflictResolutionEngine.Core.Config;
using ConflictResolutionEngine.Core.Conflicts;
using ConflictResolutionEngine.Core.Merge;
using ConflictResolutionEngine.Core.Model;
using ConflictResolutionEngine.Core.State;
using ConflictResolutionEngine.Engine;

namespace ConflictResolutionEngine.Tests.Merge;

/// <summary>Format-specific native edit helpers used by the cross-adapter merge scenarios.</summary>
public interface IMergeFixture
{
    string Name { get; }

    IProjectAdapter Adapter { get; }

    string FileName { get; }

    byte[] Base { get; }

    EntityId TrackA { get; }

    EntityId TrackB { get; }

    EntityId TrackC { get; }

    EntityId ClipA { get; }

    EntityId PluginDevice { get; }

    EntityId NoteA1 { get; }

    string NotePitchField { get; }

    string NoteVelocityField { get; }

    string VolumeField { get; }

    string PanField { get; }

    double ChangedNoteVelocity { get; }

    int AddedNotePitch { get; }

    int MovedPitch { get; }

    string AddedTrackToken { get; }

    byte[] EditTrackName(byte[] bytes, EntityId track, string name);

    byte[] EditTrackVolume(byte[] bytes, EntityId track, double value);

    byte[] EditTrackPan(byte[] bytes, EntityId track, double value);

    byte[] AddTrack(byte[] bytes, string token, string name);

    byte[] RemoveTrack(byte[] bytes, EntityId track);

    byte[] ReorderTracks(byte[] bytes, params EntityId[] order);

    byte[] AddTrailingNote(byte[] bytes);

    byte[] ChangeNoteVelocity(byte[] bytes, EntityId note);

    byte[] RemoveNote(byte[] bytes, EntityId note);

    byte[] ChangeNotePitch(byte[] bytes, EntityId note);

    byte[] ChangePluginState(byte[] bytes, EntityId device, byte[] stateBytes);

    byte[] ChangeOpaque(byte[] bytes, EntityId track, int variant);

    ProjectGraph Lift(byte[] bytes);
}

/// <summary>Fake plugin-state hook used by the two-sided plugin blob scenarios.</summary>
public sealed class FakePluginStateHook : IPluginStateMergeHook
{
    public FakePluginStateHook(PluginStateMergeOutcome outcome, byte[]? mergedBlob = null)
    {
        Outcome = outcome;
        MergedBlob = mergedBlob;
    }

    public PluginStateMergeOutcome Outcome { get; }

    public byte[]? MergedBlob { get; }

    public PluginStateMergeResult Merge(PluginStateMergeRequest request, CancellationToken cancellationToken)
    {
        _ = request;
        cancellationToken.ThrowIfCancellationRequested();
        if (Outcome == PluginStateMergeOutcome.Conflict)
        {
            return PluginStateMergeResult.Conflict(
                [new PluginStateMergeIssue("opaque.both-changed-same-chunk", "Both sides changed the same opaque chunk.")]);
        }

        return new PluginStateMergeResult(Outcome, MergedBlob, "chunks", null, [], []);
    }
}

/// <summary>Shared orchestration helpers for the merge tests.</summary>
public static class MergeHarness
{
    public static MergeRunResult Run(
        IMergeFixture fixture,
        byte[] baseBytes,
        byte[] oursBytes,
        byte[] theirsBytes,
        IReadOnlyList<DecisionRecord>? decisions = null,
        IPluginStateMergeHook? pluginHook = null,
        string? stateDirectory = null)
    {
        var orchestrator = new MergeOrchestrator(null, pluginHook);
        var request = new MergeRunRequest(
            fixture.FileName,
            baseBytes,
            oursBytes,
            theirsBytes,
            DawmergeConfig.Default,
            decisions,
            MergeRunMode.Cli,
            stateDirectory,
            VcsKinds.None,
            null,
            AllowPluginProbe: false,
            RunVerification: false,
            Actor: "test",
            NowUtc: new DateTimeOffset(2025, 1, 2, 3, 4, 5, TimeSpan.Zero));
        return orchestrator.Run(request, CancellationToken.None);
    }

    public static MergeRunResult Run(
        IMergeFixture fixture,
        byte[] oursBytes,
        byte[] theirsBytes,
        IReadOnlyList<DecisionRecord>? decisions = null,
        IPluginStateMergeHook? pluginHook = null)
    {
        return Run(fixture, fixture.Base, oursBytes, theirsBytes, decisions, pluginHook);
    }

    public static IReadOnlyList<EntityId> NoteIds(ProjectGraph graph, EntityId clipId)
    {
        return graph.Entity(clipId).Children
            .Where(childId => graph.TryGetEntity(childId, out var entity) && entity?.Kind == EntityKind.MidiNote)
            .ToList();
    }

    public static double NumberField(ProjectGraph graph, EntityId entityId, string field)
    {
        var entity = graph.Entity(entityId);
        return entity.Fields.TryGetValue(field, out var value) && value is NumberFieldValue number
            ? number.Value
            : double.NaN;
    }

    public static string? TextField(ProjectGraph graph, EntityId entityId, string field)
    {
        var entity = graph.Entity(entityId);
        return entity.Fields.TryGetValue(field, out var value) && value is TextFieldValue text
            ? text.Value
            : null;
    }

    public static BlobFieldValue BlobField(ProjectGraph graph, EntityId entityId, string field)
    {
        return Assert.IsType<BlobFieldValue>(graph.Entity(entityId).Fields[field]);
    }

    public static DecisionRecord Decide(Conflict conflict, string optionId)
    {
        return new DecisionRecord(
            conflict.Id,
            optionId,
            "test",
            new DateTimeOffset(2025, 1, 2, 3, 4, 5, TimeSpan.Zero),
            DecisionSource.User);
    }

    public static Conflict SingleConflict(MergeRunResult result, ConflictKind? expectedKind = null)
    {
        Assert.NotNull(result.Result);
        var conflict = Assert.Single(result.Result!.Conflicts);
        if (expectedKind is { } kind)
        {
            Assert.Equal(kind, conflict.Kind);
        }

        return conflict;
    }
}