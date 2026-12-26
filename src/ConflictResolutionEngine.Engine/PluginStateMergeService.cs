using ConflictResolutionEngine.Core.Abstractions;
using ConflictResolutionEngine.Core.Config;
using ConflictResolutionEngine.Core.Conflicts;
using ConflictResolutionEngine.Core.Diff;
using ConflictResolutionEngine.Core.Merge;
using ConflictResolutionEngine.Core.Model;
using ConflictResolutionEngine.PluginState;
using ConflictResolutionEngine.PluginState.Clap;
using ConflictResolutionEngine.PluginState.Diff;
using ConflictResolutionEngine.PluginState.Merge;
using ConflictResolutionEngine.PluginState.Vst3;

namespace ConflictResolutionEngine.Engine;

/// <summary>
/// The engine's plugin-state hook: an <see cref="IPluginStateMergeHook"/> for <see cref="FieldMerger"/>
/// and an <see cref="IPluginStateDiffHook"/> for <see cref="SemanticDiffer"/>. It runs the step 11
/// pipeline (envelope sniffing, documented VST3 preset chunks, JSON/XML text codecs and the optional
/// CLAP probe supplied in step 12). Issue codes map to conflict kinds and resolution options through
/// <see cref="FieldMerger"/> and <see cref="MergeConflictFactory"/>: <c>opaque.*</c> →
/// <see cref="ConflictKind.PluginOpaqueState"/> (<c>ours</c>, <c>theirs</c>); <c>residual.*</c> →
/// <see cref="ConflictKind.PluginResidualState"/> (<c>ours</c>, <c>theirs</c>, plus
/// <c>merged-blob</c> when a resynthesised blob exists); <c>nonparametric.change</c> →
/// <see cref="ConflictKind.PluginNonParametric"/> (<c>ours</c>, <c>theirs</c>).
/// </summary>
public sealed class PluginStateMergeService : IPluginStateMergeHook, IPluginStateDiffHook
{
    private readonly PluginStatePipeline _pipeline;

    public PluginStateMergeService(IPluginStateProbe? probe = null)
    {
        _pipeline = new PluginStatePipeline(probe);
    }

    /// <summary>Shared stateless instance (no CLAP probe); used as the default orchestrator hook.</summary>
    public static PluginStateMergeService Default { get; } = new();

    /// <summary>
    /// Builds a service whose pipeline probes CLAP plugins when <paramref name="config"/> allows it.
    /// The probe always runs in the isolated worker process (<see cref="ProcessClapProbeClient"/>); no
    /// plugin binary is ever loaded in the CLI or driver process.
    /// </summary>
    public static PluginStateMergeService CreateWithProbe(PluginProbeConfig config, ClapPluginCatalog? catalog = null)
    {
        ArgumentNullException.ThrowIfNull(config);
        return config.Mode == PluginProbeMode.Allowlist
            ? new PluginStateMergeService(new PluginProbeResynthesizer(new ProcessClapProbeClient(), config, catalog))
            : Default;
    }

    public PluginStateMergeResult Merge(PluginStateMergeRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        return PluginStateMerger.Merge(request, _pipeline, cancellationToken);
    }

    public PluginStateChange Describe(PluginStateChange change, BlobFieldValue? before, BlobFieldValue? after)
    {
        ArgumentNullException.ThrowIfNull(change);
        var beforeBytes = FieldMerger.TryDecodeBlob(before);
        var afterBytes = FieldMerger.TryDecodeBlob(after);
        if (beforeBytes is null && afterBytes is null)
        {
            return change;
        }

        var encoding = change.NativeEncoding ?? after?.NativeEncoding ?? before?.NativeEncoding ?? "binary";
        var diff = PluginStateDiffer.Diff(beforeBytes, afterBytes, _pipeline, encoding);
        var isVst3 = string.Equals(diff.Method, Vst3PresetIntrospector.Method, StringComparison.Ordinal);
        return change with
        {
            Method = diff.Method,
            Parameters = diff.Method is null || isVst3
                ? null
                : PluginStateDiffer.SummarizeParameters(diff.Method, diff.Parameters),
            Chunks = isVst3 ? PluginStateDiffer.SummarizeChunks(diff.Chunks) : null,
            IsFullyExplained = diff.Method is not null && diff.IsFullyExplained,
        };
    }
}
