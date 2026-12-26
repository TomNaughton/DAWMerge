namespace ConflictResolutionEngine.Core.Abstractions;

/// <summary>
/// Where a newly imported child node is inserted into a parent node: the character offset in the
/// stream and the whitespace string to emit so the inserted node matches its siblings' indentation.
/// Adapters supply their own sibling starts and append offset; the line/indentation arithmetic is
/// shared.
/// </summary>
public sealed record NativeInsertionPoint(int Offset, string Indentation)
{
    /// <summary>
    /// Resolves an insertion point for child number <paramref name="childIndex"/> among
    /// <paramref name="siblingStarts"/> (node start offsets in document order).
    /// <paramref name="appendOffset"/> is where a new last child is inserted (for example the start
    /// of the parent's closing tag line); <paramref name="fallbackIndentation"/> is used when the
    /// target sibling has no dedicated indentation.
    /// </summary>
    public static NativeInsertionPoint Resolve(
        string streamText,
        IReadOnlyList<int> siblingStarts,
        int childIndex,
        int appendOffset,
        string fallbackIndentation)
    {
        ArgumentNullException.ThrowIfNull(streamText);
        ArgumentNullException.ThrowIfNull(siblingStarts);
        ArgumentNullException.ThrowIfNull(fallbackIndentation);
        if (childIndex >= 0 && childIndex < siblingStarts.Count)
        {
            var target = siblingStarts[childIndex];
            var lineStart = LineStartOf(streamText, target);
            if (lineStart >= 0 && IsWhitespace(streamText, lineStart, target))
            {
                return new NativeInsertionPoint(lineStart, streamText[lineStart..target]);
            }

            return new NativeInsertionPoint(target, fallbackIndentation);
        }

        var offset = Math.Clamp(appendOffset, 0, streamText.Length);
        var appendLineStart = LineStartOf(streamText, offset);
        if (appendLineStart >= 0 && IsWhitespace(streamText, appendLineStart, offset))
        {
            return new NativeInsertionPoint(appendLineStart, streamText[appendLineStart..offset]);
        }

        return new NativeInsertionPoint(offset, fallbackIndentation);
    }

    private static int LineStartOf(string text, int offset)
    {
        if (offset < 0 || offset > text.Length)
        {
            return -1;
        }

        var index = offset;
        while (index > 0 && text[index - 1] != '\n')
        {
            index--;
        }

        return index;
    }

    private static bool IsWhitespace(string text, int start, int end)
    {
        for (var index = start; index < end; index++)
        {
            if (text[index] is not (' ' or '\t' or '\r' or '\n'))
            {
                return false;
            }
        }

        return true;
    }
}