using System.Text;

namespace ConflictResolutionEngine.Cli.Output;

/// <summary>Renders deterministic fixed-width text tables with aligned columns.</summary>
public static class ConsoleTable
{
    public static IReadOnlyList<string> Format(
        IReadOnlyList<string> headers,
        IReadOnlyList<IReadOnlyList<string>> rows)
    {
        ArgumentNullException.ThrowIfNull(headers);
        ArgumentNullException.ThrowIfNull(rows);

        var columnCount = headers.Count;
        foreach (var row in rows)
        {
            columnCount = Math.Max(columnCount, row.Count);
        }

        if (columnCount == 0)
        {
            return [];
        }

        var widths = new int[columnCount];
        for (var column = 0; column < columnCount; column++)
        {
            widths[column] = column < headers.Count ? CellLength(headers[column]) : 0;
        }

        foreach (var row in rows)
        {
            for (var column = 0; column < row.Count && column < columnCount; column++)
            {
                widths[column] = Math.Max(widths[column], CellLength(row[column]));
            }
        }

        var lines = new List<string>(rows.Count + 1)
        {
            FormatRow(headers, widths, columnCount),
        };
        foreach (var row in rows)
        {
            lines.Add(FormatRow(row, widths, columnCount));
        }

        return lines;
    }

    public static void Write(
        TextWriter writer,
        IReadOnlyList<string> headers,
        IReadOnlyList<IReadOnlyList<string>> rows)
    {
        ArgumentNullException.ThrowIfNull(writer);
        foreach (var line in Format(headers, rows))
        {
            writer.WriteLine(line);
        }
    }

    private static string FormatRow(IReadOnlyList<string> row, int[] widths, int columnCount)
    {
        var builder = new StringBuilder();
        for (var column = 0; column < columnCount; column++)
        {
            if (column > 0)
            {
                builder.Append("  ");
            }

            var cell = column < row.Count ? Sanitize(row[column]) : string.Empty;
            builder.Append(cell);
            if (column < columnCount - 1)
            {
                builder.Append(' ', widths[column] - cell.Length);
            }
        }

        return builder.ToString().TrimEnd();
    }

    private static int CellLength(string? cell)
    {
        return Sanitize(cell).Length;
    }

    private static string Sanitize(string? cell)
    {
        return (cell ?? string.Empty)
            .Replace("\r\n", " ", StringComparison.Ordinal)
            .Replace('\r', ' ')
            .Replace('\n', ' ');
    }
}
