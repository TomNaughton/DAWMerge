using System.Globalization;
using System.Text;
using System.Text.Json;
using ConflictResolutionEngine.Audio.Json;
using ConflictResolutionEngine.Core.State;
using ConflictResolutionEngine.Native.Io;

namespace ConflictResolutionEngine.Audio.Report;

/// <summary>How the report writer embeds or links audio snippets.</summary>
public sealed record HtmlReportOptions
{
    /// <summary>Embed snippets as <c>data:</c> URIs (the report stays a single offline file).</summary>
    public bool EmbedAudio { get; init; } = true;

    /// <summary>Maximum number of snippets embedded as data URIs; later snippets become links.</summary>
    public int MaxEmbeddedSnippets { get; init; } = 8;

    public static HtmlReportOptions Default { get; } = new();
}

/// <summary>
/// Writes the single-file offline HTML report: inline CSS, a strict
/// <c>Content-Security-Policy default-src 'none'</c> meta tag, no scripts and no external URLs.
/// Audio snippets are embedded as <c>data:audio/wav;base64,…</c> URIs while the embed budget lasts
/// and fall back to relative links afterwards. The model JSON is carried in a non-executable
/// <c>&lt;script id="dawmerge-report" type="application/json"&gt;</c> block with <c>&lt;/</c>
/// sequences escaped.
/// </summary>
public static class HtmlReportWriter
{
    public const string ContentSecurityPolicy = "default-src 'none'; style-src 'unsafe-inline'; media-src data:";
    public const string ModelScriptId = "dawmerge-report";

    public static string Write(
        AcousticReportModel model,
        IReadOnlyList<ReportSnippet> snippets,
        string path,
        HtmlReportOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentException.ThrowIfNullOrEmpty(path);
        var html = Render(model, snippets, options);
        AtomicFile.WriteAllText(path, html);
        return path;
    }

    public static string Render(
        AcousticReportModel model,
        IReadOnlyList<ReportSnippet> snippets,
        HtmlReportOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(snippets);
        options ??= HtmlReportOptions.Default;
        var effective = AttachSnippets(model, snippets, options);
        var builder = new StringBuilder(8192);
        builder.Append("<!DOCTYPE html>\n<html lang=\"en\">\n<head>\n");
        builder.Append("<meta charset=\"utf-8\">\n");
        builder.Append("<meta http-equiv=\"Content-Security-Policy\" content=\"");
        builder.Append(ContentSecurityPolicy);
        builder.Append("\">\n");
        builder.Append("<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">\n");
        builder.Append("<title>dawmerge report — ");
        builder.Append(E(effective.ProjectPath));
        builder.Append(" — ");
        builder.Append(E(effective.StateId));
        builder.Append("</title>\n<style>\n");
        builder.Append(Styles);
        builder.Append("</style>\n</head>\n<body>\n<main>\n");
        AppendHeader(builder, effective);
        AppendConflicts(builder, effective);
        AppendScopes(builder, effective);
        AppendNotes(builder, effective);
        builder.Append("</main>\n");
        AppendModelScript(builder, effective);
        builder.Append("</body>\n</html>\n");
        return builder.ToString();
    }

    private static AcousticReportModel AttachSnippets(
        AcousticReportModel model,
        IReadOnlyList<ReportSnippet> snippets,
        HtmlReportOptions options)
    {
        if (snippets.Count == 0)
        {
            return model;
        }

        var entries = SnippetEmbedder.BuildEntries(snippets, options.EmbedAudio, options.MaxEmbeddedSnippets);
        return model with { Snippets = entries };
    }

    private static void AppendHeader(StringBuilder builder, AcousticReportModel model)
    {
        builder.Append("<header class=\"report-header\">\n<h1>dawmerge merge report</h1>\n<p class=\"verdict ");
        builder.Append(VerdictClass(model.Verdict));
        builder.Append("\">Verdict: <strong>");
        builder.Append(E(VerdictText(model.Verdict)));
        builder.Append("</strong></p>\n<dl class=\"meta\">\n");
        AppendMeta(builder, "Project", model.ProjectPath);
        AppendMeta(builder, "State", model.StateId);
        AppendMeta(builder, "Tool version", model.ToolVersion);
        AppendMeta(builder, "Generated", model.GeneratedAtUtc.ToString("yyyy-MM-dd HH:mm:ss 'UTC'", CultureInfo.InvariantCulture));
        builder.Append("</dl>\n</header>\n");
    }

    private static void AppendConflicts(StringBuilder builder, AcousticReportModel model)
    {
        builder.Append("<section class=\"conflicts\">\n<h2>Conflicts</h2>\n");
        if (model.Conflicts.Count == 0)
        {
            builder.Append("<p class=\"muted\">No conflicts recorded.</p>\n</section>\n");
            return;
        }

        builder.Append("<table class=\"conflicts\">\n<thead><tr>");
        builder.Append("<th>Id</th><th>Kind</th><th>Path</th><th>Field</th><th>Options</th><th>Resolution</th>");
        builder.Append("</tr></thead>\n<tbody>\n");
        foreach (var conflict in model.Conflicts)
        {
            builder.Append("<tr>");
            Cell(builder, conflict.Id);
            Cell(builder, conflict.Kind);
            Cell(builder, conflict.Path);
            Cell(builder, conflict.Field ?? "—");
            Cell(builder, conflict.Options.Count == 0 ? "—" : string.Join(", ", conflict.Options));
            Cell(builder, conflict.Resolution ?? "unresolved");
            builder.Append("</tr>\n");
        }

        builder.Append("</tbody>\n</table>\n</section>\n");
    }

    private static void AppendScopes(StringBuilder builder, AcousticReportModel model)
    {
        builder.Append("<section class=\"scopes\">\n<h2>Acoustic scopes</h2>\n");
        if (model.Scopes.Count == 0)
        {
            builder.Append("<p class=\"muted\">No acoustic scopes were verified for this state.</p>\n");
        }

        foreach (var scope in model.Scopes)
        {
            AppendScope(builder, scope, model.Snippets);
        }

        AppendUnscopedSnippets(builder, model);
        builder.Append("</section>\n");
    }

    /// <summary>
    /// Snippets whose scope id has no scope card (for example snippets stored before verification
    /// ran) are still playable: each scope id gets its own card with its players.
    /// </summary>
    private static void AppendUnscopedSnippets(StringBuilder builder, AcousticReportModel model)
    {
        var known = new HashSet<string>(StringComparer.Ordinal);
        foreach (var scope in model.Scopes)
        {
            known.Add(scope.ScopeId);
        }

        var order = new List<string>();
        foreach (var snippet in model.Snippets)
        {
            if (!known.Contains(snippet.ScopeId) && !order.Contains(snippet.ScopeId))
            {
                order.Add(snippet.ScopeId);
            }
        }

        foreach (var scopeId in order)
        {
            builder.Append("<article class=\"scope\">\n<h3>Snippets ");
            builder.Append(E(scopeId));
            builder.Append("</h3>\n");
            AppendSnippetPlayers(builder, scopeId, model.Snippets);
            builder.Append("</article>\n");
        }
    }

    private static void AppendScope(
        StringBuilder builder,
        AcousticScopeResult scope,
        IReadOnlyList<AcousticSnippetEntry> snippets)
    {
        builder.Append("<article class=\"scope\">\n<h3>Scope ");
        builder.Append(E(scope.ScopeId));
        builder.Append("</h3>\n<dl class=\"meta\">\n");
        AppendMeta(builder, "Track", scope.Track);
        if (scope.ConflictId is not null)
        {
            AppendMeta(builder, "Conflict", scope.ConflictId);
        }

        AppendMeta(builder, "Window", FormatWindow(scope.Window));
        AppendMeta(builder, "Classification", scope.Classification.ToString());
        builder.Append("</dl>\n");
        AppendMetricsTable(builder, scope.Sides);
        AppendSnippetPlayers(builder, scope.ScopeId, snippets);
        builder.Append("<figure class=\"chart\">\n");
        builder.Append(SvgChart.BandEnergy(scope.Spectrum));
        builder.Append("<figcaption>Band energy difference (candidate − reference)</figcaption>\n</figure>\n");
        AppendStringList(builder, "Reasons", scope.Reasons);
        AppendStringList(builder, "Findings", scope.Findings);
        builder.Append("</article>\n");
    }

    private static void AppendMetricsTable(StringBuilder builder, IReadOnlyList<AcousticSideMetrics> sides)
    {
        builder.Append("<table class=\"metrics\">\n<thead><tr>");
        builder.Append("<th>Side</th><th>Source</th><th>Residual (dBFS)</th><th>LUFS</th>");
        builder.Append("<th>True peak (dBTP)</th><th>Classification</th>");
        builder.Append("</tr></thead>\n<tbody>\n");
        foreach (var side in sides)
        {
            builder.Append("<tr>");
            Cell(builder, side.Side);
            Cell(builder, side.Source ?? (side.Available ? "unknown" : "no audio"));
            Cell(builder, FormatMeasurement(side.ResidualRmsDbfs, "0.0"));
            Cell(builder, FormatMeasurement(side.LoudnessLufs, "0.0"));
            Cell(builder, FormatMeasurement(side.TruePeakDbtp, "0.0"));
            Cell(builder, side.Classification?.ToString() ?? "—");
            builder.Append("</tr>\n");
        }

        builder.Append("</tbody>\n</table>\n");
    }

    private static void AppendSnippetPlayers(
        StringBuilder builder,
        string scopeId,
        IReadOnlyList<AcousticSnippetEntry> snippets)
    {
        var hasSnippets = false;
        foreach (var snippet in snippets)
        {
            if (!string.Equals(snippet.ScopeId, scopeId, StringComparison.Ordinal))
            {
                continue;
            }

            if (!hasSnippets)
            {
                builder.Append("<div class=\"snippets\">\n");
                hasSnippets = true;
            }

            builder.Append("<figure class=\"snippet\">\n<figcaption>");
            builder.Append(E(snippet.Side));
            builder.Append("</figcaption>\n");
            if (snippet.DataUri is { } dataUri)
            {
                builder.Append("<audio controls preload=\"none\" src=\"");
                builder.Append(dataUri);
                builder.Append("\"></audio>\n");
            }
            else
            {
                builder.Append("<a href=\"snippets/");
                builder.Append(E(snippet.File));
                builder.Append("\">snippets/");
                builder.Append(E(snippet.File));
                builder.Append("</a>\n");
            }

            builder.Append("</figure>\n");
        }

        if (hasSnippets)
        {
            builder.Append("</div>\n");
        }
    }

    private static void AppendStringList(StringBuilder builder, string title, IReadOnlyList<string> items)
    {
        if (items.Count == 0)
        {
            return;
        }

        builder.Append("<div class=\"list\">\n<h4>");
        builder.Append(E(title));
        builder.Append("</h4>\n<ul>\n");
        foreach (var item in items)
        {
            builder.Append("<li>");
            builder.Append(E(item));
            builder.Append("</li>\n");
        }

        builder.Append("</ul>\n</div>\n");
    }

    private static void AppendNotes(StringBuilder builder, AcousticReportModel model)
    {
        builder.Append("<section class=\"notes\">\n<h2>Notes</h2>\n");
        if (model.Notes.Count == 0)
        {
            builder.Append("<p class=\"muted\">No notes.</p>\n</section>\n");
            return;
        }

        builder.Append("<ul>\n");
        foreach (var note in model.Notes)
        {
            builder.Append("<li>");
            builder.Append(E(note));
            builder.Append("</li>\n");
        }

        builder.Append("</ul>\n</section>\n");
    }

    private static void AppendModelScript(StringBuilder builder, AcousticReportModel model)
    {
        var json = JsonSerializer.Serialize(model, AudioJsonContext.Default.AcousticReportModel);
        builder.Append("<script id=\"");
        builder.Append(ModelScriptId);
        builder.Append("\" type=\"application/json\">");
        builder.Append(json.Replace("</", "<\\/", StringComparison.Ordinal));
        builder.Append("</script>\n");
    }

    private static void AppendMeta(StringBuilder builder, string term, string value)
    {
        builder.Append("<dt>");
        builder.Append(E(term));
        builder.Append("</dt><dd>");
        builder.Append(E(value));
        builder.Append("</dd>\n");
    }

    private static void Cell(StringBuilder builder, string text)
    {
        builder.Append("<td>");
        builder.Append(E(text));
        builder.Append("</td>");
    }

    private static string FormatWindow(AcousticWindow window)
    {
        return string.Create(
            CultureInfo.InvariantCulture,
            $"{window.StartSeconds:0.###} s – {window.EndSeconds:0.###} s");
    }

    private static string FormatMeasurement(double? value, string format)
    {
        if (value is null || double.IsNaN(value.Value))
        {
            return "—";
        }

        if (double.IsNegativeInfinity(value.Value))
        {
            return "-inf";
        }

        if (double.IsPositiveInfinity(value.Value))
        {
            return "+inf";
        }

        return value.Value.ToString(format, CultureInfo.InvariantCulture);
    }

    private static string VerdictText(VerificationVerdict? verdict)
    {
        return verdict switch
        {
            VerificationVerdict.Verified => "Verified",
            VerificationVerdict.VerifiedWithWarnings => "Verified with warnings",
            VerificationVerdict.Failed => "Failed",
            VerificationVerdict.PendingNoAudio => "Pending — no audio evidence",
            _ => "Not verified",
        };
    }

    private static string VerdictClass(VerificationVerdict? verdict)
    {
        return verdict switch
        {
            VerificationVerdict.Verified => "verdict-verified",
            VerificationVerdict.VerifiedWithWarnings => "verdict-warning",
            VerificationVerdict.Failed => "verdict-failed",
            VerificationVerdict.PendingNoAudio => "verdict-pending",
            _ => "verdict-none",
        };
    }

    private static string E(string text)
    {
        return text
            .Replace("&", "&amp;", StringComparison.Ordinal)
            .Replace("<", "&lt;", StringComparison.Ordinal)
            .Replace(">", "&gt;", StringComparison.Ordinal)
            .Replace("\"", "&quot;", StringComparison.Ordinal)
            .Replace("'", "&#39;", StringComparison.Ordinal);
    }

    private const string Styles = """
        :root { color-scheme: light dark; --fg: #1c1e21; --bg: #ffffff; --muted: #6b7280; --line: #d1d5db; --card: #f9fafb; --accent: #2563eb; --ok: #15803d; --warn: #b45309; --bad: #b91c1c; }
        @media (prefers-color-scheme: dark) { :root { --fg: #e5e7eb; --bg: #111827; --muted: #9ca3af; --line: #374151; --card: #1f2937; --accent: #60a5fa; --ok: #4ade80; --warn: #fbbf24; --bad: #f87171; } }
        * { box-sizing: border-box; }
        body { margin: 0; padding: 1.5rem; font-family: system-ui, -apple-system, "Segoe UI", sans-serif; background: var(--bg); color: var(--fg); line-height: 1.45; }
        main { max-width: 68rem; margin: 0 auto; }
        h1 { font-size: 1.5rem; margin: 0 0 0.5rem; }
        h2 { font-size: 1.2rem; margin: 2rem 0 0.75rem; border-bottom: 1px solid var(--line); padding-bottom: 0.25rem; }
        h3 { font-size: 1.05rem; margin: 0 0 0.5rem; }
        h4 { font-size: 0.9rem; margin: 0.75rem 0 0.25rem; }
        .verdict { display: inline-block; padding: 0.25rem 0.75rem; border-radius: 0.375rem; border: 1px solid var(--line); }
        .verdict-verified { color: var(--ok); border-color: var(--ok); }
        .verdict-warning, .verdict-pending { color: var(--warn); border-color: var(--warn); }
        .verdict-failed { color: var(--bad); border-color: var(--bad); }
        .verdict-none { color: var(--muted); }
        dl.meta { display: grid; grid-template-columns: max-content 1fr; gap: 0.15rem 0.75rem; margin: 0.75rem 0; }
        dl.meta dt { color: var(--muted); }
        dl.meta dd { margin: 0; overflow-wrap: anywhere; }
        table { border-collapse: collapse; width: 100%; margin: 0.5rem 0; font-size: 0.9rem; }
        th, td { text-align: left; padding: 0.3rem 0.5rem; border-bottom: 1px solid var(--line); vertical-align: top; }
        th { color: var(--muted); font-weight: 600; }
        .muted { color: var(--muted); }
        .scope { border: 1px solid var(--line); border-radius: 0.5rem; padding: 1rem; margin: 1rem 0; background: var(--card); }
        .snippets { display: flex; flex-wrap: wrap; gap: 0.75rem; margin: 0.75rem 0; }
        figure.snippet { margin: 0; }
        figure.snippet figcaption { font-size: 0.8rem; color: var(--muted); margin-bottom: 0.15rem; }
        audio { width: 16rem; max-width: 100%; }
        figure.chart { margin: 0.75rem 0; }
        figure.chart figcaption { font-size: 0.8rem; color: var(--muted); }
        svg.chart { width: 100%; height: auto; max-width: 32rem; }
        svg.chart line.axis { stroke: var(--line); stroke-width: 1; }
        svg.chart rect.bar-up { fill: var(--bad); }
        svg.chart rect.bar-down { fill: var(--accent); }
        svg.chart text { fill: var(--fg); font-size: 10px; font-family: system-ui, sans-serif; }
        svg.chart text.chart-empty { fill: var(--muted); font-size: 12px; }
        ul { margin: 0.25rem 0; padding-left: 1.25rem; }
        a { color: var(--accent); }

        """;
}
