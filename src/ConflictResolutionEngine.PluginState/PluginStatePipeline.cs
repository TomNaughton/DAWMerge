using ConflictResolutionEngine.PluginState.Envelope;
using ConflictResolutionEngine.PluginState.Merge;
using ConflictResolutionEngine.PluginState.Text;
using ConflictResolutionEngine.PluginState.Vst3;

namespace ConflictResolutionEngine.PluginState;

/// <summary>Result of sniffing and decoding one plugin-state blob.</summary>
public sealed record PluginStateAnalysis(
    byte[] Blob,
    StateEnvelope Envelope,
    Vst3PresetContainer? Vst3Preset,
    IParameterMapCodec? Codec,
    ParameterSnapshot? Snapshot);

/// <summary>
/// The fixed plugin-state pipeline: <see cref="EnvelopeSniffer"/> → documented VST3 preset chunks
/// and JSON/XML text codecs → optional CLAP probe (supplied by step 12). It never executes payloads
/// and never interprets opaque chunk contents.
/// </summary>
public sealed class PluginStatePipeline
{
    private readonly IReadOnlyList<IParameterMapCodec> _codecs;

    public static PluginStatePipeline Default { get; } = new();

    public PluginStatePipeline(IPluginStateProbe? probe = null)
        : this(probe, TextCodecIntrospector.Codecs)
    {
    }

    public PluginStatePipeline(IPluginStateProbe? probe, IReadOnlyList<IParameterMapCodec> codecs)
    {
        ArgumentNullException.ThrowIfNull(codecs);
        Probe = probe;
        _codecs = codecs;
    }

    /// <summary>The optional CLAP probe bridge; <c>null</c> until one is supplied.</summary>
    public IPluginStateProbe? Probe { get; }

    /// <summary>Sniffs and decodes <paramref name="blob"/> (with its native text encoding) through the pipeline.</summary>
    public PluginStateAnalysis Analyze(byte[] blob, string nativeEncoding)
    {
        ArgumentNullException.ThrowIfNull(blob);
        ArgumentNullException.ThrowIfNull(nativeEncoding);
        var envelope = EnvelopeSniffer.Sniff(blob, nativeEncoding);
        TextCodecIntrospector.TryDecode(_codecs, envelope, out var codec, out var snapshot);
        return new PluginStateAnalysis(blob, envelope, envelope.Vst3Preset, codec, snapshot);
    }
}
