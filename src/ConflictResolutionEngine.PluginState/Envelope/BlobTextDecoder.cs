using System.Text;
using ConflictResolutionEngine.Native.Codecs;

namespace ConflictResolutionEngine.PluginState.Envelope;

/// <summary>
/// Decodes documented text encodings (<c>hex</c>, <c>base64</c>) used by native plugin-state carriers.
/// Invalid text never throws: the decoder reports a reason and callers keep the raw bytes.
/// </summary>
public static class BlobTextDecoder
{
    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    /// <summary>
    /// Attempts to decode <paramref name="textBytes"/> using <paramref name="encoding"/> (<c>hex</c> or
    /// <c>base64</c>, whitespace ignored). Returns <c>false</c> with a reason for unknown encodings,
    /// non-UTF-8 text or malformed digits.
    /// </summary>
    public static bool TryDecode(byte[] textBytes, string encoding, out byte[] decoded, out string? reason)
    {
        ArgumentNullException.ThrowIfNull(textBytes);
        ArgumentNullException.ThrowIfNull(encoding);
        decoded = [];
        reason = null;
        string text;
        try
        {
            text = StrictUtf8.GetString(textBytes);
        }
        catch (DecoderFallbackException)
        {
            reason = "text is not valid UTF-8";
            return false;
        }

        try
        {
            switch (encoding.ToLowerInvariant())
            {
                case "hex":
                    decoded = HexLinesCodec.Decode(text);
                    return true;
                case "base64":
                    decoded = Base64LinesCodec.Decode(text);
                    return true;
                default:
                    reason = $"encoding '{encoding}' is not a text encoding";
                    return false;
            }
        }
        catch (FormatException exception)
        {
            reason = exception.Message;
            return false;
        }
    }
}
