using System.Text;
using ConflictResolutionEngine.Core.Abstractions;

namespace ConflictResolutionEngine.Native.Text;

/// <summary>Shared splice validation/application and index-path parsing for the lossless text documents.</summary>
internal static class TextSplicing
{
    /// <summary>
    /// Applies non-overlapping <see cref="TextSplice"/> edits to a single stream. Splices are validated
    /// (stream id, bounds, overlap) and sorted by start; insertions at the same offset keep input order.
    /// </summary>
    public static string Apply(string text, IReadOnlyList<TextSplice> splices, string expectedStreamId)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(splices);
        if (splices.Count == 0)
        {
            return text;
        }

        var ordered = new (TextSplice Splice, int Order)[splices.Count];
        for (var index = 0; index < splices.Count; index++)
        {
            var splice = splices[index]
                ?? throw new ArgumentException("Splice entries must not be null.", nameof(splices));
            if (!string.Equals(splice.StreamId, expectedStreamId, StringComparison.Ordinal))
            {
                throw new ArgumentException(
                    $"Splice targets stream '{splice.StreamId}' but the stream is '{expectedStreamId}'.",
                    nameof(splices));
            }

            if (splice.Replacement is null)
            {
                throw new ArgumentException("Splice replacement must not be null.", nameof(splices));
            }

            if (splice.Start < 0 || splice.Length < 0)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(splices),
                    splice.Start,
                    "Splice start and length must be non-negative.");
            }

            if (splice.Length > text.Length || splice.Start > text.Length - splice.Length)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(splices),
                    splice.Start,
                    $"Splice range [{splice.Start}, {splice.Start + splice.Length}) is outside the stream text ({text.Length} characters).");
            }

            ordered[index] = (splice, index);
        }

        Array.Sort(
            ordered,
            static (left, right) =>
            {
                var byStart = left.Splice.Start.CompareTo(right.Splice.Start);
                return byStart != 0 ? byStart : left.Order.CompareTo(right.Order);
            });

        for (var index = 1; index < ordered.Length; index++)
        {
            if (ordered[index].Splice.Start < ordered[index - 1].Splice.End)
            {
                throw new ArgumentException(
                    $"Splices overlap: [{ordered[index - 1].Splice.Start}, {ordered[index - 1].Splice.End}) and [{ordered[index].Splice.Start}, {ordered[index].Splice.End}).",
                    nameof(splices));
            }
        }

        var builder = new StringBuilder(text.Length + 64);
        var cursor = 0;
        foreach (var (splice, _) in ordered)
        {
            builder.Append(text, cursor, splice.Start - cursor);
            builder.Append(splice.Replacement);
            cursor = splice.End;
        }

        builder.Append(text, cursor, text.Length - cursor);
        return builder.ToString();
    }

    /// <summary>Parses an index path such as <c>"0/12/3"</c> into non-negative segment indices.</summary>
    public static int[] ParseIndexPath(string? path, string paramName)
    {
        if (string.IsNullOrEmpty(path))
        {
            return [];
        }

        var parts = path.Split('/');
        var indices = new int[parts.Length];
        for (var index = 0; index < parts.Length; index++)
        {
            var part = parts[index];
            if (part.Length == 0)
            {
                throw new FormatException($"Index path '{path}' contains an empty segment.");
            }

            var value = 0;
            foreach (var character in part)
            {
                if (character < '0' || character > '9')
                {
                    throw new FormatException($"Index path '{path}' contains a non-numeric segment '{part}'.");
                }

                try
                {
                    checked
                    {
                        value = (value * 10) + (character - '0');
                    }
                }
                catch (OverflowException)
                {
                    throw new FormatException($"Index path '{path}' contains an out-of-range segment '{part}'.");
                }
            }

            indices[index] = value;
        }

        return indices;
    }
}
