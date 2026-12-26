using DAWMerge.Core.Diff;
using DAWMerge.Core.Model;

namespace DAWMerge.Core.Abstractions;

/// <summary>
/// Plugin-state diff boundary: fills the optional method/parameter/chunk evidence of a
/// <see cref="PluginStateChange"/> without Core depending on the PluginState project. Implementations
/// must only interpret documented containers, documented compression and self-describing payloads.
/// </summary>
public interface IPluginStateDiffHook
{
    PluginStateChange Describe(PluginStateChange change, BlobFieldValue? before, BlobFieldValue? after);
}
