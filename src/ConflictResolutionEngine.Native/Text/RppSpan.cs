namespace ConflictResolutionEngine.Native.Text;

/// <summary>A UTF-16 span inside the chunk document text.</summary>
public readonly record struct RppSpan(int Start, int Length)
{
    /// <summary>Index one past the last character of the span.</summary>
    public int End => Start + Length;

    /// <summary>Returns the raw slice this span selects from <paramref name="text"/>.</summary>
    public string Slice(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return text.Substring(Start, Length);
    }
}
