using System.Text;

namespace ConflictResolutionEngine.Vcs.Git;

/// <summary>Result of upserting or removing the managed <c>.gitattributes</c> block.</summary>
public sealed record GitAttributesEditResult(
    string Content,
    bool Changed,
    bool BlockPresent,
    IReadOnlyList<string> Warnings);

/// <summary>
/// The managed <c>.gitattributes</c> block. <see cref="Upsert"/> replaces the block in place (or
/// appends it) and never edits bytes outside the markers; <see cref="Remove"/> restores the file
/// outside the block verbatim.
/// </summary>
public static class GitAttributesBlock
{
    public const string BeginMarker = "# >>> dawmerge >>>";
    public const string EndMarker = "# <<< dawmerge <<<";

    public static IReadOnlyList<string> DefaultPatterns { get; } = ["*.als", "*.rpp", "*.dawproject"];

    public static string RenderBlock(
        IReadOnlyList<string> basePatterns,
        IReadOnlyList<string>? opaqueGlobs,
        string newline = "\n")
    {
        ArgumentNullException.ThrowIfNull(basePatterns);
        var builder = new StringBuilder();
        builder.Append(BeginMarker).Append(newline);
        foreach (var pattern in basePatterns)
        {
            builder.Append(pattern).Append(" merge=dawmerge diff=dawmerge").Append(newline);
        }

        foreach (var glob in opaqueGlobs ?? [])
        {
            if (string.IsNullOrWhiteSpace(glob))
            {
                continue;
            }

            builder.Append(glob.Trim()).Append(" merge=dawmerge -diff").Append(newline);
        }

        builder.Append(EndMarker).Append(newline);
        return builder.ToString();
    }

    public static bool ContainsBlock(string? content)
    {
        return content is not null && TryFindBlock(content, out _, out _);
    }

    public static GitAttributesEditResult Upsert(
        string? existingContent,
        IReadOnlyList<string> basePatterns,
        IReadOnlyList<string>? opaqueGlobs)
    {
        ArgumentNullException.ThrowIfNull(basePatterns);
        var existing = existingContent ?? string.Empty;
        var newline = existing.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var block = RenderBlock(basePatterns, opaqueGlobs, newline);
        string content;
        if (TryFindBlock(existing, out var start, out var end))
        {
            content = existing[..start] + block + existing[end..];
        }
        else if (existing.Length == 0)
        {
            content = block;
        }
        else if (existing.EndsWith('\n'))
        {
            content = existing + block;
        }
        else
        {
            content = existing + newline + block;
        }

        var warnings = ScanUnmanagedPatterns(existing, basePatterns, opaqueGlobs);
        return new GitAttributesEditResult(
            content,
            !string.Equals(content, existing, StringComparison.Ordinal),
            BlockPresent: true,
            warnings);
    }

    public static GitAttributesEditResult Remove(string? existingContent)
    {
        var existing = existingContent ?? string.Empty;
        if (!TryFindBlock(existing, out var start, out var end))
        {
            return new GitAttributesEditResult(existing, Changed: false, BlockPresent: false, []);
        }

        var content = existing[..start] + existing[end..];
        return new GitAttributesEditResult(
            content,
            !string.Equals(content, existing, StringComparison.Ordinal),
            BlockPresent: false,
            []);
    }

    private static bool TryFindBlock(string text, out int start, out int end)
    {
        start = -1;
        end = -1;
        var position = 0;
        while (position <= text.Length)
        {
            var lineEnd = text.IndexOf('\n', position);
            var line = lineEnd < 0 ? text[position..] : text[position..lineEnd];
            if (string.Equals(line.TrimEnd('\r'), BeginMarker, StringComparison.Ordinal))
            {
                start = position;
                break;
            }

            if (lineEnd < 0)
            {
                break;
            }

            position = lineEnd + 1;
        }

        if (start < 0)
        {
            return false;
        }

        position = start;
        while (position <= text.Length)
        {
            var lineEnd = text.IndexOf('\n', position);
            var line = lineEnd < 0 ? text[position..] : text[position..lineEnd];
            if (string.Equals(line.TrimEnd('\r'), EndMarker, StringComparison.Ordinal))
            {
                end = lineEnd < 0 ? text.Length : lineEnd + 1;
                return true;
            }

            if (lineEnd < 0)
            {
                break;
            }

            position = lineEnd + 1;
        }

        start = -1;
        return false;
    }

    private static List<string> ScanUnmanagedPatterns(
        string existing,
        IReadOnlyList<string> basePatterns,
        IReadOnlyList<string>? opaqueGlobs)
    {
        var managed = new HashSet<string>(StringComparer.Ordinal);
        foreach (var pattern in basePatterns)
        {
            managed.Add(pattern);
        }

        foreach (var glob in opaqueGlobs ?? [])
        {
            if (!string.IsNullOrWhiteSpace(glob))
            {
                managed.Add(glob.Trim());
            }
        }

        var unmanaged = existing;
        if (TryFindBlock(existing, out var start, out var end))
        {
            unmanaged = existing[..start] + existing[end..];
        }

        var warnings = new List<string>();
        foreach (var rawLine in unmanaged.Split('\n'))
        {
            var line = rawLine.Trim();
            if (line.Length == 0 || line[0] == '#')
            {
                continue;
            }

            var token = line.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries)[0];
            if (managed.Contains(token))
            {
                warnings.Add(
                    $"Existing .gitattributes line '{line}' also matches '{token}'; dawmerge left it unchanged.");
            }
        }

        return warnings;
    }
}