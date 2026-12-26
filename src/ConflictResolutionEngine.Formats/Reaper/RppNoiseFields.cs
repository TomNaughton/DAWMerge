namespace ConflictResolutionEngine.Formats.Reaper;

/// <summary>
/// REAPER UI/session state structs that are rewritten as a side effect of opening/saving a project.
/// Noise tokens are never lifted into fields and are dropped from <see cref="RppNativeDigest"/>
/// canonicalisation, so editing them changes neither the graph nor any native digest. The per-point
/// <c>selected</c> flag of envelope <c>PT</c> structs is masked separately
/// (<see cref="PtSelectedParamIndex"/>).
/// </summary>
public static class RppNoiseFields
{
    /// <summary>Index of the <c>selected</c> flag parameter on envelope <c>PT</c> structs.</summary>
    public const int PtSelectedParamIndex = 4;

    /// <summary>Exact struct tokens that are treated as noise.</summary>
    public static IReadOnlyList<string> Names { get; } =
    [
        "WNDRECT",
        "LASTSEL",
        "DOCKED",
        "SHOW",
        "LANEHEIGHT",
        "FLOATPOS",
        "SELECTION",
        "SCROLL",
        "CURSOR",
        "VU",
        "REC",
    ];

    /// <summary>Struct-token prefixes that are treated as noise (<c>RENDER_*</c>, <c>RECORD_*</c>).</summary>
    public static IReadOnlyList<string> Prefixes { get; } = ["RENDER_", "RECORD_"];

    private static readonly HashSet<string> NameSet = new(Names, StringComparer.Ordinal);

    /// <summary>True when <paramref name="token"/> is a noise struct token or noise prefix match.</summary>
    public static bool IsNoise(string token)
    {
        ArgumentNullException.ThrowIfNull(token);
        if (NameSet.Contains(token))
        {
            return true;
        }

        foreach (var prefix in Prefixes)
        {
            if (token.StartsWith(prefix, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }
}
