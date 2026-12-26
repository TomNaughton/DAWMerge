using ConflictResolutionEngine.PluginState.Envelope;

namespace ConflictResolutionEngine.PluginState.Text;

/// <summary>
/// Tries the text codecs (JSON first, then XML) on <see cref="SniffedKind.Json"/> and
/// <see cref="SniffedKind.Xml"/> envelopes and returns the snapshot plus the codec that produced it.
/// Non-text and unknown payloads are never guessed at.
/// </summary>
public static class TextCodecIntrospector
{
    /// <summary>The text codecs in probe order.</summary>
    public static IReadOnlyList<IParameterMapCodec> Codecs { get; } = [new JsonStateCodec(), new XmlStateCodec()];

    /// <summary>
    /// Attempts to decode <paramref name="envelope"/>'s payload with the default text codecs. Returns
    /// <c>false</c> for non-text sniffed kinds or payloads that no codec can decode.
    /// </summary>
    public static bool TryDecode(StateEnvelope envelope, out IParameterMapCodec? codec, out ParameterSnapshot? snapshot)
    {
        return TryDecode(Codecs, envelope, out codec, out snapshot);
    }

    /// <summary>Attempts to decode <paramref name="envelope"/>'s payload with the given codecs in order.</summary>
    public static bool TryDecode(
        IReadOnlyList<IParameterMapCodec> codecs,
        StateEnvelope envelope,
        out IParameterMapCodec? codec,
        out ParameterSnapshot? snapshot)
    {
        ArgumentNullException.ThrowIfNull(codecs);
        ArgumentNullException.ThrowIfNull(envelope);
        codec = null;
        snapshot = null;
        if (envelope.Kind is not (SniffedKind.Json or SniffedKind.Xml))
        {
            return false;
        }

        foreach (var candidate in codecs)
        {
            if (candidate.TryDecode(envelope.Payload, out var decoded, out _) && decoded is not null)
            {
                codec = candidate;
                snapshot = decoded;
                return true;
            }
        }

        return false;
    }
}
