using ConflictResolutionEngine.PluginState.Vst3;

namespace ConflictResolutionEngine.PluginState.Envelope;

/// <summary>What a sniffed plugin-state payload self-describes as.</summary>
public enum SniffedKind
{
    Unknown,
    Json,
    Xml,
    Vst3Preset,
}

/// <summary>Metadata of one unwrapped <c>zip</c> envelope layer so re-wrapping reproduces a single-entry ZIP.</summary>
internal sealed record EnvelopeZipInfo(string EntryName, DateTimeOffset LastWriteTime, int ExternalAttributes);

/// <summary>
/// Result of <see cref="EnvelopeSniffer.Sniff"/>: the unwrapped <see cref="Payload"/>, the applied
/// <see cref="Layers"/> in order, a deterministic <see cref="EncodingChain"/> string and the sniffed
/// <see cref="Kind"/>. Nothing is executed; unknown payloads continue as opaque bytes.
/// </summary>
public sealed record StateEnvelope(
    byte[] Payload,
    string EncodingChain,
    IReadOnlyList<string> Layers,
    SniffedKind Kind)
{
    /// <summary>Diagnostics collected while sniffing (invalid text encodings, depth cap, skipped zip entries).</summary>
    public IReadOnlyList<string> Notes { get; init; } = [];

    /// <summary>The parsed container when <see cref="Kind"/> is <see cref="SniffedKind.Vst3Preset"/>.</summary>
    public Vst3PresetContainer? Vst3Preset { get; init; }

    /// <summary>Per-layer zip metadata, aligned with <see cref="Layers"/> (<c>null</c> for non-zip layers).</summary>
    internal IReadOnlyList<EnvelopeZipInfo?> ZipLayers { get; init; } = [];
}
