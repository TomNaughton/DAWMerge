namespace ConflictResolutionEngine.Tests.Guards;

internal static class GuardFiles
{
    public static IReadOnlyList<string> Under(string root, string pattern)
    {
        if (!Directory.Exists(root))
        {
            return [];
        }

        return Directory.GetFiles(root, pattern, SearchOption.AllDirectories)
            .Where(static path => !IsBuildOutput(path))
            .OrderBy(static path => path, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    public static string RelativeToSrc(string path)
    {
        return Path.GetRelativePath(TestPaths.SrcRoot, path).Replace('\\', '/');
    }

    public static bool ContainsIdentifier(string text, string identifier)
    {
        var index = 0;
        while (index < text.Length)
        {
            index = text.IndexOf(identifier, index, StringComparison.Ordinal);
            if (index < 0)
            {
                return false;
            }

            var beforeIsBoundary = index == 0 || !IsIdentifierChar(text[index - 1]);
            var afterIndex = index + identifier.Length;
            var afterIsBoundary = afterIndex >= text.Length || !IsIdentifierChar(text[afterIndex]);
            if (beforeIsBoundary && afterIsBoundary)
            {
                return true;
            }

            index = afterIndex;
        }

        return false;
    }

    private static bool IsIdentifierChar(char value)
    {
        return char.IsLetterOrDigit(value) || value == '_';
    }

    private static bool IsBuildOutput(string path)
    {
        var normalized = path.Replace('\\', '/');
        return normalized.Contains("/bin/", StringComparison.OrdinalIgnoreCase)
            || normalized.Contains("/obj/", StringComparison.OrdinalIgnoreCase);
    }
}
