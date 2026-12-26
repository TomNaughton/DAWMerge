using ConflictResolutionEngine.Core.Abstractions;
using ConflictResolutionEngine.Core.Diff;
using ConflictResolutionEngine.Core.Model;

namespace ConflictResolutionEngine.Tests.Formats;

/// <summary>A native field edit that must produce exactly one semantic field diff.</summary>
public sealed record FieldEditScenario(byte[] EditedBytes, EntityId EntityId, string FieldName);

/// <summary>A structural scenario (add/remove/reorder) with the expected change kind.</summary>
public sealed record StructuralScenario(byte[] EditedBytes, EntityId TrackId, EntityChangeType ExpectedChangeType);

/// <summary>A note edit scenario with the expected pitch/velocity of the affected note.</summary>
public sealed record NoteScenario(
    byte[] EditedBytes,
    EntityId ClipId,
    int ExpectedPitch,
    double ExpectedVelocity,
    string ChangedFieldName);

/// <summary>A plugin-state edit scenario with the expected blob encoding.</summary>
public sealed record PluginStateScenario(byte[] EditedBytes, EntityId DeviceId, string ExpectedEncoding);

/// <summary>
/// Shared contract used by <see cref="FormatAdapterConformanceTests"/> to drive each adapter through
/// identical scenarios. Fixtures produce native bytes; the suite asserts behaviour without knowing
/// the native format. Capability gaps are exposed as explicit flags and asserted, never skipped.
/// </summary>
public interface IAdapterTestFixture
{
    string Name { get; }

    IProjectAdapter Adapter { get; }

    bool SupportsPreview { get; }

    bool SupportsMidiNotes { get; }

    bool SupportsPluginState { get; }

    bool SupportsNativeReorder { get; }

    string NotePitchField { get; }

    string NoteVelocityField { get; }

    byte[] BuildBase();

    byte[] BuildOurs();

    byte[] BuildTheirs();

    byte[] BuildNoiseEdited();

    byte[] BuildOpaqueEdited();

    EntityId OpaqueEditedEntityId { get; }

    FieldEditScenario BuildFieldEdit();

    StructuralScenario BuildAddTrack();

    StructuralScenario BuildRemoveTrack();

    StructuralScenario BuildReorderTracks();

    NoteScenario BuildAddNote();

    NoteScenario BuildChangeVelocity();

    NoteScenario BuildMovePitch();

    PluginStateScenario? BuildPluginStateEdit();

    IReadOnlyList<string> FindLocatorFailures(ProjectGraph graph, NativeDocument document);
}
