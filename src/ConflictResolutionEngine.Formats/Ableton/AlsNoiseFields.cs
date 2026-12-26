namespace ConflictResolutionEngine.Formats.Ableton;

/// <summary>
/// Noise element names that Live rewrites as a side effect of opening/saving a set. They are never
/// lifted into fields and are dropped from <see cref="AlsNativeDigest"/> canonicalisation, so
/// editing any of them changes neither the graph nor any native digest.
/// </summary>
public static class AlsNoiseFields
{
    public static IReadOnlyList<string> Names { get; } =
    [
        "LomId",
        "LomIdView",
        "IsExpanded",
        "BreakoutIsExpanded",
        "ViewData",
        "LastSelectedTimeableIndex",
        "LastSelectedClipEnvelopeIndex",
        "ShouldShowPresetName",
        "IsFolded",
        "ScrollerTimePreserver",
        "TimeSelection",
        "NoteEditorFoldInZoom",
        "NoteEditorFoldInScroll",
        "NoteEditorFoldOutZoom",
        "NoteEditorFoldOutScroll",
        "NoteEditorFoldScaleZoom",
        "NoteEditorFoldScaleScroll",
        "NoteSpellingPreference",
        "AccidentalSpellingPreference",
        "PreferFlatRootNote",
        "GridIntervalPixel",
        "WinPosX",
        "WinPosY",
        "SelectedDevice",
        "SelectedEnvelope",
        "ClipEnvelopeChooserViewState",
        "LastPresetRef",
        "IsContentSelectedInDocument",
        "PreferredContentViewMode",
        "SelectedToolPanel",
        "MpeEnabled",
        "MpeSettings",
        "PowerMacroControlIndex",
        "PowerMacroMappingRange",
        "ParameterSettings",
    ];

    private static readonly HashSet<string> NameSet = new(Names, StringComparer.Ordinal);

    /// <summary>True when <paramref name="elementName"/> is a noise element that must be ignored.</summary>
    public static bool IsNoise(string elementName)
    {
        ArgumentNullException.ThrowIfNull(elementName);
        return NameSet.Contains(elementName);
    }

    /// <summary>
    /// True when any segment of a slash-separated relative element path (ignoring <c>[n]</c>
    /// selectors) is a noise element name.
    /// </summary>
    public static bool IsNoisePath(string relativePath)
    {
        ArgumentNullException.ThrowIfNull(relativePath);
        if (relativePath.Length == 0)
        {
            return false;
        }

        foreach (var segment in relativePath.Split('/'))
        {
            if (segment.Length == 0)
            {
                continue;
            }

            var bracket = segment.IndexOf('[');
            var name = bracket >= 0 ? segment[..bracket] : segment;
            if (NameSet.Contains(name))
            {
                return true;
            }
        }

        return false;
    }
}
