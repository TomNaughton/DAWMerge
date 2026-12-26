using ConflictResolutionEngine.Core.Abstractions;

namespace ConflictResolutionEngine.PluginState.Merge;

/// <summary>
/// Optional CLAP probe bridge used by <see cref="PluginStateMerger"/> when a probe is allowed and a
/// plugin binding exists. Step 11 ships no implementation; the process-isolated CLAP probe supplies
/// one in step 12. Returning <c>null</c> means the probe could not inspect this state.
/// </summary>
public interface IPluginStateProbe
{
    PluginStateMergeResult? TryMerge(PluginStateMergeRequest request, CancellationToken cancellationToken);
}
