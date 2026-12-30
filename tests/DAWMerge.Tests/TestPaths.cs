namespace DAWMerge.Tests;

internal static class TestPaths
{
    public static string RepoRoot { get; } = FindRepoRoot();

    public static string SrcRoot => Path.Combine(RepoRoot, "src");

    public static string TestsRoot => Path.Combine(RepoRoot, "tests");

    // Match the physical path used by the CLAP allowlist and overwrite checks.
    // On macOS the standard temporary directory is often reached through /var.
    public static string TemporaryRoot { get; } = ResolveTemporaryRoot();

    private static string ResolveTemporaryRoot()
    {
        var path = Path.GetTempPath();
        if (OperatingSystem.IsMacOS() && path.StartsWith("/var/", StringComparison.Ordinal) &&
            Directory.ResolveLinkTarget("/var", returnFinalTarget: true)?.FullName == "/private/var")
        {
            return "/private" + path;
        }

        return path;
    }

    private static string FindRepoRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "DAWMerge.slnx")))
            {
                return directory.FullName;
            }

            directory = directory.Parent;
        }

        throw new InvalidOperationException(
            $"Could not locate repository root (DAWMerge.slnx) above '{AppContext.BaseDirectory}'.");
    }
}
