namespace ConflictResolutionEngine.Core.Abstractions;

/// <summary>
/// Plugin-state interpretation boundary. Core stays independent of the PluginState project; the
/// engine supplies an implementation backed by documented containers/codecs and the CLAP probe.
/// </summary>
public interface IPluginStateMergeHook
{
    PluginStateMergeResult Merge(PluginStateMergeRequest request, CancellationToken cancellationToken);
}
