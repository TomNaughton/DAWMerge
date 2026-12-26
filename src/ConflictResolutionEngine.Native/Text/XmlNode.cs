namespace ConflictResolutionEngine.Native.Text;

/// <summary>Base type of the lossless XML syntax tree nodes. <see cref="Start"/> and <see cref="End"/> are UTF-16 indices into the stream text.</summary>
public abstract class XmlNode
{
    protected XmlNode(int start, int end)
    {
        Start = start;
        End = end;
    }

    /// <summary>Index of the first character of the node.</summary>
    public int Start { get; }

    /// <summary>Index one past the last character of the node.</summary>
    public int End { get; }

    /// <summary>Length of the raw node text.</summary>
    public int Length => End - Start;
}

/// <summary>A raw text run between markup. <see cref="Text"/> is the entity-decoded value; <see cref="Raw"/> is verbatim.</summary>
public sealed class XmlTextNode : XmlNode
{
    public XmlTextNode(string raw, string text, int start, int end)
        : base(start, end)
    {
        Raw = raw;
        Text = text;
    }

    public string Raw { get; }

    public string Text { get; }
}

/// <summary>A CDATA section. <see cref="Raw"/> includes the <c>&lt;![CDATA[</c> and <c>]]&gt;</c> delimiters.</summary>
public sealed class XmlCDataNode : XmlNode
{
    public XmlCDataNode(string raw, string content, int start, int end)
        : base(start, end)
    {
        Raw = raw;
        Content = content;
    }

    public string Raw { get; }

    public string Content { get; }
}

/// <summary>A comment. <see cref="Raw"/> includes the <c>&lt;!--</c> and <c>--&gt;</c> delimiters.</summary>
public sealed class XmlCommentNode : XmlNode
{
    public XmlCommentNode(string raw, string content, int start, int end)
        : base(start, end)
    {
        Raw = raw;
        Content = content;
    }

    public string Raw { get; }

    public string Content { get; }
}

/// <summary>A processing instruction. <see cref="Raw"/> includes <c>&lt;?</c> and <c>?&gt;</c>.</summary>
public sealed class XmlProcessingInstructionNode : XmlNode
{
    public XmlProcessingInstructionNode(string raw, string target, string data, int start, int end)
        : base(start, end)
    {
        Raw = raw;
        Target = target;
        Data = data;
    }

    public string Raw { get; }

    public string Target { get; }

    public string Data { get; }
}

/// <summary>A <c>&lt;!DOCTYPE …&gt;</c> declaration kept as an opaque token (never resolved, never expanded).</summary>
public sealed class XmlDoctypeNode : XmlNode
{
    public XmlDoctypeNode(string raw, int start, int end)
        : base(start, end)
    {
        Raw = raw;
    }

    public string Raw { get; }
}
