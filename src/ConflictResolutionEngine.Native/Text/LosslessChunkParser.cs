namespace ConflictResolutionEngine.Native.Text;

/// <summary>
/// Lossless parser for REAPER chunk text: <c>&lt;TOKEN params…</c> chunks closed by <c>&gt;</c>,
/// <c>TOKEN params…</c> structs and verbatim raw lines. Parameters may be bare, <c>"…"</c> quoted or
/// <c>`…`</c> backtick-quoted. Unbalanced input throws <see cref="FormatException"/> naming the line.
/// </summary>
public static class LosslessChunkParser
{
    /// <summary>Parses chunk text into a lossless document.</summary>
    public static LosslessChunkDocument Parse(
        string text,
        string streamId,
        string formatId = LosslessChunkDocument.DefaultFormatId,
        string containerKind = LosslessChunkDocument.DefaultContainerKind)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentException.ThrowIfNullOrEmpty(streamId);
        var nodes = new Parser(text).ParseNodes();
        return new LosslessChunkDocument(streamId, text, nodes, formatId, containerKind);
    }

    private static bool IsWhitespace(char character)
    {
        return character is ' ' or '\t' or '\r';
    }

    private static int SkipWhitespace(string line, int index)
    {
        while (index < line.Length && (IsWhitespace(line[index]) || line[index] == '\uFEFF'))
        {
            index++;
        }

        return index;
    }

    private static bool IsTokenStart(char character)
    {
        return char.IsAsciiLetter(character) || character == '_';
    }

    private static bool IsTokenChar(char character)
    {
        return char.IsAsciiLetterOrDigit(character) || character == '_';
    }

    private static bool IsToken(string token)
    {
        if (token.Length == 0 || !IsTokenStart(token[0]))
        {
            return false;
        }

        foreach (var character in token)
        {
            if (!IsTokenChar(character))
            {
                return false;
            }
        }

        return true;
    }

    private sealed record HeaderInfo(
        string Token,
        List<string> Params,
        List<RppSpan> ParamSpans,
        RppSpan HeaderSpan,
        char? TrailingMarker);

    private sealed class OpenChunk
    {
        public OpenChunk(
            HeaderInfo header,
            int start,
            int lineNumber,
            string rawHeader,
            List<RppNode> children,
            List<RppNode> parentChildren)
        {
            Header = header;
            Start = start;
            LineNumber = lineNumber;
            RawHeader = rawHeader;
            Children = children;
            ParentChildren = parentChildren;
        }

        public HeaderInfo Header { get; }

        public string Token => Header.Token;

        public int Start { get; }

        public int LineNumber { get; }

        public string RawHeader { get; }

        public List<RppNode> Children { get; }

        public List<RppNode> ParentChildren { get; }

        public RppChunkNode Build(int end)
        {
            return new RppChunkNode(
                Header.Token,
                Header.Params,
                Header.HeaderSpan,
                Children,
                Start,
                end,
                RawHeader,
                Header.ParamSpans,
                Header.TrailingMarker);
        }
    }

    private sealed class Parser
    {
        private readonly string _text;
        private int _pos;
        private int _lineNumber;

        public Parser(string text)
        {
            _text = text;
        }

        public List<RppNode> ParseNodes()
        {
            var root = new List<RppNode>();
            var stack = new Stack<OpenChunk>();
            var current = root;
            while (_pos < _text.Length)
            {
                var line = ReadLine(out var lineStart, out var lineEnd);
                _lineNumber++;
                var contentStart = SkipWhitespace(line, 0);
                if (contentStart >= line.Length)
                {
                    current.Add(new RppRawLineNode(lineStart, lineEnd, line));
                    continue;
                }

                if (line[contentStart] == '>')
                {
                    if (SkipWhitespace(line, contentStart + 1) < line.Length)
                    {
                        current.Add(new RppRawLineNode(lineStart, lineEnd, line));
                        continue;
                    }

                    if (stack.Count == 0)
                    {
                        throw new FormatException($"Unexpected '>' at line {_lineNumber}.");
                    }

                    var open = stack.Pop();
                    current = open.ParentChildren;
                    current.Add(open.Build(lineEnd));
                    continue;
                }

                if (line[contentStart] == '<')
                {
                    var header = ParseHeader(line, lineStart, contentStart);
                    if (header is null)
                    {
                        current.Add(new RppRawLineNode(lineStart, lineEnd, line));
                        continue;
                    }

                    var children = new List<RppNode>();
                    stack.Push(new OpenChunk(header, lineStart, _lineNumber, line, children, current));
                    current = children;
                    continue;
                }

                var structure = TryParseStruct(line, lineStart, lineEnd);
                if (structure is not null)
                {
                    current.Add(structure);
                }
                else
                {
                    current.Add(new RppRawLineNode(lineStart, lineEnd, line));
                }
            }

            if (stack.Count > 0)
            {
                var open = stack.Peek();
                throw new FormatException($"Unterminated chunk '<{open.Token}>' opened at line {open.LineNumber}.");
            }

            return root;
        }

        private string ReadLine(out int lineStart, out int lineEnd)
        {
            lineStart = _pos;
            var newline = _text.IndexOf('\n', _pos);
            int contentEnd;
            if (newline < 0)
            {
                contentEnd = _text.Length;
                lineEnd = _text.Length;
            }
            else
            {
                contentEnd = newline;
                if (contentEnd > lineStart && _text[contentEnd - 1] == '\r')
                {
                    contentEnd--;
                }

                lineEnd = newline + 1;
            }

            var line = _text.Substring(lineStart, contentEnd - lineStart);
            _pos = lineEnd;
            return line;
        }

        private HeaderInfo? ParseHeader(string line, int lineStart, int contentStart)
        {
            var contentEnd = TrimEnd(line, line.Length);
            var tokenStart = contentStart + 1;
            var tokenEnd = tokenStart;
            while (tokenEnd < contentEnd && !IsWhitespace(line[tokenEnd]))
            {
                tokenEnd++;
            }

            var token = line.Substring(tokenStart, tokenEnd - tokenStart);
            if (!IsToken(token))
            {
                return null;
            }

            char? trailingMarker = null;
            var paramsEnd = contentEnd;
            if (paramsEnd > tokenEnd && (line[paramsEnd - 1] == '<' || line[paramsEnd - 1] == '+'))
            {
                if (paramsEnd - 1 == tokenEnd || IsWhitespace(line[paramsEnd - 2]))
                {
                    trailingMarker = line[paramsEnd - 1];
                    paramsEnd--;
                }
            }

            var parsed = ParseParams(line, lineStart, tokenEnd, paramsEnd, _lineNumber);
            return new HeaderInfo(
                token,
                parsed.Values,
                parsed.Spans,
                new RppSpan(lineStart, line.Length),
                trailingMarker);
        }

        private RppStructNode? TryParseStruct(string line, int lineStart, int lineEnd)
        {
            var contentEnd = TrimEnd(line, line.Length);
            var index = SkipWhitespace(line, 0);
            if (index >= contentEnd || !IsTokenStart(line[index]))
            {
                return null;
            }

            var tokenEnd = index + 1;
            while (tokenEnd < contentEnd && IsTokenChar(line[tokenEnd]))
            {
                tokenEnd++;
            }

            if (tokenEnd < contentEnd && !IsWhitespace(line[tokenEnd]))
            {
                return null;
            }

            var token = line.Substring(index, tokenEnd - index);
            var parsed = ParseParams(line, lineStart, tokenEnd, contentEnd, _lineNumber);
            return new RppStructNode(
                token,
                parsed.Values,
                parsed.Spans,
                lineStart,
                lineEnd,
                line,
                new RppSpan(lineStart + index, token.Length));
        }

        private static int TrimEnd(string line, int end)
        {
            while (end > 0 && IsWhitespace(line[end - 1]))
            {
                end--;
            }

            return end;
        }

        private static (List<string> Values, List<RppSpan> Spans) ParseParams(
            string line,
            int lineStart,
            int start,
            int end,
            int lineNumber)
        {
            var values = new List<string>();
            var spans = new List<RppSpan>();
            var position = start;
            while (position < end)
            {
                while (position < end && IsWhitespace(line[position]))
                {
                    position++;
                }

                if (position >= end)
                {
                    break;
                }

                var tokenStart = position;
                var first = line[position];
                if (first == '"' || first == '`')
                {
                    var quote = first;
                    position++;
                    var valueStart = position;
                    while (position < end && line[position] != quote)
                    {
                        position++;
                    }

                    if (position >= end)
                    {
                        throw new FormatException($"Unterminated '{quote}' quoted parameter at line {lineNumber}.");
                    }

                    values.Add(line.Substring(valueStart, position - valueStart));
                    position++;
                    spans.Add(new RppSpan(lineStart + tokenStart, position - tokenStart));
                }
                else
                {
                    while (position < end && !IsWhitespace(line[position]))
                    {
                        position++;
                    }

                    values.Add(line.Substring(tokenStart, position - tokenStart));
                    spans.Add(new RppSpan(lineStart + tokenStart, position - tokenStart));
                }
            }

            return (values, spans);
        }
    }
}
