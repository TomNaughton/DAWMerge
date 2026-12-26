using ConflictResolutionEngine.Core.Abstractions;
using ConflictResolutionEngine.Core.Model;

namespace ConflictResolutionEngine.Core.Diff;

/// <summary>
/// Description of a plugin-state blob change: hash and length placeholders plus optional evidence
/// (interpretation method, parameter or chunk deltas and whether those deltas fully explain the
/// change) filled by an <see cref="IPluginStateDiffHook"/> without changing this contract.
/// </summary>
public sealed record PluginStateChange(
    string FieldName,
    string? NativeEncoding,
    string? MediaType,
    ContentHash? BeforeHash,
    ContentHash? AfterHash,
    long? BeforeLength,
    long? AfterLength)
{
    /// <summary>Plugin-state interpretation method (for example <c>json.leaves</c>, <c>xml.elements</c> or <c>vst3.chunks</c>).</summary>
    public string? Method { get; init; }

    /// <summary>Parameter deltas when a text codec decoded both blobs.</summary>
    public ParameterDeltaSummary? Parameters { get; init; }

    /// <summary>Chunk deltas when both blobs are documented VST3 preset containers.</summary>
    public ChunkDeltaSummary? Chunks { get; init; }

    /// <summary>Whether the reported deltas fully explain the blob change (false for opaque chunks, residual state or unknown payloads).</summary>
    public bool? IsFullyExplained { get; init; }
}

/// <summary>
/// One changed field of an entity. <see cref="Before"/> is <c>null</c> when the field was added and
/// <see cref="After"/> is <c>null</c> when it was removed. Display strings are formatted by
/// <see cref="FieldValueDisplay"/> for human and textconv output.
/// </summary>
public sealed record FieldChange(
    string FieldName,
    FieldValue? Before,
    FieldValue? After,
    FieldDescriptor Descriptor,
    string? BeforeDisplay,
    string? AfterDisplay,
    PluginStateChange? PluginState = null);
