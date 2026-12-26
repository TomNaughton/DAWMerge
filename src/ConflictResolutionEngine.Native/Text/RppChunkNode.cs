namespace ConflictResolutionEngine.Native.Text;

/// <summary>
/// A <c>&lt;TOKEN params…</c> … <c>&gt;</c> chunk. <see cref="RawHeader"/> is the exact header line
/// (including indentation and any trailing <c>&lt;</c> or <c>+</c> marker); <see cref="HeaderSpan"/>
/// covers it in the document text.
/// </summary>
public sealed class RppChunkNode : RppNode
{
    public RppChunkNode(
        string token,
        IReadOnlyList<string> headerParams,
        RppSpan headerSpan,
        IReadOnlyList<RppNode> children,
        int start,
        int end,
        string rawHeader,
        IReadOnlyList<RppSpan>? headerParamSpans = null,
        char? trailingMarker = null)
        : base(start, end)
    {
        ArgumentNullException.ThrowIfNull(token);
        ArgumentNullException.ThrowIfNull(headerParams);
        ArgumentNullException.ThrowIfNull(children);
        ArgumentNullException.ThrowIfNull(rawHeader);
        Token = token;
        HeaderParams = headerParams;
        HeaderSpan = headerSpan;
        Children = children;
        RawHeader = rawHeader;
        HeaderParamSpans = headerParamSpans ?? [];
        TrailingMarker = trailingMarker;
    }

    public string Token { get; }

    public IReadOnlyList<string> HeaderParams { get; }

    /// <summary>Spans of the header parameters, in order; each span covers the raw token including quotes.</summary>
    public IReadOnlyList<RppSpan> HeaderParamSpans { get; }

    /// <summary>Span of the header line (<see cref="RawHeader"/>) in the document text.</summary>
    public RppSpan HeaderSpan { get; }

    public IReadOnlyList<RppNode> Children { get; }

    /// <summary>Exact header line without its line terminator.</summary>
    public string RawHeader { get; }

    /// <summary>The trailing <c>&lt;</c> or <c>+</c> header marker when present.</summary>
    public char? TrailingMarker { get; }

    public bool HasTrailingMarker => TrailingMarker.HasValue;

    /// <summary>Child chunks in document order.</summary>
    public IEnumerable<RppChunkNode> ChildChunks
    {
        get
        {
            foreach (var child in Children)
            {
                if (child is RppChunkNode chunk)
                {
                    yield return chunk;
                }
            }
        }
    }

    /// <summary>Child structs in document order.</summary>
    public IEnumerable<RppStructNode> ChildStructs
    {
        get
        {
            foreach (var child in Children)
            {
                if (child is RppStructNode structure)
                {
                    yield return structure;
                }
            }
        }
    }

    /// <summary>First direct child struct with the given token, or <c>null</c>.</summary>
    public RppStructNode? FindStruct(string token)
    {
        ArgumentNullException.ThrowIfNull(token);
        foreach (var child in Children)
        {
            if (child is RppStructNode structure && string.Equals(structure.Token, token, StringComparison.Ordinal))
            {
                return structure;
            }
        }

        return null;
    }
}
