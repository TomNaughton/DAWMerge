using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using ConflictResolutionEngine.Core.Model;

namespace ConflictResolutionEngine.PluginState.Text;

/// <summary>Flags mirroring the documented CLAP parameter flags; text codecs set <see cref="None"/>.</summary>
[SuppressMessage("Naming", "CA1711:Identifiers should not have incorrect suffix", Justification = "Plan-defined mirror of the CLAP parameter flag set; the type is a flags enum, not a collection.")]
[Flags]
public enum ParameterFlags
{
    None = 0,
    Stepped = 1 << 0,
    Periodic = 1 << 1,
    Hidden = 1 << 2,
    ReadOnly = 1 << 3,
    Bypass = 1 << 4,
    Modulatable = 1 << 5,
    PerNote = 1 << 6,
}

/// <summary>
/// One flattened plugin parameter value: a stable <see cref="Id"/>, optional <see cref="Module"/> and
/// <see cref="Name"/>, the numeric forms (<see cref="Normalized"/> and <see cref="Plain"/>) and the
/// invariant <see cref="Display"/> text.
/// </summary>
public sealed record PluginParameterValue(
    string Id,
    string? Module,
    string? Name,
    double? Normalized,
    double? Plain,
    string Display,
    ParameterFlags Flags = ParameterFlags.None);

/// <summary>One requested change to a flattened parameter: the id plus the new numeric value and display text.</summary>
public sealed record ParameterEdit(string Id, double? Normalized, string? Display = null);

/// <summary>
/// The flattened parameter map of one plugin-state payload as produced by an
/// <see cref="IParameterMapCodec"/>: method name, ordered parameters, whether the map covers the whole
/// payload and the SHA-256 hash of the decoded payload.
/// </summary>
public sealed record ParameterSnapshot(
    string Method,
    IReadOnlyList<PluginParameterValue> Parameters,
    bool IsComplete,
    ContentHash BlobHash);

/// <summary>
/// Shared equivalence rules for plugin parameters: a value counts as changed when the numeric
/// difference exceeds <c>max(1e-9, 1e-7 * max(|a|, |b|))</c> or the display text differs.
/// </summary>
internal static class ParameterSnapshotComparer
{
    public const double AbsoluteTolerance = 1e-9;
    public const double RelativeTolerance = 1e-7;

    /// <summary>The numeric form of a value (<see cref="PluginParameterValue.Normalized"/>, falling back to <see cref="PluginParameterValue.Plain"/>).</summary>
    public static double? Numeric(PluginParameterValue? value)
    {
        return value is null ? null : value.Normalized ?? value.Plain;
    }

    /// <summary>Formats a number in the invariant round-trip form used for display text.</summary>
    public static string FormatNumber(double value)
    {
        return value.ToString("R", CultureInfo.InvariantCulture);
    }

    /// <summary>True when two parameter values are equivalent within the documented tolerance and display equality.</summary>
    public static bool ValuesEquivalent(PluginParameterValue? left, PluginParameterValue? right)
    {
        if (left is null || right is null)
        {
            return left is null && right is null;
        }

        if (!string.Equals(left.Display, right.Display, StringComparison.Ordinal))
        {
            return false;
        }

        var a = Numeric(left);
        var b = Numeric(right);
        if (a is null || b is null)
        {
            return a is null && b is null;
        }

        if (double.IsNaN(a.Value) || double.IsNaN(b.Value))
        {
            return double.IsNaN(a.Value) && double.IsNaN(b.Value);
        }

        if (double.IsInfinity(a.Value) || double.IsInfinity(b.Value))
        {
            return a.Value.Equals(b.Value);
        }

        var tolerance = Math.Max(AbsoluteTolerance, RelativeTolerance * Math.Max(Math.Abs(a.Value), Math.Abs(b.Value)));
        return Math.Abs(a.Value - b.Value) <= tolerance;
    }

    /// <summary>True when <paramref name="actual"/> matches a list of expected merged parameters (same ids, order and tolerance).</summary>
    public static bool Matches(ParameterSnapshot actual, IReadOnlyList<PluginParameterValue> expected)
    {
        ArgumentNullException.ThrowIfNull(actual);
        ArgumentNullException.ThrowIfNull(expected);
        if (actual.Parameters.Count != expected.Count)
        {
            return false;
        }

        for (var index = 0; index < expected.Count; index++)
        {
            var expectedValue = expected[index];
            var actualValue = actual.Parameters[index];
            if (!string.Equals(expectedValue.Id, actualValue.Id, StringComparison.Ordinal)
                || !ValuesEquivalent(actualValue, expectedValue))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Builds the expected parameter value for an edit so codecs can verify their own round trip.</summary>
    public static PluginParameterValue ExpectedFromEdit(ParameterEdit edit)
    {
        ArgumentNullException.ThrowIfNull(edit);
        var display = edit.Display
            ?? (edit.Normalized is { } numeric ? FormatNumber(numeric) : "null");
        return new PluginParameterValue(edit.Id, null, null, edit.Normalized, edit.Normalized, display);
    }
}
