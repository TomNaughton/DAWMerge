using System.Text;
using ConflictResolutionEngine.Core.Abstractions;
using ConflictResolutionEngine.Native.Codecs;
using ConflictResolutionEngine.Native.Text;

namespace ConflictResolutionEngine.Formats.Reaper;

/// <summary>
/// Extracted base64 payload of a REAPER plugin chunk. <see cref="PayloadStart"/> and
/// <see cref="PayloadLength"/> cover the payload region of the document text (from the start of the
/// first payload line's indentation through the last payload line's line terminator).
/// </summary>
public sealed record RppPluginBlob(
    byte[] Bytes,
    int LineWidth,
    string Indent,
    int PayloadStart,
    int PayloadLength);

/// <summary>
/// Reads and rewrites the base64 state payload carried by REAPER plugin chunks
/// (<c>&lt;VST</c>/<c>&lt;CLAP</c>/<c>&lt;JS</c>/<c>&lt;AU</c>/<c>&lt;DX</c>). The header is the plugin
/// chunk header line; the payload is every following raw line up to the closing <c>&gt;</c>, each
/// matching <c>^[A-Za-z0-9+/=]+$</c> with a length that is a multiple of four. The bytes are never
/// interpreted.
/// </summary>
public static class RppPluginChunkCodec
{
    /// <summary>
    /// Attempts to read the payload. Returns <c>false</c> (never throws) when the chunk has no raw
    /// payload lines or any payload line is not clean base64.
    /// </summary>
    public static bool TryExtract(RppChunkNode chunk, out RppPluginBlob? blob)
    {
        ArgumentNullException.ThrowIfNull(chunk);
        blob = null;
        if (chunk.Children.Count == 0)
        {
            return false;
        }

        var rawLines = new List<RppNode>(chunk.Children.Count);
        var rawTexts = new List<string>(chunk.Children.Count);
        var payloadLines = new List<string>(chunk.Children.Count);
        foreach (var child in chunk.Children)
        {
            var rawLine = child switch
            {
                RppRawLineNode raw => raw.RawLine,
                RppStructNode structure => structure.RawLine,
                _ => null,
            };
            if (rawLine is null)
            {
                return false;
            }

            var trimmed = rawLine.Trim();
            if (!IsBase64Line(trimmed))
            {
                return false;
            }

            rawLines.Add(child);
            rawTexts.Add(rawLine);
            payloadLines.Add(trimmed);
        }

        byte[] bytes;
        try
        {
            bytes = Base64LinesCodec.Decode(payloadLines);
        }
        catch (FormatException)
        {
            return false;
        }

        var first = rawLines[0];
        var firstTrimmed = payloadLines[0];
        var firstRawLine = rawTexts[0];
        var indentLength = firstRawLine.IndexOf(firstTrimmed, StringComparison.Ordinal);
        var indent = indentLength > 0 ? firstRawLine[..indentLength] : string.Empty;
        var lineWidth = firstTrimmed.Length;
        var payloadStart = first.Start;
        var payloadLength = rawLines[^1].End - first.Start;
        blob = new RppPluginBlob(bytes, lineWidth, indent, payloadStart, payloadLength);
        return true;
    }

    /// <summary>Reads the payload or throws <see cref="FormatException"/> when it is not clean base64.</summary>
    public static RppPluginBlob ExtractBlob(RppChunkNode chunk)
    {
        ArgumentNullException.ThrowIfNull(chunk);
        return TryExtract(chunk, out var blob) && blob is not null
            ? blob
            : throw new FormatException($"Plugin chunk '<{chunk.Token}>' has no parsable base64 payload.");
    }

    /// <summary>True for a non-empty base64 token whose length is a multiple of four.</summary>
    public static bool IsBase64Line(string line)
    {
        ArgumentNullException.ThrowIfNull(line);
        if (line.Length == 0 || (line.Length & 3) != 0)
        {
            return false;
        }

        foreach (var character in line)
        {
            var valid = (character >= 'A' && character <= 'Z')
                || (character >= 'a' && character <= 'z')
                || (character >= '0' && character <= '9')
                || character == '+'
                || character == '/'
                || character == '=';
            if (!valid)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Builds the splice that rewrites the chunk's payload to <paramref name="bytes"/> at the
    /// detected line width, indentation and line ending. When the decoded payload already equals
    /// <paramref name="bytes"/> the original payload text is reproduced byte for byte.
    /// </summary>
    public static TextSplice RewriteBlob(RppChunkNode chunk, byte[] bytes)
    {
        ArgumentNullException.ThrowIfNull(chunk);
        ArgumentNullException.ThrowIfNull(bytes);
        var blob = ExtractBlob(chunk);
        var rawLines = new RppNode[chunk.Children.Count];
        var rawTexts = new string[chunk.Children.Count];
        for (var index = 0; index < chunk.Children.Count; index++)
        {
            var child = chunk.Children[index];
            rawLines[index] = child;
            rawTexts[index] = child switch
            {
                RppRawLineNode raw => raw.RawLine,
                RppStructNode structure => structure.RawLine,
                _ => throw new FormatException($"Plugin chunk '<{chunk.Token}>' has a non-text child."),
            };
        }

        if (blob.Bytes.AsSpan().SequenceEqual(bytes))
        {
            var original = new StringBuilder();
            for (var index = 0; index < rawLines.Length; index++)
            {
                original.Append(rawTexts[index]).Append(InferLineEnding(rawLines[index], rawTexts[index]));
            }

            return new TextSplice(RppCodec.StreamId, blob.PayloadStart, blob.PayloadLength, original.ToString());
        }

        var eol = DetectLineEnding(rawLines, rawTexts);
        var encoded = Base64LinesCodec.Encode(bytes, blob.LineWidth, blob.Indent);
        var replacement = encoded.Replace("\n", eol, StringComparison.Ordinal);
        if (HasTerminator(rawLines[^1], rawTexts[^1]))
        {
            replacement += eol;
        }

        return new TextSplice(RppCodec.StreamId, blob.PayloadStart, blob.PayloadLength, replacement);
    }

    private static bool HasTerminator(RppNode node, string rawLine)
    {
        return (node.End - node.Start - rawLine.Length) > 0;
    }

    private static string InferLineEnding(RppNode node, string rawLine)
    {
        var extra = node.End - node.Start - rawLine.Length;
        return extra >= 2 ? "\r\n" : extra == 1 ? "\n" : string.Empty;
    }

    private static string DetectLineEnding(RppNode[] lines, string[] rawTexts)
    {
        for (var index = 0; index < lines.Length; index++)
        {
            var extra = lines[index].End - lines[index].Start - rawTexts[index].Length;
            if (extra >= 2)
            {
                return "\r\n";
            }

            if (extra == 1)
            {
                return "\n";
            }
        }

        return "\n";
    }
}
