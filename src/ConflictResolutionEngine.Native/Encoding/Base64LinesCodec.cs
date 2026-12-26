using System.Text;

namespace ConflictResolutionEngine.Native.Codecs;

/// <summary>Base64 text codec (REAPER plugin chunk payloads): wrapped lines, whitespace ignored on decode.</summary>
public static class Base64LinesCodec
{
    public const int DefaultLineWidth = 76;

    /// <summary>Decodes base64 text from one or more lines, ignoring all whitespace.</summary>
    public static byte[] Decode(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return Decode([text]);
    }

    /// <summary>Decodes base64 text from lines, ignoring all whitespace. Invalid characters or bad lengths throw <see cref="FormatException"/>.</summary>
    public static byte[] Decode(IEnumerable<string> lines)
    {
        ArgumentNullException.ThrowIfNull(lines);
        var builder = new StringBuilder();
        foreach (var line in lines)
        {
            if (line is null)
            {
                throw new ArgumentException("Base64 lines must not be null.", nameof(lines));
            }

            foreach (var character in line)
            {
                if (char.IsWhiteSpace(character))
                {
                    continue;
                }

                if (!IsBase64Character(character))
                {
                    throw new FormatException($"Base64 text contains invalid character '{character}'.");
                }

                builder.Append(character);
            }
        }

        if ((builder.Length & 3) != 0)
        {
            throw new FormatException("Base64 text length is not a multiple of 4.");
        }

        return builder.Length == 0 ? [] : Convert.FromBase64String(builder.ToString());
    }

    /// <summary>
    /// Encodes bytes as base64, wrapping every <paramref name="lineWidth"/> characters onto a new line
    /// prefixed with <paramref name="indent"/> (lines joined by <c>\n</c>, no trailing newline).
    /// </summary>
    public static string Encode(byte[] data, int lineWidth = DefaultLineWidth, string indent = "")
    {
        ArgumentNullException.ThrowIfNull(data);
        ArgumentNullException.ThrowIfNull(indent);
        if (lineWidth <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(lineWidth), lineWidth, "Line width must be positive.");
        }

        if (data.Length == 0)
        {
            return string.Empty;
        }

        var base64 = Convert.ToBase64String(data);
        if (base64.Length <= lineWidth)
        {
            return indent + base64;
        }

        var builder = new StringBuilder(base64.Length + 16);
        for (var offset = 0; offset < base64.Length; offset += lineWidth)
        {
            if (offset > 0)
            {
                builder.Append('\n');
            }

            builder.Append(indent);
            builder.Append(base64, offset, Math.Min(lineWidth, base64.Length - offset));
        }

        return builder.ToString();
    }

    private static bool IsBase64Character(char character)
    {
        return (character >= 'A' && character <= 'Z')
            || (character >= 'a' && character <= 'z')
            || (character >= '0' && character <= '9')
            || character == '+'
            || character == '/'
            || character == '=';
    }
}
