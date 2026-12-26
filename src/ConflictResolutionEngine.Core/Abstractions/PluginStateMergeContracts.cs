using ConflictResolutionEngine.Core.Model;

namespace ConflictResolutionEngine.Core.Abstractions;

public enum PluginFormat
{
    Unknown,
    Vst2,
    Vst3,
    Clap,
    Au,
}

/// <summary>Format-independent plugin identity lifted by an adapter.</summary>
public sealed record PluginIdentity(
    PluginFormat Format,
    string Id,
    string? Name = null,
    string? Vendor = null,
    string? ClassId = null);

public enum PluginStateMergeOutcome
{
    UnchangedOurs,
    UnchangedTheirs,
    IdenticalChange,
    MergedByChunks,
    MergedByCodec,
    MergedByProbe,
    Conflict,
}

/// <summary>Summary of the parameter deltas between two plugin-state blobs.</summary>
public sealed record ParameterDeltaSummary(
    string Method,
    int ChangedCount,
    IReadOnlyList<string> ChangedParameterIds);

/// <summary>Summary of the VST3 chunk deltas between two plugin-state blobs.</summary>
public sealed record ChunkDeltaSummary(
    IReadOnlyList<string> ChangedChunkIds,
    IReadOnlyList<string> AddedChunkIds,
    IReadOnlyList<string> RemovedChunkIds);

/// <summary>Evidence backing a plugin-state merge decision. No audio claim without audio evidence.</summary>
public sealed record PluginStateMergeEvidence(
    string Method,
    ParameterDeltaSummary? BaseToOurs = null,
    ParameterDeltaSummary? BaseToTheirs = null,
    ChunkDeltaSummary? ChunksBaseToOurs = null,
    ChunkDeltaSummary? ChunksBaseToTheirs = null,
    bool ReloadVerified = false,
    bool ResidualChanged = false,
    DonorSide? NonParameterDonor = null,
    ContentHash? MergedHash = null,
    IReadOnlyList<string>? Notes = null);

public sealed record ParameterDecision(
    string ParameterId,
    string? ParameterName,
    string Source,
    FieldValue? MergedValue = null,
    string? Note = null);

public sealed record PluginStateMergeIssue(
    string Code,
    string Message,
    IReadOnlyList<string>? ParameterIds = null);

/// <summary>The plugin-state assignment carried by <see cref="SetPluginStateOperation"/>.</summary>
public abstract record PluginStateAssignment
{
    public static PluginStateAssignment TakeSide(DonorSide side) => new TakeSidePluginStateAssignment(side);

    public static PluginStateAssignment MergedBlob(byte[] bytes, string method, PluginStateMergeEvidence? evidence = null)
        => new MergedPluginStateAssignment(bytes, method, evidence);
}

public sealed record TakeSidePluginStateAssignment(DonorSide Side) : PluginStateAssignment;

public sealed record MergedPluginStateAssignment(
    byte[] Bytes,
    string Method,
    PluginStateMergeEvidence? Evidence = null) : PluginStateAssignment;

/// <summary>Request sent to <see cref="IPluginStateMergeHook"/> when both sides changed the same plugin blob.</summary>
public sealed record PluginStateMergeRequest(
    EntityId Device,
    string DisplayPath,
    PluginIdentity? Identity,
    byte[]? BaseBlob,
    byte[]? OursBlob,
    byte[]? TheirsBlob,
    string NativeEncoding,
    bool ProbeAllowed,
    bool AllowResynthesis);

/// <summary>Result of a plugin-state merge attempt: a chosen/merged blob or explicit conflict evidence.</summary>
public sealed record PluginStateMergeResult(
    PluginStateMergeOutcome Outcome,
    byte[]? MergedBlob,
    string? Method,
    PluginStateMergeEvidence? Evidence,
    IReadOnlyList<PluginStateMergeIssue> Issues,
    IReadOnlyList<ParameterDecision> Decisions)
{
    public static PluginStateMergeResult Conflict(IReadOnlyList<PluginStateMergeIssue> issues)
    {
        ArgumentNullException.ThrowIfNull(issues);
        return new PluginStateMergeResult(PluginStateMergeOutcome.Conflict, null, null, null, issues, []);
    }
}
