namespace ConflictResolutionEngine.Vcs.Perforce;

/// <summary>One <c>-ztag</c> record: keyword/value pairs as emitted by <c>p4 -ztag …</c>.</summary>
public sealed record P4TaggedRecord(IReadOnlyDictionary<string, string> Fields)
{
    public string? Value(params string[] names)
    {
        ArgumentNullException.ThrowIfNull(names);
        foreach (var name in names)
        {
            if (Fields.TryGetValue(name, out var value) && !string.IsNullOrEmpty(value))
            {
                return value;
            }
        }

        return null;
    }
}

/// <summary>
/// Tolerant parser for <c>p4 -ztag</c> output: records are separated by blank lines and each line
/// carries <c>... key value</c> (the leading ellipsis is optional in test output).
/// </summary>
public static class P4Tagged
{
    public static P4TaggedRecord? First(string? text)
    {
        var records = Parse(text);
        return records.Count > 0 ? records[0] : null;
    }

    public static IReadOnlyList<P4TaggedRecord> Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return [];
        }

        var records = new List<P4TaggedRecord>();
        var current = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var rawLine in text.Split('\n'))
        {
            var line = rawLine.TrimEnd('\r');
            if (string.IsNullOrWhiteSpace(line))
            {
                Flush(records, current);
                current = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                continue;
            }

            var trimmed = line.TrimStart();
            if (trimmed.StartsWith("... ", StringComparison.Ordinal))
            {
                trimmed = trimmed[4..];
            }
            else if (trimmed.StartsWith("...", StringComparison.Ordinal))
            {
                trimmed = trimmed[3..];
            }

            var space = trimmed.IndexOf(' ', StringComparison.Ordinal);
            if (space <= 0)
            {
                continue;
            }

            var key = trimmed[..space].Trim();
            var value = trimmed[(space + 1)..];
            if (key.Length > 0)
            {
                current[key] = value;
            }
        }

        Flush(records, current);
        return records;
    }

    private static void Flush(List<P4TaggedRecord> records, Dictionary<string, string> current)
    {
        if (current.Count > 0)
        {
            records.Add(new P4TaggedRecord(current));
        }
    }
}

/// <summary>File entry of a change returned by <c>p4 describe -s</c>. Forced submits are excluded.</summary>
public sealed record P4DescribeFile(string DepotFile, string Action);

/// <summary>Result of <c>p4 -ztag describe -s &lt;change&gt;</c>.</summary>
public sealed record P4DescribeResult(IReadOnlyList<P4DescribeFile> Files, int ExitCode, string StdErr, bool NotFound = false)
{
    public bool Succeeded => ExitCode == 0;
}

/// <summary>One path mapping returned by <c>p4 where</c>.</summary>
public sealed record P4WhereResult(string? DepotFile, string? ClientFile, string? LocalPath)
{
    public bool Found => !string.IsNullOrEmpty(DepotFile) && !string.IsNullOrEmpty(ClientFile);
}
