namespace ConflictResolutionEngine.Native.Text;

/// <summary>
/// A lossless XML element node. <see cref="Start"/> is the index of <c>&lt;</c> and <see cref="End"/> is the
/// index past the closing <c>&gt;</c>. <see cref="ContentStart"/>/<see cref="ContentEnd"/> delimit the inner
/// content (for self-closing tags both equal <see cref="XmlNode.End"/>).
/// </summary>
public sealed class XmlElementNode : XmlNode
{
    public XmlElementNode(
        string name,
        IReadOnlyList<XmlAttributeNode> attributes,
        IReadOnlyList<XmlNode> children,
        int start,
        int end,
        int contentStart,
        int contentEnd,
        bool isSelfClosing)
        : base(start, end)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(attributes);
        ArgumentNullException.ThrowIfNull(children);
        Name = name;
        Attributes = attributes;
        Children = children;
        ContentStart = contentStart;
        ContentEnd = contentEnd;
        IsSelfClosing = isSelfClosing;
    }

    public string Name { get; }

    public IReadOnlyList<XmlAttributeNode> Attributes { get; }

    public IReadOnlyList<XmlNode> Children { get; }

    public int ContentStart { get; }

    public int ContentEnd { get; }

    public bool IsSelfClosing { get; }

    /// <summary>Child nodes that are elements, in document order (text, comments and PIs are skipped).</summary>
    public IEnumerable<XmlElementNode> ChildElements
    {
        get
        {
            foreach (var child in Children)
            {
                if (child is XmlElementNode element)
                {
                    yield return element;
                }
            }
        }
    }

    public XmlAttributeNode? FindAttribute(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        foreach (var attribute in Attributes)
        {
            if (string.Equals(attribute.Name, name, StringComparison.Ordinal))
            {
                return attribute;
            }
        }

        return null;
    }

    public string? GetAttribute(string name)
    {
        return FindAttribute(name)?.Value;
    }

    /// <summary>Returns the span of the raw attribute value inside the stream text.</summary>
    public bool TryGetAttributeSpan(string name, out int valueStart, out int valueLength)
    {
        var attribute = FindAttribute(name);
        if (attribute is null)
        {
            valueStart = 0;
            valueLength = 0;
            return false;
        }

        valueStart = attribute.ValueStart;
        valueLength = attribute.ValueLength;
        return true;
    }
}
