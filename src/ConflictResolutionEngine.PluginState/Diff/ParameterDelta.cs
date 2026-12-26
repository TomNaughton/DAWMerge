using ConflictResolutionEngine.Core.Model;

namespace ConflictResolutionEngine.PluginState.Diff;

/// <summary>How a flattened parameter changed between two blobs.</summary>
public enum ParameterDeltaKind
{
    Changed,
    Added,
    Removed,
}

/// <summary>
/// One parameter difference between two snapshots: the parameter id, its module/name path, the delta
/// kind and the numeric plus display forms on both sides.
/// </summary>
public sealed record ParameterDelta(
    string Id,
    string? Module,
    string? Name,
    ParameterDeltaKind Kind,
    double? Base,
    double? Other,
    string? BaseDisplay,
    string? OtherDisplay);

/// <summary>How a documented VST3 preset chunk changed between two containers.</summary>
public enum ChunkDeltaKind
{
    Changed,
    Added,
    Removed,
}

/// <summary>One chunk difference between two VST3 preset containers: ids, kinds, sizes and hashes.</summary>
public sealed record ChunkDelta(
    string Id,
    ChunkDeltaKind Kind,
    int? BaseSize,
    int? OtherSize,
    ContentHash? BaseHash,
    ContentHash? OtherHash);
