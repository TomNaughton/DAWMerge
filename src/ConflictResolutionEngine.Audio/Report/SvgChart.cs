using System.Globalization;
using System.Text;
using ConflictResolutionEngine.Audio.Analysis;

namespace ConflictResolutionEngine.Audio.Report;

/// <summary>
/// Deterministic inline SVG charts for the offline report. The markup carries no namespace
/// declaration (HTML5 inline SVG needs none), no script, no style sheet reference and no external
/// URL, so a report stays playable and readable with network access switched off.
/// </summary>
public static class SvgChart
{
    private const double MaxDeltaDb = 12.0;

    /// <summary>
    /// Bar chart of the per-band energy difference (candidate minus reference, dB) around a zero
    /// line. Inactive bands are skipped; when nothing is measurable the chart says so.
    /// </summary>
    public static string BandEnergy(SpectrumResult? spectrum, int width = 480, int height = 168)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(width, 80);
        ArgumentOutOfRangeException.ThrowIfLessThan(height, 60);
        var active = new List<BandEnergy>();
        if (spectrum is not null)
        {
            foreach (var band in spectrum.Bands)
            {
                if (band.Active && !double.IsNaN(band.DeltaDb) && !double.IsInfinity(band.DeltaDb))
                {
                    active.Add(band);
                }
            }
        }

        var builder = new StringBuilder();
        builder.Append(string.Create(
            CultureInfo.InvariantCulture,
            $"<svg class=\"chart\" viewBox=\"0 0 {width} {height}\" role=\"img\" aria-label=\"Band energy difference per frequency band\" preserveAspectRatio=\"xMinYMin meet\">"));
        if (active.Count == 0)
        {
            builder.Append(string.Create(
                CultureInfo.InvariantCulture,
                $"<text x=\"12\" y=\"{height / 2}\" class=\"chart-empty\">no band energy measurements</text>"));
            builder.Append("</svg>");
            return builder.ToString();
        }

        const double left = 12.0;
        const double right = 12.0;
        const double top = 18.0;
        const double bottom = 30.0;
        var plotWidth = width - left - right;
        var plotHeight = height - top - bottom;
        var midY = top + (plotHeight / 2.0);
        var slot = plotWidth / active.Count;
        var barWidth = Math.Min(slot * 0.6, 42.0);
        var scale = (plotHeight / 2.0) / MaxDeltaDb;

        builder.Append(string.Create(
            CultureInfo.InvariantCulture,
            $"<line class=\"axis\" x1=\"{F(left)}\" y1=\"{F(midY)}\" x2=\"{F(width - right)}\" y2=\"{F(midY)}\"/>"));
        for (var index = 0; index < active.Count; index++)
        {
            var band = active[index];
            var delta = Math.Clamp(band.DeltaDb, -MaxDeltaDb, MaxDeltaDb);
            var magnitude = Math.Abs(delta) * scale;
            var x = left + (index * slot) + ((slot - barWidth) / 2.0);
            var y = delta >= 0.0 ? midY - magnitude : midY;
            var cssClass = delta >= 0.0 ? "bar-up" : "bar-down";
            builder.Append(string.Create(
                CultureInfo.InvariantCulture,
                $"<rect class=\"{cssClass}\" x=\"{F(x)}\" y=\"{F(y)}\" width=\"{F(barWidth)}\" height=\"{F(Math.Max(magnitude, 0.5))}\"><title>{E(band.Name)}: {F(band.DeltaDb)} dB</title></rect>"));
            var labelX = left + (index * slot) + (slot / 2.0);
            builder.Append(string.Create(
                CultureInfo.InvariantCulture,
                $"<text class=\"label\" text-anchor=\"middle\" x=\"{F(labelX)}\" y=\"{F(height - 10)}\">{E(band.Name)}</text>"));
        }

        builder.Append("</svg>");
        return builder.ToString();
    }

    private static string F(double value)
    {
        return value.ToString("0.##", CultureInfo.InvariantCulture);
    }

    private static string E(string text)
    {
        return text
            .Replace("&", "&amp;", StringComparison.Ordinal)
            .Replace("<", "&lt;", StringComparison.Ordinal)
            .Replace(">", "&gt;", StringComparison.Ordinal)
            .Replace("\"", "&quot;", StringComparison.Ordinal);
    }
}
