using System.Globalization;
using ConflictResolutionEngine.Native.Text;

namespace ConflictResolutionEngine.Formats.DawProject;

/// <summary>
/// Indexes element nodes of a DAWproject <c>project.xml</c> tree by reference: child-element index
/// paths (compatible with <see cref="LosslessXmlDocument.TryFindByIndexPath"/>), parents and
/// pre-order descendants.
/// </summary>
internal sealed class DawProjectXmlIndex
{
    private readonly Dictionary<XmlElementNode, string> _paths = [];
    private readonly Dictionary<XmlElementNode, XmlElementNode?> _parents = [];

    public DawProjectXmlIndex(XmlElementNode root)
    {
        ArgumentNullException.ThrowIfNull(root);
        _paths[root] = string.Empty;
        _parents[root] = null;
        Visit(root, string.Empty);
    }

    public string PathOf(XmlElementNode element)
    {
        return _paths.TryGetValue(element, out var path)
            ? path
            : throw new InvalidOperationException($"Element '{element.Name}' is not part of the indexed document.");
    }

    public XmlElementNode? ParentOf(XmlElementNode element)
    {
        return _parents.TryGetValue(element, out var parent) ? parent : null;
    }

    public XmlElementNode? Ancestor(XmlElementNode element, string name)
    {
        var current = ParentOf(element);
        while (current is not null)
        {
            if (string.Equals(current.Name, name, StringComparison.Ordinal))
            {
                return current;
            }

            current = ParentOf(current);
        }

        return null;
    }

    public static IEnumerable<XmlElementNode> Descendants(XmlElementNode root)
    {
        foreach (var child in root.ChildElements)
        {
            yield return child;
            foreach (var descendant in Descendants(child))
            {
                yield return descendant;
            }
        }
    }

    public static XmlElementNode? FirstChild(XmlElementNode parent, string name)
    {
        ArgumentNullException.ThrowIfNull(parent);
        foreach (var child in parent.ChildElements)
        {
            if (string.Equals(child.Name, name, StringComparison.Ordinal))
            {
                return child;
            }
        }

        return null;
    }

    public static XmlElementNode? FirstDescendant(XmlElementNode root, string name)
    {
        foreach (var descendant in Descendants(root))
        {
            if (string.Equals(descendant.Name, name, StringComparison.Ordinal))
            {
                return descendant;
            }
        }

        return null;
    }

    private void Visit(XmlElementNode parent, string parentPath)
    {
        var index = 0;
        foreach (var child in parent.ChildElements)
        {
            var indexText = index.ToString(CultureInfo.InvariantCulture);
            var path = parentPath.Length == 0 ? indexText : parentPath + "/" + indexText;
            _paths[child] = path;
            _parents[child] = parent;
            Visit(child, path);
            index++;
        }
    }
}
