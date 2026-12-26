using System.Text.Json.Serialization;

namespace ConflictResolutionEngine.Core.State;

[JsonConverter(typeof(JsonStringEnumConverter<DecisionSource>))]
public enum DecisionSource
{
    User,
    Auto,
    System,
}

/// <summary>One recorded conflict decision. The latest record for a conflict id wins.</summary>
public sealed record DecisionRecord(
    string ConflictId,
    string OptionId,
    string Actor,
    DateTimeOffset TimestampUtc,
    DecisionSource Source = DecisionSource.User);

/// <summary>Ordered audit log of conflict decisions stored inside <see cref="MergeState"/>.</summary>
public sealed record DecisionLog(IReadOnlyList<DecisionRecord> Entries)
{
    public static DecisionLog Empty { get; } = new([]);

    public DecisionLog Append(DecisionRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        var entries = new List<DecisionRecord>(Entries.Count + 1);
        entries.AddRange(Entries);
        entries.Add(record);
        return new DecisionLog(entries);
    }

    public DecisionRecord? LatestFor(string conflictId)
    {
        for (var index = Entries.Count - 1; index >= 0; index--)
        {
            if (string.Equals(Entries[index].ConflictId, conflictId, StringComparison.Ordinal))
            {
                return Entries[index];
            }
        }

        return null;
    }
}
