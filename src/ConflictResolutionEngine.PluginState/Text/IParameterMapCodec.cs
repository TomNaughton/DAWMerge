namespace ConflictResolutionEngine.PluginState.Text;

/// <summary>
/// A codec for self-describing plugin-state payloads (JSON leaves, XML element text and attributes).
/// It flattens a payload into a <see cref="ParameterSnapshot"/> and applies parameter edits without
/// guessing about bytes outside the addressed leaves.
/// </summary>
public interface IParameterMapCodec
{
    /// <summary>Stable method name written to evidence (for example <c>json.leaves</c>).</summary>
    string Method { get; }

    /// <summary>Flattens <paramref name="payload"/>; returns <c>false</c> with a reason when it is not decodable.</summary>
    bool TryDecode(byte[] payload, out ParameterSnapshot? snapshot, out string? reason);

    /// <summary>
    /// Applies <paramref name="edits"/> to <paramref name="payload"/> and verifies the round trip by
    /// re-decoding; failures report <c>codec.roundtrip-unsafe</c> (or a more specific reason).
    /// </summary>
    bool TryApply(byte[] payload, IReadOnlyList<ParameterEdit> edits, out byte[]? result, out string? reason);
}
