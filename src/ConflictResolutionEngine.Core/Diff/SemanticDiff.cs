using System.Globalization;
using ConflictResolutionEngine.Core.Model;

namespace ConflictResolutionEngine.Core.Diff;

/// <summary>
/// Result of <see cref="SemanticDiffer.Diff"/>: the ordered entity changes plus their summary.
/// Deterministic property order makes the record safe for JSON source generation.
/// </summary>
public sealed record SemanticDiff(
    string FormatId,
    IReadOnlyList<EntityChange> Changes,
    DiffSummary Summary)
{
    public bool HasChanges => Changes.Count > 0;
}

/// <summary>
/// Deterministic human-readable field value formatting shared by diff display strings and the text
/// projection. Examples: <c>-6.0 dB (raw 0.501187)</c>, <c>"Drums"</c>,
/// <c>blob sha256:ab12… (12345 bytes, hex)</c>.
/// </summary>
public static class FieldValueDisplay
{
    public static string? Format(FieldValue? value)
    {
        if (value is null)
        {
            return null;
        }

        return value switch
        {
            NullFieldValue => "null",
            BoolFieldValue boolean => boolean.Value ? "true" : "false",
            NumberFieldValue number => FormatNumber(number),
            TextFieldValue text => "\"" + text.Value.Replace("\"", "\\\"", StringComparison.Ordinal) + "\"",
            EnumFieldValue enumeration => enumeration.Name ?? enumeration.Code.ToString(CultureInfo.InvariantCulture),
            ReferenceFieldValue reference => reference.Target.ToString(),
            BlobFieldValue blob => FormatBlob(blob),
            _ => value.ToString() ?? string.Empty,
        };
    }

    private static string FormatNumber(NumberFieldValue number)
    {
        if (number.Unit == ValueUnit.LinearGain)
        {
            var decibels = number.Value > 0.0 ? 20.0 * Math.Log10(number.Value) : double.NegativeInfinity;
            var decibelsText = double.IsNegativeInfinity(decibels)
                ? "-inf"
                : decibels.ToString("0.0", CultureInfo.InvariantCulture);
            return string.Create(CultureInfo.InvariantCulture, $"{decibelsText} dB (raw {number.Raw})");
        }

        var suffix = number.Unit switch
        {
            ValueUnit.Decibels => "dB",
            ValueUnit.Beats => "beats",
            ValueUnit.Seconds => "s",
            ValueUnit.Hertz => "Hz",
            ValueUnit.Percent => "%",
            ValueUnit.Semitones => "st",
            ValueUnit.MidiPitch => "midi",
            ValueUnit.Tempo => "bpm",
            ValueUnit.Ratio => "ratio",
            _ => string.Empty,
        };
        return suffix.Length == 0
            ? number.Raw
            : string.Create(CultureInfo.InvariantCulture, $"{number.Raw} {suffix}");
    }

    private static string FormatBlob(BlobFieldValue blob)
    {
        return string.Create(
            CultureInfo.InvariantCulture,
            $"blob sha256:{blob.Hash.ShortHex}… ({blob.Length} bytes, {blob.NativeEncoding})");
    }
}
