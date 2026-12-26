namespace ConflictResolutionEngine.Audio.Stems;

/// <summary>
/// The content-addressed stem index stored at <c>&lt;repo&gt;/.dawmerge/audio/manifest.json</c>. Teams
/// may commit the manifest while the blobs (keyed by SHA-256) stay git-ignored.
/// </summary>
public sealed record StemManifest
{
    public const int CurrentSchemaVersion = 1;

    public int SchemaVersion { get; init; } = CurrentSchemaVersion;

    public IReadOnlyList<StemEntry> Entries { get; init; } = [];

    public static StemManifest Empty { get; } = new();

    public StemManifest Upsert(StemEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        var entries = new List<StemEntry>(Entries.Count + 1);
        var replaced = false;
        foreach (var existing in Entries)
        {
            if (string.Equals(existing.Id, entry.Id, StringComparison.Ordinal))
            {
                if (!replaced)
                {
                    entries.Add(entry);
                    replaced = true;
                }

                continue;
            }

            entries.Add(existing);
        }

        if (!replaced)
        {
            entries.Add(entry);
        }

        return this with { Entries = entries };
    }
}
