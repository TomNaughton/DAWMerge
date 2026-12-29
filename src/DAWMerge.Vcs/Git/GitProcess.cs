using System.ComponentModel;
using System.Diagnostics;

namespace DAWMerge.Vcs.Git;

/// <summary>Captured result of one <c>git</c> invocation.</summary>
public sealed record GitResult(int ExitCode, string StdOut, string StdErr)
{
    public bool Succeeded => ExitCode == 0;
}

/// <summary>Captured result of one <c>git</c> invocation whose stdout is read as raw bytes.</summary>
public sealed record GitBytesResult(int ExitCode, byte[] StdOut, string StdErr)
{
    public bool Succeeded => ExitCode == 0;
}

/// <summary>
/// The only place <c>git</c> is launched: local commands run with an argument list (never a shell
/// string), optional environment overrides and a timeout. This is the single allowlisted
/// <see cref="Process"/> user in the VCS layer.
/// </summary>
public sealed class GitProcess
{
    public const string DefaultExecutable = "git";

    private const int DefaultTimeoutMilliseconds = 60_000;

    private static readonly IReadOnlyDictionary<string, string?> NoEnvironmentOverrides =
        new Dictionary<string, string?>(StringComparer.Ordinal);

    public GitProcess(string executable = DefaultExecutable, IReadOnlyDictionary<string, string?>? environment = null)
    {
        if (string.IsNullOrWhiteSpace(executable))
        {
            throw new ArgumentException("Git executable must not be empty.", nameof(executable));
        }

        Executable = executable;
        Environment = environment ?? NoEnvironmentOverrides;
    }

    public string Executable { get; }

    public IReadOnlyDictionary<string, string?> Environment { get; }

    /// <summary>Home directory from the child environment (HOME, then USERPROFILE).</summary>
    public string? HomeDirectory
    {
        get
        {
            foreach (var key in new[] { "HOME", "USERPROFILE" })
            {
                if (Environment.TryGetValue(key, out var value) && !string.IsNullOrWhiteSpace(value))
                {
                    return value;
                }
            }

            var profile = System.Environment.GetFolderPath(System.Environment.SpecialFolder.UserProfile);
            return string.IsNullOrWhiteSpace(profile) ? null : profile;
        }
    }

    public GitResult Run(
        IReadOnlyList<string> arguments,
        string? workingDirectory = null,
        int timeoutMilliseconds = DefaultTimeoutMilliseconds)
    {
        return RunAsync(arguments, workingDirectory, timeoutMilliseconds, CancellationToken.None)
            .GetAwaiter()
            .GetResult();
    }

    public async Task<GitResult> RunAsync(
        IReadOnlyList<string> arguments,
        string? workingDirectory = null,
        CancellationToken cancellationToken = default)
    {
        return await RunAsync(arguments, workingDirectory, DefaultTimeoutMilliseconds, cancellationToken).ConfigureAwait(false);
    }

    public async Task<GitResult> RunAsync(
        IReadOnlyList<string> arguments,
        string? workingDirectory,
        int timeoutMilliseconds,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        var startInfo = CreateStartInfo(arguments, workingDirectory);
        using var process = new Process { StartInfo = startInfo };
        try
        {
            if (!process.Start())
            {
                return new GitResult(127, string.Empty, $"Failed to start '{Executable}'.");
            }
        }
        catch (Exception exception) when (exception is Win32Exception or InvalidOperationException)
        {
            return new GitResult(127, string.Empty, exception.Message);
        }

        process.StandardInput.Close();
        var stdoutTask = process.StandardOutput.ReadToEndAsync(CancellationToken.None);
        var stderrTask = process.StandardError.ReadToEndAsync(CancellationToken.None);
        using var timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutSource.CancelAfter(timeoutMilliseconds);
        try
        {
            await process.WaitForExitAsync(timeoutSource.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            TryKill(process);
            if (cancellationToken.IsCancellationRequested)
            {
                throw;
            }

            return new GitResult(124, await stdoutTask.ConfigureAwait(false), "git command timed out.");
        }

        return new GitResult(
            process.ExitCode,
            await stdoutTask.ConfigureAwait(false),
            await stderrTask.ConfigureAwait(false));
    }

    /// <summary>
    /// Runs git with stdout captured as raw bytes (<see cref="GitBytesResult"/>), so binary file
    /// content survives intact. Sync wrapper around <see cref="RunBytesAsync(IReadOnlyList{string}, string?, int, CancellationToken)"/>.
    /// </summary>
    public GitBytesResult RunBytes(
        IReadOnlyList<string> arguments,
        string? workingDirectory = null,
        int timeoutMilliseconds = DefaultTimeoutMilliseconds)
    {
        return RunBytesAsync(arguments, workingDirectory, timeoutMilliseconds, CancellationToken.None)
            .GetAwaiter()
            .GetResult();
    }

    public async Task<GitBytesResult> RunBytesAsync(
        IReadOnlyList<string> arguments,
        string? workingDirectory,
        int timeoutMilliseconds,
        CancellationToken cancellationToken)
    {
        return await RunBytesAsync(arguments, workingDirectory, timeoutMilliseconds, null, cancellationToken)
            .ConfigureAwait(false);
    }

    internal async Task<GitBytesResult> RunBytesAsync(
        IReadOnlyList<string> arguments,
        string? workingDirectory,
        int timeoutMilliseconds,
        byte[]? input,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        var startInfo = CreateStartInfo(arguments, workingDirectory);
        using var process = new Process { StartInfo = startInfo };
        try
        {
            if (!process.Start())
            {
                return new GitBytesResult(127, [], $"Failed to start '{Executable}'.");
            }
        }
        catch (Exception exception) when (exception is Win32Exception or InvalidOperationException)
        {
            return new GitBytesResult(127, [], exception.Message);
        }

        var stdoutTask = ReadAllBytesAsync(process.StandardOutput.BaseStream, CancellationToken.None);
        var stderrTask = process.StandardError.ReadToEndAsync(CancellationToken.None);
        using var timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutSource.CancelAfter(timeoutMilliseconds);
        try
        {
            if (input is not null)
            {
                await process.StandardInput.BaseStream.WriteAsync(input, timeoutSource.Token).ConfigureAwait(false);
            }

            process.StandardInput.Close();
            await process.WaitForExitAsync(timeoutSource.Token).ConfigureAwait(false);
        }
        catch (IOException)
        {
            TryKill(process);
            throw;
        }
        catch (OperationCanceledException)
        {
            TryKill(process);
            if (cancellationToken.IsCancellationRequested)
            {
                throw;
            }

            return new GitBytesResult(124, await stdoutTask.ConfigureAwait(false), "git command timed out.");
        }

        return new GitBytesResult(
            process.ExitCode,
            await stdoutTask.ConfigureAwait(false),
            await stderrTask.ConfigureAwait(false));
    }

    /// <summary>
    /// Reads the raw bytes of <paramref name="relativePath"/> at <paramref name="revision"/> with
    /// <c>git show &lt;revision&gt;:&lt;path&gt;</c>; returns <c>null</c> when git is unavailable,
    /// the revision does not exist or the path is not in it.
    /// </summary>
    public static byte[]? TryReadFileAtRevision(string repoRoot, string revision, string relativePath)
    {
        ArgumentNullException.ThrowIfNull(repoRoot);
        ArgumentException.ThrowIfNullOrEmpty(revision);
        ArgumentException.ThrowIfNullOrEmpty(relativePath);
        try
        {
            var spec = revision + ":" + relativePath.Replace('\\', '/');
            var result = new GitProcess().RunBytes(["show", spec], repoRoot);
            return result.Succeeded && result.StdOut.Length > 0 ? result.StdOut : null;
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        catch (IOException)
        {
            return null;
        }
    }

    /// <summary>
    /// Runs <c>git rev-parse --absolute-git-dir</c> in <paramref name="repoRoot"/>; returns the
    /// absolute git directory or <c>null</c> when the directory is not inside a Git worktree.
    /// </summary>
    public static string? TryGetAbsoluteGitDir(string repoRoot)
    {
        ArgumentNullException.ThrowIfNull(repoRoot);
        try
        {
            var result = new GitProcess().Run(["rev-parse", "--absolute-git-dir"], repoRoot);
            if (!result.Succeeded)
            {
                return null;
            }

            var path = result.StdOut.Trim();
            return path.Length == 0 ? null : path.Replace('\\', '/');
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        catch (IOException)
        {
            return null;
        }
    }

    public static async Task<string?> TryGetAbsoluteGitDirAsync(
        string repoRoot,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(repoRoot);
        var result = await new GitProcess()
            .RunAsync(["rev-parse", "--absolute-git-dir"], repoRoot, cancellationToken)
            .ConfigureAwait(false);
        if (!result.Succeeded)
        {
            return null;
        }

        var path = result.StdOut.Trim();
        return path.Length == 0 ? null : path.Replace('\\', '/');
    }

    private ProcessStartInfo CreateStartInfo(IReadOnlyList<string> arguments, string? workingDirectory)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = Executable,
            WorkingDirectory = workingDirectory ?? System.Environment.CurrentDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        startInfo.Environment["PWD"] = Path.GetFullPath(startInfo.WorkingDirectory);
        foreach (var pair in Environment)
        {
            if (pair.Value is null)
            {
                startInfo.Environment.Remove(pair.Key);
            }
            else
            {
                startInfo.Environment[pair.Key] = pair.Value;
            }
        }

        return startInfo;
    }

    private static async Task<byte[]> ReadAllBytesAsync(Stream stream, CancellationToken cancellationToken)
    {
        using var buffer = new MemoryStream();
        await stream.CopyToAsync(buffer, cancellationToken).ConfigureAwait(false);
        return buffer.ToArray();
    }

    private static void TryKill(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch (InvalidOperationException)
        {
            // The process already exited between the check and the kill.
        }
        catch (Win32Exception)
        {
            // Best-effort termination of a timed-out git command.
        }
    }
}
