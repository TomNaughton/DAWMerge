namespace ConflictResolutionEngine.Core.Abstractions;

/// <summary>
/// A non-overlapping replacement of <see cref="Length"/> UTF-16 characters at <see cref="Start"/> in the
/// named stream with <see cref="Replacement"/>. Offsets are document-relative character indices.
/// </summary>
public sealed record TextSplice(string StreamId, int Start, int Length, string Replacement)
{
    public int End => Start + Length;
}
