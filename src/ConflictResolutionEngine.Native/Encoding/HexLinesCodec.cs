using System.Text;

namespace ConflictResolutionEngine.Native.Codecs;

/// <summary>Hex text codec: upper-case hex, fixed-width wrapped lines.</summary>
public static class HexLinesCodec
{
    public const int DefaultWrapChars = 48;

    /// <summary>Decodes hex text, ignoring all whitespace. Invalid characters or odd digit counts throw <see cref="FormatException"/>.</summary>
    public static byte[] Decode(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var digits = new StringBuilder(text.Length);
        foreach (var character in text)
        {
            if (char.IsWhiteSpace(character))
            {
                continue;
            }

            if (!IsHexDigit(character))
            {
                throw new FormatException($"Hex text contains invalid character '{character}'.");
            }

            digits.Append(character);
        }

        if ((digits.Length & 1) != 0)
        {
            throw new FormatException("Hex text has an odd number of digits.");
        }

        return digits.Length == 0 ? [] : Convert.FromHexString(digits.ToString());
    }

    /// <summary>
    /// Encodes bytes as upper-case hex, wrapping every <paramref name="wrapChars"/> hex characters onto a
    /// new line prefixed with <paramref name="indent"/> (lines joined by <c>\n</c>, no trailing newline).
    /// </summary>
    public static string Encode(byte[] data, int wrapChars = DefaultWrapChars, string indent = "")
    {
        ArgumentNullException.ThrowIfNull(data);
        ArgumentNullException.ThrowIfNull(indent);
        if (wrapChars <= 0 || (wrapChars & 1) != 0)
        {
            throw new ArgumentOutOfRangeException(nameof(wrapChars), wrapChars, "Wrap width must be a positive even number of hex characters.");
        }

        if (data.Length == 0)
        {
            return string.Empty;
        }

        var hex = Convert.ToHexString(data);
        if (hex.Length <= wrapChars)
        {
            return indent + hex;
        }

        var builder = new StringBuilder(hex.Length + 16);
        for (var offset = 0; offset < hex.Length; offset += wrapChars)
        {
            if (offset > 0)
            {
                builder.Append('\n');
            }

            builder.Append(indent);
            builder.Append(hex, offset, Math.Min(wrapChars, hex.Length - offset));
        }

        return builder.ToString();
    }

    private static bool IsHexDigit(char character)
    {
        return (character >= '0' && character <= '9')
            || (character >= 'a' && character <= 'f')
            || (character >= 'A' && character <= 'F');
    }
}
