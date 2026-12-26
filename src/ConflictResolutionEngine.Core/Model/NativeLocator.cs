namespace ConflictResolutionEngine.Core.Model;

/// <summary>
/// Points at a location inside a native document. <see cref="NodePath"/> is the adapter's
/// structural path (for example an XML child-element index path such as <c>0/12/3</c>).
/// <see cref="Attribute"/> names the attribute when the field lives on an attribute; otherwise the
/// locator addresses an element's text. <see cref="Start"/> and <see cref="Length"/> are optional
/// character offsets within the stream, and are negative when unknown.
/// </summary>
public sealed record NativeLocator(
    string StreamId,
    string NodePath,
    string? Attribute = null,
    int Start = -1,
    int Length = -1);
