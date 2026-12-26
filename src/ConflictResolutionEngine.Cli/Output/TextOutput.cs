using ConflictResolutionEngine.Core.Conflicts;

namespace ConflictResolutionEngine.Cli.Output;

/// <summary>
/// Human-readable output helpers. ANSI colour is applied only when <see cref="UseColor"/> is set
/// (stdout is a console and <c>--no-color</c> was not passed).
/// </summary>
public sealed class TextOutput
{
    private const string Reset = "\u001b[0m";
    private const string Green = "\u001b[32m";
    private const string Red = "\u001b[31m";
    private const string Yellow = "\u001b[33m";

    private readonly TextWriter _writer;

    public TextOutput(TextWriter writer, bool useColor = false)
    {
        ArgumentNullException.ThrowIfNull(writer);
        _writer = writer;
        UseColor = useColor;
    }

    public bool UseColor { get; }

    public void WriteKeyValues(IEnumerable<KeyValuePair<string, string>> pairs)
    {
        ArgumentNullException.ThrowIfNull(pairs);
        foreach (var pair in pairs)
        {
            var value = string.Equals(pair.Key, "status", StringComparison.Ordinal)
                ? ColorizeStatus(pair.Value)
                : pair.Value;
            _writer.WriteLine(pair.Key + ": " + value);
        }
    }

    public void WriteTable(IReadOnlyList<string> headers, IReadOnlyList<IReadOnlyList<string>> rows)
    {
        ConsoleTable.Write(_writer, headers, rows);
    }

    public void WriteConflicts(IReadOnlyList<Conflict> conflicts)
    {
        ArgumentNullException.ThrowIfNull(conflicts);
        if (conflicts.Count == 0)
        {
            return;
        }

        var rows = new List<IReadOnlyList<string>>(conflicts.Count);
        foreach (var conflict in conflicts)
        {
            var options = string.Join(",", conflict.Options.Select(static option => option.Id));
            rows.Add(
            [
                conflict.Id,
                conflict.Kind.ToString(),
                conflict.EntityKey,
                conflict.Field ?? "-",
                options.Length == 0 ? "-" : options,
                Recommend(conflict),
                conflict.Resolution?.OptionId ?? "-",
            ]);
        }

        ConsoleTable.Write(
            _writer,
            ["ID", "KIND", "PATH", "FIELD", "OPTIONS", "RECOMMENDED", "RESOLVED"],
            rows);
    }

    public void WriteLine(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        _writer.WriteLine(text);
    }

    public void Write(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        _writer.Write(text);
    }

    private static string Recommend(Conflict conflict)
    {
        foreach (var option in conflict.Options)
        {
            if (string.Equals(option.Id, "ours", StringComparison.Ordinal))
            {
                return option.Id;
            }
        }

        return conflict.Options.Count > 0 ? conflict.Options[0].Id : "-";
    }

    private string ColorizeStatus(string status)
    {
        if (!UseColor)
        {
            return status;
        }

        var color = status switch
        {
            "Clean" or "AutoResolved" => Green,
            "Conflicted" or "SelfCheckFailed" or "Failed" or "Corrupt" or "Unsupported" => Red,
            _ => Yellow,
        };
        return color + status + Reset;
    }
}
