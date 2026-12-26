namespace ConflictResolutionEngine.PluginState.Diff;

/// <summary>
/// Interpretation summary of one plugin-state blob change: whether the bytes changed, the parameter
/// or chunk deltas, whether non-parameter (residual) state changed while parameters stayed equal,
/// the method that produced the deltas and whether those deltas fully explain the change.
/// </summary>
public sealed record StateDiff(
    bool BlobChanged,
    IReadOnlyList<ParameterDelta> Parameters,
    IReadOnlyList<ChunkDelta> Chunks,
    bool NonParameterChanged,
    string? Method,
    bool IsFullyExplained);

/// <summary>Null-safe byte equality with array content comparison.</summary>
internal static class PluginStateBytes
{
    public static bool Equal(byte[]? left, byte[]? right)
    {
        if (ReferenceEquals(left, right))
        {
            return true;
        }

        if (left is null || right is null)
        {
            return false;
        }

        return left.AsSpan().SequenceEqual(right);
    }
}
