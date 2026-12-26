using System.Globalization;
using ConflictResolutionEngine.Core.Model;

namespace ConflictResolutionEngine.Audio.Stems;

/// <summary>
/// Deterministic identifier of one stem: <c>st-</c> plus the first 10 hex characters of
/// SHA-256 over <c>projectPath|revision|trackKey|scope|start|duration</c> (project path with
/// <c>/</c> separators, seconds with invariant dotted formatting).
/// </summary>
public static class StemKey
{
    public const string Prefix = "st-";
    public const int HexLength = 10;

    public static string Compute(
        string projectPath,
        ContentHash revision,
        string trackKey,
        StemScope scope,
        double startSeconds,
        double durationSeconds)
    {
        ArgumentException.ThrowIfNullOrEmpty(projectPath);
        ArgumentException.ThrowIfNullOrEmpty(trackKey);
        var material = string.Join(
            "|",
            projectPath.Replace('\\', '/'),
            revision.ToString(),
            trackKey,
            scope.ToToken(),
            FormatSeconds(startSeconds),
            FormatSeconds(durationSeconds));
        return Prefix + ContentHash.OfString(material).ToString()[..HexLength];
    }

    /// <summary>Invariant, round-trippable formatting so <c>0</c> and <c>0.0</c> hash identically.</summary>
    public static string FormatSeconds(double seconds)
    {
        return Math.Round(seconds, 6).ToString("0.######", CultureInfo.InvariantCulture);
    }
}
