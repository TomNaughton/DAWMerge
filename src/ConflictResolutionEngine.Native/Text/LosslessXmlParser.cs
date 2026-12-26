using System.Text;

namespace ConflictResolutionEngine.Native.Text;

/// <summary>
/// Hand-written lossless XML scanner. It preserves every byte of the source text through spans,
/// never resolves DTDs or external entities, skips <c>&lt;!DOCTYPE …&gt;</c> as an opaque token and
/// rejects <c>&lt;!ENTITY</c> declarations and unknown named entities.
/// </summary>
public static class LosslessXmlParser
{
    /// <summary>Parses <paramref name="text"/> into a lossless document with exactly one root element.</summary>
    public static LosslessXmlDocument Parse(
        string text,
        string streamId,
        string formatId = LosslessXmlDocument.DefaultFormatId,
        string containerKind = LosslessXmlDocument.DefaultContainerKind)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentException.ThrowIfNullOrEmpty(streamId);
        var root = new ParserState(text).ParseDocument();
        return new LosslessXmlDocument(streamId, text, root, formatId, containerKind);
    }

    /// <summary>
    /// Decodes the five predefined XML entities plus numeric character references (<c>&amp;#NN;</c> and
    /// <c>&amp;#xHH;</c>). Unknown or malformed references throw <see cref="FormatException"/> naming the offset.
    /// </summary>
    public static string DecodeEntities(string raw, int offset = 0)
    {
        ArgumentNullException.ThrowIfNull(raw);
        return DecodeEntities(raw, offset, nameof(raw));
    }

    private static string DecodeEntities(string raw, int offset, string paramName)
    {
        ArgumentNullException.ThrowIfNull(raw, paramName);
        var amp = raw.IndexOf('&', StringComparison.Ordinal);
        if (amp < 0)
        {
            return raw;
        }

        var builder = new StringBuilder(raw.Length);
        var cursor = 0;
        while (amp >= 0)
        {
            builder.Append(raw, cursor, amp - cursor);
            var semicolon = raw.IndexOf(';', amp + 1);
            if (semicolon < 0)
            {
                throw new FormatException($"Unterminated entity reference at offset {offset + amp}.");
            }

            var entity = raw.Substring(amp + 1, semicolon - amp - 1);
            builder.Append(DecodeEntity(entity, offset + amp));
            cursor = semicolon + 1;
            amp = raw.IndexOf('&', cursor);
        }

        builder.Append(raw, cursor, raw.Length - cursor);
        return builder.ToString();
    }

    private static string DecodeEntity(string entity, int offset)
    {
        switch (entity)
        {
            case "amp":
                return "&";
            case "lt":
                return "<";
            case "gt":
                return ">";
            case "quot":
                return "\"";
            case "apos":
                return "'";
            default:
                break;
        }

        if (entity.Length >= 2 && entity[0] == '#')
        {
            return DecodeCharacterReference(entity, offset);
        }

        throw new FormatException($"Unknown entity reference '&{entity};' at offset {offset}.");
    }

    private static string DecodeCharacterReference(string entity, int offset)
    {
        var value = 0;
        if (entity[1] == 'x')
        {
            if (entity.Length == 2)
            {
                throw new FormatException($"Invalid character reference '&{entity};' at offset {offset}.");
            }

            for (var index = 2; index < entity.Length; index++)
            {
                var digit = HexValue(entity[index]);
                if (digit < 0)
                {
                    throw new FormatException($"Invalid character reference '&{entity};' at offset {offset}.");
                }

                value = (value * 16) + digit;
                if (value > 0x10FFFF)
                {
                    throw new FormatException($"Character reference '&{entity};' at offset {offset} is out of range.");
                }
            }
        }
        else
        {
            for (var index = 1; index < entity.Length; index++)
            {
                var character = entity[index];
                if (character < '0' || character > '9')
                {
                    throw new FormatException($"Invalid character reference '&{entity};' at offset {offset}.");
                }

                value = (value * 10) + (character - '0');
                if (value > 0x10FFFF)
                {
                    throw new FormatException($"Character reference '&{entity};' at offset {offset} is out of range.");
                }
            }
        }

        if (value == 0 || (value >= 0xD800 && value <= 0xDFFF))
        {
            throw new FormatException($"Character reference '&{entity};' at offset {offset} is not a valid XML character.");
        }

        return char.ConvertFromUtf32(value);
    }

    private static int HexValue(char character)
    {
        if (character >= '0' && character <= '9')
        {
            return character - '0';
        }

        if (character >= 'a' && character <= 'f')
        {
            return character - 'a' + 10;
        }

        if (character >= 'A' && character <= 'F')
        {
            return character - 'A' + 10;
        }

        return -1;
    }

    private static bool IsXmlWhitespace(char character)
    {
        return character is ' ' or '\t' or '\r' or '\n';
    }

    private sealed class ParserState
    {
        private readonly string _text;
        private int _pos;

        public ParserState(string text)
        {
            _text = text;
        }

        public XmlElementNode ParseDocument()
        {
            XmlElementNode? root = null;
            while (_pos < _text.Length)
            {
                if (_text[_pos] != '<')
                {
                    var start = _pos;
                    var next = _text.IndexOf('<', _pos);
                    if (next < 0)
                    {
                        next = _text.Length;
                    }

                    ValidatePrologText(_text.AsSpan(start, next - start), start);
                    _pos = next;
                    continue;
                }

                if (StartsWith("<!--"))
                {
                    ParseComment();
                    continue;
                }

                if (StartsWith("<?"))
                {
                    ParseProcessingInstruction();
                    continue;
                }

                if (StartsWith("<![CDATA["))
                {
                    throw Error("CDATA section is not allowed outside the root element.", _pos);
                }

                if (StartsWith("<!DOCTYPE"))
                {
                    if (root is not null)
                    {
                        throw Error("DOCTYPE is only allowed before the root element.", _pos);
                    }

                    SkipDoctype();
                    continue;
                }

                if (StartsWith("<!"))
                {
                    throw Error("DTD declarations are not supported.", _pos);
                }

                if (StartsWith("</"))
                {
                    throw Error("Unexpected closing tag.", _pos);
                }

                if (root is not null)
                {
                    throw Error("XML document has more than one root element.", _pos);
                }

                root = ParseElement();
            }

            return root ?? throw new FormatException("XML document does not contain a root element.");
        }

        private static void ValidatePrologText(ReadOnlySpan<char> text, int offset)
        {
            for (var index = 0; index < text.Length; index++)
            {
                var character = text[index];
                if (character == '\uFEFF' || IsXmlWhitespace(character))
                {
                    continue;
                }

                throw new FormatException($"Unexpected text outside the root element at offset {offset + index}.");
            }
        }

        private XmlElementNode ParseElement()
        {
            var start = _pos;
            _pos++;
            var name = ReadName();
            if (name.Length == 0)
            {
                throw Error("Element name is required.", _pos);
            }

            var attributes = new List<XmlAttributeNode>();
            var seenAttributes = new HashSet<string>(StringComparer.Ordinal);
            while (true)
            {
                SkipWhitespace();
                if (_pos >= _text.Length)
                {
                    throw Error($"Element '<{name}>' is not terminated.", start);
                }

                var character = _text[_pos];
                if (character == '/')
                {
                    if (_pos + 1 >= _text.Length || _text[_pos + 1] != '>')
                    {
                        throw Error($"Malformed self-closing tag for '<{name}>'.", _pos);
                    }

                    var selfClosingEnd = _pos + 2;
                    _pos = selfClosingEnd;
                    return new XmlElementNode(
                        name,
                        attributes.ToArray(),
                        [],
                        start,
                        selfClosingEnd,
                        selfClosingEnd,
                        selfClosingEnd,
                        isSelfClosing: true);
                }

                if (character == '>')
                {
                    _pos++;
                    break;
                }

                attributes.Add(ParseAttribute(name, seenAttributes));
            }

            return ParseContent(name, start, contentStart: _pos, attributes, new List<XmlNode>());
        }

        private XmlElementNode ParseContent(
            string name,
            int start,
            int contentStart,
            List<XmlAttributeNode> attributes,
            List<XmlNode> children)
        {
            while (true)
            {
                if (_pos >= _text.Length)
                {
                    throw Error($"Element '<{name}>' is not terminated.", start);
                }

                if (_text[_pos] != '<')
                {
                    var next = _text.IndexOf('<', _pos);
                    if (next < 0)
                    {
                        throw Error($"Element '<{name}>' is not terminated.", start);
                    }

                    var textStart = _pos;
                    var raw = _text.Substring(textStart, next - textStart);
                    var decoded = DecodeEntities(raw, textStart, nameof(raw));
                    children.Add(new XmlTextNode(raw, decoded, textStart, next));
                    _pos = next;
                    continue;
                }

                if (StartsWith("<!--"))
                {
                    children.Add(ParseComment());
                    continue;
                }

                if (StartsWith("<![CDATA["))
                {
                    children.Add(ParseCData());
                    continue;
                }

                if (StartsWith("<?"))
                {
                    children.Add(ParseProcessingInstruction());
                    continue;
                }

                if (StartsWith("</"))
                {
                    return FinishElement(name, start, contentStart, attributes, children);
                }

                if (StartsWith("<!"))
                {
                    throw Error("DTD declarations are not supported inside element content.", _pos);
                }

                children.Add(ParseElement());
            }
        }

        private XmlElementNode FinishElement(
            string name,
            int start,
            int contentStart,
            List<XmlAttributeNode> attributes,
            List<XmlNode> children)
        {
            var contentEnd = _pos;
            var closeStart = _pos;
            _pos += 2;
            var closeName = ReadName();
            SkipWhitespace();
            if (_pos >= _text.Length || _text[_pos] != '>')
            {
                throw Error($"Closing tag '</{closeName}>' is not terminated.", closeStart);
            }

            if (!string.Equals(closeName, name, StringComparison.Ordinal))
            {
                throw Error($"Closing tag '</{closeName}>' does not match '<{name}>'.", closeStart);
            }

            _pos++;
            return new XmlElementNode(
                name,
                attributes.ToArray(),
                children.ToArray(),
                start,
                _pos,
                contentStart,
                contentEnd,
                isSelfClosing: false);
        }

        private XmlAttributeNode ParseAttribute(string elementName, HashSet<string> seenAttributes)
        {
            var attributeStart = _pos;
            var name = ReadName();
            if (name.Length == 0)
            {
                throw Error($"Attribute name expected in '<{elementName}>'.", _pos);
            }

            if (!seenAttributes.Add(name))
            {
                throw Error($"Duplicate attribute '{name}' on '<{elementName}>'.", attributeStart);
            }

            SkipWhitespace();
            if (_pos >= _text.Length || _text[_pos] != '=')
            {
                throw Error($"Attribute '{name}' is missing '='.", _pos);
            }

            _pos++;
            SkipWhitespace();
            if (_pos >= _text.Length)
            {
                throw Error($"Attribute '{name}' value is not terminated.", _pos);
            }

            var quote = _text[_pos];
            if (quote != '"' && quote != '\'')
            {
                throw Error($"Attribute '{name}' value must be quoted.", _pos);
            }

            _pos++;
            var valueStart = _pos;
            var close = _text.IndexOf(quote, _pos);
            if (close < 0)
            {
                throw Error($"Attribute '{name}' value is not terminated.", valueStart);
            }

            var rawValue = _text.Substring(valueStart, close - valueStart);
            var lessThan = rawValue.IndexOf('<', StringComparison.Ordinal);
            if (lessThan >= 0)
            {
                throw Error($"Attribute '{name}' value must not contain '<'.", valueStart + lessThan);
            }

            var decoded = DecodeEntities(rawValue, valueStart, nameof(rawValue));
            _pos = close + 1;
            return new XmlAttributeNode(name, decoded, rawValue, valueStart, rawValue.Length, quote);
        }

        private XmlCommentNode ParseComment()
        {
            var start = _pos;
            var close = _text.IndexOf("-->", _pos + 4, StringComparison.Ordinal);
            if (close < 0)
            {
                throw Error("Comment is not terminated.", start);
            }

            var end = close + 3;
            var raw = _text.Substring(start, end - start);
            var content = _text.Substring(start + 4, close - start - 4);
            _pos = end;
            return new XmlCommentNode(raw, content, start, end);
        }

        private XmlCDataNode ParseCData()
        {
            var start = _pos;
            var close = _text.IndexOf("]]>", _pos + 9, StringComparison.Ordinal);
            if (close < 0)
            {
                throw Error("CDATA section is not terminated.", start);
            }

            var end = close + 3;
            var raw = _text.Substring(start, end - start);
            var content = _text.Substring(start + 9, close - start - 9);
            _pos = end;
            return new XmlCDataNode(raw, content, start, end);
        }

        private XmlProcessingInstructionNode ParseProcessingInstruction()
        {
            var start = _pos;
            var close = _text.IndexOf("?>", _pos + 2, StringComparison.Ordinal);
            if (close < 0)
            {
                throw Error("Processing instruction is not terminated.", start);
            }

            var end = close + 2;
            var body = _text.Substring(start + 2, close - start - 2);
            var targetLength = 0;
            while (targetLength < body.Length && !IsXmlWhitespace(body[targetLength]))
            {
                targetLength++;
            }

            if (targetLength == 0)
            {
                throw Error("Processing instruction target is required.", start);
            }

            var target = body.Substring(0, targetLength);
            var data = body.Substring(targetLength).Trim();
            var raw = _text.Substring(start, end - start);
            _pos = end;
            return new XmlProcessingInstructionNode(raw, target, data, start, end);
        }

        private void SkipDoctype()
        {
            var start = _pos;
            _pos += "<!DOCTYPE".Length;
            var depth = 0;
            var quote = '\0';
            while (_pos < _text.Length)
            {
                var character = _text[_pos];
                if (quote != '\0')
                {
                    if (character == quote)
                    {
                        quote = '\0';
                    }

                    _pos++;
                    continue;
                }

                if (character == '"' || character == '\'')
                {
                    quote = character;
                    _pos++;
                    continue;
                }

                if (depth > 0 && character == '<' && StartsWith("<!ENTITY"))
                {
                    throw Error("ENTITY declarations are not supported.", _pos);
                }

                if (character == '[')
                {
                    depth++;
                    _pos++;
                    continue;
                }

                if (character == ']')
                {
                    if (depth == 0)
                    {
                        throw Error("Unexpected ']' inside DOCTYPE.", _pos);
                    }

                    depth--;
                    _pos++;
                    continue;
                }

                if (character == '>' && depth == 0)
                {
                    _pos++;
                    return;
                }

                _pos++;
            }

            throw Error("DOCTYPE declaration is not terminated.", start);
        }

        private string ReadName()
        {
            var start = _pos;
            if (_pos >= _text.Length || !IsNameStart(_text[_pos]))
            {
                return string.Empty;
            }

            _pos++;
            while (_pos < _text.Length && IsNameCharacter(_text[_pos]))
            {
                _pos++;
            }

            return _text.Substring(start, _pos - start);
        }

        private void SkipWhitespace()
        {
            while (_pos < _text.Length && IsXmlWhitespace(_text[_pos]))
            {
                _pos++;
            }
        }

        private bool StartsWith(string token)
        {
            return _pos + token.Length <= _text.Length
                && string.CompareOrdinal(_text, _pos, token, 0, token.Length) == 0;
        }

        private static bool IsNameStart(char character)
        {
            return char.IsLetter(character) || character == '_' || character == ':' || character >= 0x80;
        }

        private static bool IsNameCharacter(char character)
        {
            return IsNameStart(character) || char.IsDigit(character) || character == '-' || character == '.';
        }

        private static FormatException Error(string message, int offset)
        {
            return new FormatException($"{message} (offset {offset}).");
        }
    }
}
