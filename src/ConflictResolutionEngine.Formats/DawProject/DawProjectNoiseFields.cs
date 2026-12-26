namespace ConflictResolutionEngine.Formats.DawProject;

/// <summary>
/// DAWproject UI/view state that hosts rewrite as a side effect of opening and saving a project.
/// Noise attributes and elements are never lifted into fields and are dropped from
/// <see cref="DawProjectNativeDigest"/> canonicalisation, so editing any of them changes neither the
/// graph nor any native digest.
/// </summary>
public static class DawProjectNoiseFields
{
    /// <summary>Attribute names that are treated as noise on any element.</summary>
    public static IReadOnlyList<string> AttributeNames { get; } =
    [
        "lomId",
        "isExpanded",
        "isFolded",
        "viewState",
        "selected",
        "uiZoom",
        "scrollX",
        "scrollY",
        "uiScale",
        "selection",
    ];

    /// <summary>Element names whose whole subtree is treated as noise.</summary>
    public static IReadOnlyList<string> ElementNames { get; } =
    [
        "LomId",
        "ViewState",
        "Selection",
    ];

    private static readonly HashSet<string> AttributeSet = new(AttributeNames, StringComparer.Ordinal);

    private static readonly HashSet<string> ElementSet = new(ElementNames, StringComparer.Ordinal);

    /// <summary>True when <paramref name="attributeName"/> is a noise attribute that must be ignored.</summary>
    public static bool IsNoiseAttribute(string attributeName)
    {
        ArgumentNullException.ThrowIfNull(attributeName);
        return AttributeSet.Contains(attributeName);
    }

    /// <summary>True when <paramref name="elementName"/> is a noise element that must be ignored.</summary>
    public static bool IsNoiseElement(string elementName)
    {
        ArgumentNullException.ThrowIfNull(elementName);
        return ElementSet.Contains(elementName);
    }
}
