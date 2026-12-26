namespace ConflictResolutionEngine.Engine;

/// <summary>Outcome of the byte-level fast-path check that runs before any parsing.</summary>
public enum FastPathDecision
{
    None,
    Identical,
    TakeOurs,
    TakeTheirs,
}

/// <summary>
/// Decides whether a merge needs no parsing at all: identical sides, or one side unchanged from
/// base. The selected side is returned verbatim with no re-encode churn.
/// </summary>
public static class FastPathDecider
{
    public static FastPathDecision Decide(ReadOnlySpan<byte> baseBytes, ReadOnlySpan<byte> oursBytes, ReadOnlySpan<byte> theirsBytes)
    {
        if (oursBytes.SequenceEqual(theirsBytes))
        {
            return FastPathDecision.Identical;
        }

        if (theirsBytes.SequenceEqual(baseBytes))
        {
            return FastPathDecision.TakeOurs;
        }

        if (oursBytes.SequenceEqual(baseBytes))
        {
            return FastPathDecision.TakeTheirs;
        }

        return FastPathDecision.None;
    }
}