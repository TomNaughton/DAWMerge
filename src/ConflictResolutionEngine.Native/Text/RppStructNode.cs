namespace ConflictResolutionEngine.Native.Text;

/// <summary>
/// A <c>TOKEN params…</c> struct line. <see cref="Params"/> holds decoded values (quotes stripped);
/// <see cref="ParamSpans"/> point at the raw tokens including any quotes or backticks.
/// </summary>
public sealed class RppStructNode : RppNode
{
    public RppStructNode(
        string token,
        IReadOnlyList<string> paramValues,
        IReadOnlyList<RppSpan> paramSpans,
        int start,
        int end,
        string rawLine,
        RppSpan tokenSpan = default)
        : base(start, end)
    {
        ArgumentNullException.ThrowIfNull(token);
        ArgumentNullException.ThrowIfNull(paramValues);
        ArgumentNullException.ThrowIfNull(paramSpans);
        ArgumentNullException.ThrowIfNull(rawLine);
        Token = token;
        Params = paramValues;
        ParamSpans = paramSpans;
        RawLine = rawLine;
        TokenSpan = tokenSpan;
    }

    public string Token { get; }

    public IReadOnlyList<string> Params { get; }

    public IReadOnlyList<RppSpan> ParamSpans { get; }

    /// <summary>Span of the token in the document text.</summary>
    public RppSpan TokenSpan { get; }

    /// <summary>Exact line content without its line terminator.</summary>
    public string RawLine { get; }
}
