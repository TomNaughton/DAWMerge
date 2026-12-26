using ConflictResolutionEngine.Core.Model;

namespace ConflictResolutionEngine.Core.Merge;

/// <summary>
/// Compiled policy glob. Syntax: <c>/</c> separates segments, <c>**</c> matches zero or more
/// segments, <c>*</c> matches any characters within one segment, <c>[Kind]</c> matches a segment
/// whose entity kind is <c>Kind</c>, and an optional <c>#fieldGlob</c> after the last segment
/// matches the field name. Matching is case-sensitive.
/// </summary>
public sealed class PolicyGlob
{
    private readonly GlobSegment[] _segments;
    private readonly string? _fieldPattern;

    private PolicyGlob(GlobSegment[] segments, string? fieldPattern, string pattern)
    {
        _segments = segments;
        _fieldPattern = fieldPattern;
        Pattern = pattern;
    }

    public string Pattern { get; }

    /// <summary>Number of fully literal segments (no wildcard), used for specificity ordering.</summary>
    public int Specificity
    {
        get
        {
            var count = 0;
            foreach (var segment in _segments)
            {
                if (segment.Kind == GlobSegmentKind.Kind
                    || (segment.Kind == GlobSegmentKind.Literal && segment.Text.IndexOf('*') < 0))
                {
                    count++;
                }
            }

            return count;
        }
    }

    public static bool TryCompile(string? pattern, out PolicyGlob? glob, out string? error)
    {
        glob = null;
        error = null;
        if (string.IsNullOrWhiteSpace(pattern))
        {
            error = "Policy pattern must not be empty.";
            return false;
        }

        var pathPart = pattern;
        string? fieldPattern = null;
        var hashIndex = pattern.LastIndexOf('#');
        if (hashIndex >= 0)
        {
            pathPart = pattern[..hashIndex];
            fieldPattern = pattern[(hashIndex + 1)..];
            if (fieldPattern.Length == 0)
            {
                error = $"Policy pattern '{pattern}' has an empty field glob.";
                return false;
            }
        }

        var parts = pathPart.Split('/');
        var segments = new List<GlobSegment>(parts.Length);
        foreach (var part in parts)
        {
            if (part.Length == 0)
            {
                error = $"Policy pattern '{pattern}' contains an empty segment.";
                return false;
            }

            if (part == "**")
            {
                segments.Add(new GlobSegment(GlobSegmentKind.AnyMany, string.Empty, null));
                continue;
            }

            if (part.Length >= 3 && part[0] == '[' && part[^1] == ']')
            {
                var kindText = part[1..^1];
                if (!Enum.TryParse<EntityKind>(kindText, ignoreCase: false, out var kind))
                {
                    error = $"Policy pattern '{pattern}' names unknown entity kind '{kindText}'.";
                    return false;
                }

                segments.Add(new GlobSegment(GlobSegmentKind.Kind, kindText, kind));
                continue;
            }

            if (part.Contains('[') || part.Contains(']'))
            {
                error = $"Policy pattern '{pattern}' has a malformed entity-kind segment '{part}'.";
                return false;
            }

            segments.Add(new GlobSegment(GlobSegmentKind.Literal, part, null));
        }

        glob = new PolicyGlob([.. segments], fieldPattern, pattern);
        return true;
    }

    /// <summary>Matches an entity path (kind-name segments from root to leaf) and an optional field name.</summary>
    public bool Matches(IReadOnlyList<string> pathSegments, string? fieldName)
    {
        ArgumentNullException.ThrowIfNull(pathSegments);
        if (_fieldPattern is not null)
        {
            if (fieldName is null || !WildcardMatch(_fieldPattern, fieldName))
            {
                return false;
            }
        }

        var memo = new Dictionary<(int Segment, int Path), bool>();
        return MatchSegments(0, 0, pathSegments, memo);
    }

    private bool MatchSegments(int segmentIndex, int pathIndex, IReadOnlyList<string> path, Dictionary<(int, int), bool> memo)
    {
        if (memo.TryGetValue((segmentIndex, pathIndex), out var cached))
        {
            return cached;
        }

        bool result;
        if (segmentIndex == _segments.Length)
        {
            result = pathIndex == path.Count;
        }
        else
        {
            var segment = _segments[segmentIndex];
            if (segment.Kind == GlobSegmentKind.AnyMany)
            {
                result = MatchSegments(segmentIndex + 1, pathIndex, path, memo)
                    || (pathIndex < path.Count && MatchSegments(segmentIndex, pathIndex + 1, path, memo));
            }
            else if (pathIndex >= path.Count)
            {
                result = false;
            }
            else if (segment.Kind == GlobSegmentKind.Kind)
            {
                result = string.Equals(path[pathIndex], segment.KindName, StringComparison.Ordinal)
                    && MatchSegments(segmentIndex + 1, pathIndex + 1, path, memo);
            }
            else
            {
                result = WildcardMatch(segment.Text, path[pathIndex])
                    && MatchSegments(segmentIndex + 1, pathIndex + 1, path, memo);
            }
        }

        memo[(segmentIndex, pathIndex)] = result;
        return result;
    }

    private static bool WildcardMatch(string pattern, string text)
    {
        if (pattern.IndexOf('*') < 0)
        {
            return string.Equals(pattern, text, StringComparison.Ordinal);
        }

        var patternIndex = 0;
        var textIndex = 0;
        var starIndex = -1;
        var matchIndex = 0;
        while (textIndex < text.Length)
        {
            if (patternIndex < pattern.Length
                && pattern[patternIndex] != '*'
                && pattern[patternIndex] == text[textIndex])
            {
                patternIndex++;
                textIndex++;
            }
            else if (patternIndex < pattern.Length && pattern[patternIndex] == '*')
            {
                starIndex = patternIndex;
                matchIndex = textIndex;
                patternIndex++;
            }
            else if (starIndex >= 0)
            {
                patternIndex = starIndex + 1;
                matchIndex++;
                textIndex = matchIndex;
            }
            else
            {
                return false;
            }
        }

        while (patternIndex < pattern.Length && pattern[patternIndex] == '*')
        {
            patternIndex++;
        }

        return patternIndex == pattern.Length;
    }

    private enum GlobSegmentKind
    {
        Literal,
        Kind,
        AnyMany,
    }

    private sealed record GlobSegment(GlobSegmentKind Kind, string Text, EntityKind? KindValue)
    {
        public string KindName => KindValue?.ToString() ?? Text;
    }
}
