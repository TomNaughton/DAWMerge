namespace ConflictResolutionEngine.Tests;

internal static class TestPaths
{
    public static string RepoRoot { get; } = FindRepoRoot();

    public static string SrcRoot => Path.Combine(RepoRoot, "src");

    public static string TestsRoot => Path.Combine(RepoRoot, "tests");

    private static string FindRepoRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "ConflictResolutionEngine.slnx")))
            {
                return directory.FullName;
            }

            directory = directory.Parent;
        }

        throw new InvalidOperationException(
            $"Could not locate repository root (ConflictResolutionEngine.slnx) above '{AppContext.BaseDirectory}'.");
    }
}
