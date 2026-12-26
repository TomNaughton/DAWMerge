namespace ConflictResolutionEngine.Native.Text;

/// <summary>Base type of the lossless REAPER chunk syntax tree nodes.</summary>
public abstract class RppNode
{
    protected RppNode(int start, int end)
    {
        Start = start;
        End = end;
    }

    /// <summary>Index of the first character of the node's first line (including leading indentation).</summary>
    public int Start { get; }

    /// <summary>Index one past the line terminator of the node's last line (or the end of the text).</summary>
    public int End { get; }
}

/// <summary>A line that was not recognised as a chunk header, closing line or struct; kept verbatim.</summary>
public sealed class RppRawLineNode : RppNode
{
    public RppRawLineNode(int start, int end, string rawLine)
        : base(start, end)
    {
        ArgumentNullException.ThrowIfNull(rawLine);
        RawLine = rawLine;
    }

    /// <summary>The line content without its terminator.</summary>
    public string RawLine { get; }
}
