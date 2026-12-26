using System.Globalization;
using System.Text;
using ConflictResolutionEngine.Vcs.Git;

namespace ConflictResolutionEngine.Tests.Fixtures;

/// <summary>
/// Temporary Git repository for driver, installer and end-to-end tests: <c>git init -b main</c>,
/// deterministic identity, text-safe settings, byte-exact writes, commits, branches, merges,
/// status/show helpers and best-effort cleanup.
/// </summary>
public sealed class TempGitRepo : IDisposable
{
    public TempGitRepo()
    {
        Root = Path.Combine(
            Path.GetTempPath(),
            "dawmerge-tests-git",
            Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture));
        Directory.CreateDirectory(Root);
        Git = new GitProcess(
            "git",
            new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                ["GIT_MERGE_AUTOEDIT"] = "no",
                ["GIT_TERMINAL_PROMPT"] = "0",
                ["GIT_CONFIG_NOSYSTEM"] = "1",
            });
        RunGitOrThrow("init", "-b", "main");
        RunGitOrThrow("config", "user.email", "dawmerge@test.local");
        RunGitOrThrow("config", "user.name", "dawmerge tests");
        RunGitOrThrow("config", "core.autocrlf", "false");
        RunGitOrThrow("config", "commit.gpgsign", "false");
    }

    public string Root { get; }

    public GitProcess Git { get; }

    public string GitDirectory => Path.Combine(Root, ".git");

    public string StateDirectory => Path.Combine(GitDirectory, "dawmerge", "state");

    public string PathOf(string relativePath)
    {
        return Path.Combine(Root, relativePath.Replace('/', Path.DirectorySeparatorChar));
    }

    public string Write(string relativePath, byte[] bytes)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        var path = PathOf(relativePath);
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        File.WriteAllBytes(path, bytes);
        return path;
    }

    public string WriteText(string relativePath, string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return Write(relativePath, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(text));
    }

    public GitResult RunGit(params string[] arguments)
    {
        return Git.Run(arguments, Root);
    }

    public void RunGitOrThrow(params string[] arguments)
    {
        var result = RunGit(arguments);
        Assert.True(
            result.Succeeded,
            $"git {string.Join(' ', arguments)} failed with exit {result.ExitCode}: {result.StdErr.Trim()}");
    }

    public string Commit(string message)
    {
        RunGitOrThrow("add", "-A");
        RunGitOrThrow("commit", "-m", message);
        return RunGit("rev-parse", "HEAD").StdOut.Trim();
    }

    public void Checkout(string branch, bool create = false)
    {
        if (create)
        {
            RunGitOrThrow("checkout", "-b", branch);
        }
        else
        {
            RunGitOrThrow("checkout", branch);
        }
    }

    public GitResult Merge(string branch, bool noCommit = false)
    {
        var arguments = new List<string> { "merge", "--no-edit" };
        if (noCommit)
        {
            arguments.Add("--no-commit");
        }

        arguments.Add(branch);
        return RunGit(arguments.ToArray());
    }

    public string Status()
    {
        return RunGit("status", "--porcelain").StdOut;
    }

    public string Show(string spec)
    {
        return RunGit("show", spec).StdOut;
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(Root))
            {
                Directory.Delete(Root, recursive: true);
            }
        }
        catch (IOException)
        {
            // Best-effort cleanup of a test repository.
        }
        catch (UnauthorizedAccessException)
        {
            // Best-effort cleanup of a test repository.
        }

        GC.SuppressFinalize(this);
    }
}