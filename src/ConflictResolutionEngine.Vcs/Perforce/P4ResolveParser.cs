using System.Globalization;

namespace ConflictResolutionEngine.Vcs.Perforce;

/// <summary>
/// One pending Perforce resolve as reported by <c>p4 resolve -n</c> or
/// <c>p4 -ztag resolve -n</c>. <see cref="TheirsRevision"/> is <c>null</c> when the output could not
/// pin it and the service falls back to <c>#head</c>; <see cref="BaseRevision"/> and
/// <see cref="BaseChange"/> are optional hints used before the <c>have</c> fallback.
/// </summary>
public sealed record P4ResolvePreview(
    string ClientFile,
    string DepotFile,
    string TheirsDepotPath,
    string? TheirsRevision,
    string Op,
    string? BaseRevision = null,
    string? BaseChange = null);

/// <summary>
/// Tolerant parser for Perforce resolve output: untagged lines such as
/// <c>//depot/song.als#3 - vs //depot/song.als#2</c> and <c>-ztag</c> records with
/// <c>depotFile/theirsFile/theirsRev/op</c> style keys. Unparsable input yields <c>null</c>/empty and
/// callers fall back to <c>p4 have</c> plus <c>#head</c>.
/// </summary>
public static class P4ResolveParser
{
    /// <summary>Parses the first pending resolve, or <c>null</c> when the output has no usable entry.</summary>
    public static P4ResolvePreview? Parse(string? text)
    {
        var all = ParseAll(text);
        return all.Count > 0 ? all[0] : null;
    }

    /// <summary>Parses every pending resolve in <paramref name="text"/>.</summary>
    public static IReadOnlyList<P4ResolvePreview> ParseAll(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return [];
        }

        var tagged = P4Tagged.Parse(text);
        var results = new List<P4ResolvePreview>();
        foreach (var record in tagged)
        {
            var preview = FromTagged(record);
            if (preview is not null)
            {
                results.Add(preview);
            }
        }

        if (results.Count > 0)
        {
            return results;
        }

        foreach (var rawLine in text.Split('\n'))
        {
            var preview = ParseLine(rawLine.Trim());
            if (preview is not null)
            {
                results.Add(preview);
            }
        }

        return results;
    }

    /// <summary>
    /// Extracts the first <c>#&lt;revision&gt;</c> from output such as
    /// <c>//depot/song.als#2 change 12 …</c> or <c>C:\work\song.als#2 change …</c>.
    /// </summary>
    public static string? ParseRevision(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return null;
        }

        var index = 0;
        while (index < text.Length)
        {
            var hash = text.IndexOf('#', index);
            if (hash < 0)
            {
                return null;
            }

            var start = hash + 1;
            var end = start;
            while (end < text.Length && char.IsAsciiDigit(text[end]))
            {
                end++;
            }

            if (end > start)
            {
                return text[start..end];
            }

            index = start;
        }

        return null;
    }

    private static P4ResolvePreview? FromTagged(P4TaggedRecord record)
    {
        var depot = record.Value("depotFile", "yoursFile", "clientFile", "file");
        if (string.IsNullOrEmpty(depot))
        {
            return null;
        }

        var client = record.Value("clientFile") ?? depot;
        var theirsPath = record.Value("theirsFile", "fromFile", "targetFile", "otherFile") ?? depot;
        var theirsRevision = record.Value("theirsRev", "fromRev", "targetRev", "otherRev");
        var op = record.Value("op", "how", "resolveType") ?? "resolve";
        var baseRevision = record.Value("baseRev", "haveRev");
        var baseChange = record.Value("baseChange", "change");
        return new P4ResolvePreview(client, depot, theirsPath, theirsRevision, op, baseRevision, baseChange);
    }

    private static P4ResolvePreview? ParseLine(string line)
    {
        if (line.Length == 0)
        {
            return null;
        }

        const string separator = " - ";
        var separatorIndex = line.IndexOf(separator, StringComparison.Ordinal);
        if (separatorIndex <= 0 || separatorIndex + separator.Length >= line.Length)
        {
            return null;
        }

        var left = line[..separatorIndex].Trim();
        var right = line[(separatorIndex + separator.Length)..].Trim();
        if (!TrySplitSpec(left, out var depotFile, out _))
        {
            return null;
        }

        var tokens = right.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Length == 0)
        {
            return null;
        }

        string op;
        string theirsSpec;
        if (tokens[0].StartsWith("//", StringComparison.Ordinal))
        {
            op = "vs";
            theirsSpec = tokens[0];
        }
        else
        {
            op = tokens[0];
            theirsSpec = tokens[^1];
        }

        if (!TrySplitSpec(theirsSpec, out var theirsPath, out var theirsRevision))
        {
            return null;
        }

        return new P4ResolvePreview(depotFile, depotFile, theirsPath, theirsRevision, op);
    }

    private static bool TrySplitSpec(string spec, out string path, out string? revision)
    {
        path = string.Empty;
        revision = null;
        var hash = spec.LastIndexOf('#');
        if (hash <= 0)
        {
            return false;
        }

        path = spec[..hash];
        var revText = spec[(hash + 1)..];
        if (revText.Length == 0)
        {
            return path.StartsWith("//", StringComparison.Ordinal);
        }

        if (!int.TryParse(revText, NumberStyles.None, CultureInfo.InvariantCulture, out _))
        {
            return false;
        }

        revision = revText;
        return true;
    }
}
