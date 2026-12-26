namespace ConflictResolutionEngine.Audio.Report;

/// <summary>
/// One snippet as the report sees it: which scope and side, the file name inside the state's
/// <c>snippets/</c> directory, and optionally the WAV bytes used for embedding.
/// </summary>
public sealed record ReportSnippet(string ScopeId, string Side, string File, byte[]? WavBytes = null);

/// <summary>
/// Turns snippet WAV bytes into <c>data:audio/wav;base64,…</c> URIs so the report stays one file,
/// and bounds how many snippets are embedded (the rest stay relative links).
/// </summary>
public static class SnippetEmbedder
{
    public const string DataUriMediaType = "audio/wav";

    public static string ToDataUri(byte[] wavBytes)
    {
        ArgumentNullException.ThrowIfNull(wavBytes);
        return "data:" + DataUriMediaType + ";base64," + Convert.ToBase64String(wavBytes);
    }

    /// <summary>
    /// Builds the snippet entries of the report: the first <paramref name="maxEmbeddedSnippets"/>
    /// snippets with bytes become data URIs when <paramref name="embedAudio"/> is set; every other
    /// snippet keeps only its file name.
    /// </summary>
    public static IReadOnlyList<AcousticSnippetEntry> BuildEntries(
        IReadOnlyList<ReportSnippet> snippets,
        bool embedAudio,
        int maxEmbeddedSnippets)
    {
        ArgumentNullException.ThrowIfNull(snippets);
        ArgumentOutOfRangeException.ThrowIfNegative(maxEmbeddedSnippets);
        var entries = new List<AcousticSnippetEntry>(snippets.Count);
        var embedded = 0;
        foreach (var snippet in snippets)
        {
            ArgumentNullException.ThrowIfNull(snippet);
            string? dataUri = null;
            if (embedAudio && embedded < maxEmbeddedSnippets && snippet.WavBytes is { Length: > 0 } bytes)
            {
                dataUri = ToDataUri(bytes);
                embedded++;
            }

            entries.Add(new AcousticSnippetEntry(snippet.ScopeId, snippet.Side, snippet.File, dataUri));
        }

        return entries;
    }
}
