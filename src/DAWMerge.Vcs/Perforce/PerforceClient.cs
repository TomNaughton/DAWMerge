using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using DAWMerge.Core.Config;

namespace DAWMerge.Vcs.Perforce;

/// <summary>Captured result of one <c>p4</c> invocation with text stdout.</summary>
public sealed record P4Result(int ExitCode, string StdOut, string StdErr, bool NotFound = false)
{
    public bool Succeeded => ExitCode == 0;
}

/// <summary>Captured result of one <c>p4 print</c> invocation with raw bytes on stdout.</summary>
public sealed record P4PrintResult(int ExitCode, byte[] Bytes, string StdErr, bool NotFound = false)
{
    public bool Succeeded => ExitCode == 0;
}

/// <summary>Result of resolving the base revision of a pending resolve.</summary>
public sealed record P4BaseResult(int ExitCode, byte[] Bytes, string DepotRev, string StdErr, bool NotFound = false)
{
    public bool Succeeded => ExitCode == 0;
}

/// <summary>
/// The only place <c>p4</c> is launched: arguments are always passed as an argument list (never a
/// shell string), connection settings (<c>P4PORT</c>, <c>P4USER</c>, …) come from the user's
/// environment unchanged, and a configured <c>.cmd</c>/<c>.bat</c> wrapper on Windows is launched
/// through <c>cmd.exe /c</c>. This is the single allowlisted <see cref="Process"/> user in the
/// Perforce integration.
/// </summary>
public sealed class PerforceClient
{
    private readonly PerforceConfig _config;
    private static StringComparer PathComparer => OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
    private readonly Dictionary<string, string> _clients = new(PathComparer);
    private readonly Dictionary<string, (string Server, string User)> _connections = new(PathComparer);
    private readonly string? _workingDirectory;

    public PerforceClient(PerforceConfig? config = null, string? workingDirectory = null)
    {
        _workingDirectory = workingDirectory;
        _config = config ?? PerforceConfig.Default;
        if (string.IsNullOrWhiteSpace(_config.P4Executable))
        {
            throw new ArgumentException("Perforce executable must not be empty.", nameof(config));
        }
    }

    public string Executable => _config.P4Executable;

    public void SelectServer(string root, string server, string user)
    {
        var key = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        _connections[key] = (server, user);
        _clients.Remove(key);
    }

    public string? SelectedServer(string root)
    {
        var key = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        return _connections.TryGetValue(key, out var connection) ? connection.Server : null;
    }

    public void SelectWorkspace(string root, string client)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(client);
        _clients[Path.TrimEndingDirectorySeparator(Path.GetFullPath(root))] = client;
    }

    public PerforceClient ForProject(string root, PerforceConfig config)
    {
        var copy = new PerforceClient(config, root);
        if (_connections.TryGetValue(Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)), out var connection))
        {
            copy.SelectServer(root, connection.Server, connection.User);
        }

        if (_clients.TryGetValue(Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)), out var client))
        {
            copy.SelectWorkspace(root, client);
        }

        return copy;
    }

    public int TimeoutMilliseconds => _config.TimeoutSeconds * 1000;

    public P4Result Run(IReadOnlyList<string> arguments, string? workingDirectory = null)
    {
        return RunAsync(arguments, workingDirectory, CancellationToken.None).GetAwaiter().GetResult();
    }

    public Task<P4Result> RunAsync(
        IReadOnlyList<string> arguments,
        string? workingDirectory = null,
        CancellationToken cancellationToken = default)
    {
        return RunTextAsync(arguments, workingDirectory, cancellationToken);
    }

    /// <summary>Send an interactive login or a Perforce form on stdin. Never put passwords in argv.</summary>
    public async Task<P4Result> SendFormAsync(string action, string form, string workingDirectory, CancellationToken token)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(form);
        string[] arguments = action switch
        {
            "login" => ["login"],
            "client" or "stream" or "change" => [action, "-i"],
            _ => throw new ArgumentException("Unsupported Perforce form.", nameof(action)),
        };
        var result = await RunRawAsync(arguments, workingDirectory, form, token).ConfigureAwait(false);
        if (action == "login")
        {
            return new P4Result(result.ExitCode, result.ExitCode == 0 ? "Signed in." : "",
                result.ExitCode == 0 ? "" : "Sign-in failed. Check the server, user and authentication method.", result.NotFound);
        }

        return new P4Result(result.ExitCode, Encoding.UTF8.GetString(result.StdOut), result.StdErr, result.NotFound);
    }

    /// <summary>Runs <c>p4 print -q &lt;depotSpec&gt;</c> and returns the raw file bytes.</summary>
    public async Task<P4PrintResult> PrintAsync(
        string depotSpec,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(depotSpec);
        var raw = await RunRawAsync(["print", "-q", depotSpec], null, null, cancellationToken).ConfigureAwait(false);
        return new P4PrintResult(raw.ExitCode, raw.StdOut, raw.StdErr, raw.NotFound);
    }

    /// <summary>True unless the configured executable could not be started at all.</summary>
    public async Task<bool> IsAvailableAsync(CancellationToken cancellationToken = default)
    {
        var result = await RunTextAsync(["-V"], null, cancellationToken).ConfigureAwait(false);
        return !result.NotFound;
    }

    private async Task<P4Result> RunTextAsync(
        IReadOnlyList<string> arguments,
        string? workingDirectory,
        CancellationToken cancellationToken)
    {
        var raw = await RunRawAsync(arguments, workingDirectory, null, cancellationToken).ConfigureAwait(false);
        return new P4Result(raw.ExitCode, Encoding.UTF8.GetString(raw.StdOut), raw.StdErr, raw.NotFound);
    }

    /// <summary>
    /// Reads the pending resolve preview for <paramref name="clientFile"/> with
    /// <c>p4 -ztag resolve -n &lt;file&gt;</c>; returns <c>null</c> when nothing is pending or the
    /// output is unparsable.
    /// </summary>
    public async Task<P4ResolvePreview?> ResolvePreviewAsync(
        string clientFile,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(clientFile);
        var result = await RunTextAsync(["-ztag", "resolve", "-n", clientFile], null, cancellationToken)
            .ConfigureAwait(false);
        if (!result.Succeeded)
        {
            return null;
        }

        var preview = P4ResolveParser.Parse(result.StdOut);
        if (preview is null)
        {
            return null;
        }

        return preview.ClientFile.StartsWith("//", StringComparison.Ordinal)
            ? preview with { ClientFile = clientFile }
            : preview;
    }

    /// <summary>Parses every pending resolve from <c>p4 -ztag resolve -n</c> without arguments.</summary>
    public async Task<IReadOnlyList<P4ResolvePreview>> ResolvePreviewAllAsync(
        CancellationToken cancellationToken = default)
    {
        var result = await RunTextAsync(["-ztag", "resolve", "-n"], null, cancellationToken).ConfigureAwait(false);
        if (!result.Succeeded)
        {
            return [];
        }

        var previews = P4ResolveParser.ParseAll(result.StdOut);
        var mapped = new List<P4ResolvePreview>(previews.Count);
        foreach (var preview in previews)
        {
            if (preview.ClientFile.StartsWith("//", StringComparison.Ordinal))
            {
                var where = await WhereAsync(preview.ClientFile, cancellationToken).ConfigureAwait(false);
                if (where.Found)
                {
                    mapped.Add(preview with { ClientFile = where.ClientFile! });
                    continue;
                }
            }

            mapped.Add(preview);
        }

        return mapped;
    }

    /// <summary>
    /// Resolves the base bytes for a pending resolve: <c>p4 resolve -o</c> gives the base change,
    /// <c>p4 files &lt;depotFile&gt;@=&lt;change&gt;</c> gives the revision and <c>p4 print -q</c>
    /// reads it. Falls back to <c>p4 have &lt;file&gt;</c> for simple conflicts.
    /// </summary>
    public async Task<P4BaseResult> GetBaseAsync(
        string clientFile,
        P4ResolvePreview? preview,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(clientFile);
        var depotFile = preview?.DepotFile;
        if (string.IsNullOrEmpty(depotFile))
        {
            var where = await WhereAsync(clientFile, cancellationToken).ConfigureAwait(false);
            depotFile = where.DepotFile;
        }

        var resolveOutput = await RunTextAsync(["-ztag", "resolve", "-o", clientFile], null, cancellationToken)
            .ConfigureAwait(false);
        var record = P4Tagged.First(resolveOutput.StdOut);
        var baseRevision = preview?.BaseRevision ?? record?.Value("baseRev", "haveRev");
        var baseChange = preview?.BaseChange ?? record?.Value("baseChange", "change");

        if (string.IsNullOrEmpty(baseRevision) && !string.IsNullOrEmpty(baseChange) && !string.IsNullOrEmpty(depotFile))
        {
            var files = await RunTextAsync(["files", depotFile + "@=" + baseChange], null, cancellationToken)
                .ConfigureAwait(false);
            baseRevision = P4ResolveParser.ParseRevision(files.StdOut);
        }

        if (string.IsNullOrEmpty(baseRevision))
        {
            var have = await RunTextAsync(["have", clientFile], null, cancellationToken).ConfigureAwait(false);
            baseRevision = P4ResolveParser.ParseRevision(have.StdOut);
        }

        if (string.IsNullOrEmpty(baseRevision) || string.IsNullOrEmpty(depotFile))
        {
            return new P4BaseResult(
                1,
                [],
                string.Empty,
                string.IsNullOrWhiteSpace(resolveOutput.StdErr)
                    ? "could not determine the base revision"
                    : resolveOutput.StdErr.Trim(),
                resolveOutput.NotFound);
        }

        var depotRev = depotFile + "#" + baseRevision;
        var print = await PrintAsync(depotRev, cancellationToken).ConfigureAwait(false);
        return new P4BaseResult(print.ExitCode, print.Bytes, depotRev, print.StdErr, print.NotFound);
    }

    /// <summary>
    /// Reads the theirs bytes for a pending resolve: <c>print -q &lt;theirs&gt;#&lt;rev&gt;</c> when
    /// the preview pins the revision, otherwise <c>print -q &lt;depotFile&gt;#head</c>.
    /// </summary>
    public async Task<P4PrintResult> GetTheirsAsync(
        P4ResolvePreview preview,
        string clientFile,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(preview);
        ArgumentException.ThrowIfNullOrEmpty(clientFile);
        if (!string.IsNullOrEmpty(preview.TheirsDepotPath) && !string.IsNullOrEmpty(preview.TheirsRevision))
        {
            return await PrintAsync(preview.TheirsDepotPath + "#" + preview.TheirsRevision, cancellationToken)
                .ConfigureAwait(false);
        }

        var depotFile = preview.DepotFile;
        if (string.IsNullOrEmpty(depotFile))
        {
            var where = await WhereAsync(clientFile, cancellationToken).ConfigureAwait(false);
            depotFile = where.DepotFile;
        }

        if (string.IsNullOrEmpty(depotFile))
        {
            return new P4PrintResult(1, [], "could not determine the depot path for " + clientFile);
        }

        return await PrintAsync(depotFile + "#head", cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Marks <paramref name="clientFile"/> resolved with yours (<c>p4 resolve -ay</c>).</summary>
    public async Task<P4Result> ResolveAcceptYoursAsync(
        string clientFile,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(clientFile);
        return await RunTextAsync(["resolve", "-ay", clientFile], null, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Maps a client path to its depot path with <c>p4 -ztag where</c>.</summary>
    public async Task<P4WhereResult> WhereAsync(
        string clientFile,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(clientFile);
        var result = await RunTextAsync(["-ztag", "where", clientFile], null, cancellationToken).ConfigureAwait(false);
        if (!result.Succeeded)
        {
            return new P4WhereResult(null, null, null);
        }

        var record = P4Tagged.First(result.StdOut);
        return record is null
            ? new P4WhereResult(null, null, null)
            : new P4WhereResult(record.Value("depotFile"), record.Value("clientFile"), record.Value("path"));
    }

    /// <summary>Returns the client root reported by <c>p4 -ztag info</c>, or <c>null</c>.</summary>
    public async Task<string?> ClientRootAsync(CancellationToken cancellationToken = default)
    {
        var result = await RunTextAsync(["-ztag", "info"], null, cancellationToken).ConfigureAwait(false);
        if (!result.Succeeded)
        {
            return null;
        }

        var record = P4Tagged.First(result.StdOut);
        var root = record?.Value("clientRoot");
        return string.IsNullOrWhiteSpace(root) ? null : root;
    }

    /// <summary>Lists the files touched by <paramref name="change"/> with <c>p4 describe -s</c>.</summary>
    public async Task<P4DescribeResult> DescribeAsync(
        string change,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(change);
        var result = await RunTextAsync(["-ztag", "describe", "-s", change], null, cancellationToken)
            .ConfigureAwait(false);
        if (!result.Succeeded)
        {
            return new P4DescribeResult([], result.ExitCode, result.StdErr, result.NotFound);
        }

        var files = new List<P4DescribeFile>();
        foreach (var record in P4Tagged.Parse(result.StdOut))
        {
            var index = 0;
            while (record.Value("depotFile" + index.ToString(System.Globalization.CultureInfo.InvariantCulture)) is { } depot)
            {
                var actionKey = "action" + index.ToString(System.Globalization.CultureInfo.InvariantCulture);
                files.Add(new P4DescribeFile(depot, record.Value(actionKey) ?? "edit"));
                index++;
            }

            if (record.Value("depotFile") is { } direct)
            {
                files.Add(new P4DescribeFile(direct, record.Value("action") ?? "edit"));
            }
        }

        return new P4DescribeResult(files, result.ExitCode, result.StdErr, result.NotFound);
    }

    /// <summary>Runs <c>p4 -ztag opened &lt;file&gt;</c>; the raw tagged result is returned.</summary>
    public Task<P4Result> OpenedAsync(string clientFile, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(clientFile);
        return RunTextAsync(["-ztag", "opened", clientFile], null, cancellationToken);
    }

    private sealed record P4RawResult(int ExitCode, byte[] StdOut, string StdErr, bool NotFound);

    private async Task<P4RawResult> RunRawAsync(
        IReadOnlyList<string> arguments,
        string? workingDirectory,
        string? form,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        var startInfo = CreateStartInfo(arguments, workingDirectory);
        using var process = new Process { StartInfo = startInfo };
        try
        {
            if (!process.Start())
            {
                return new P4RawResult(127, [], $"Failed to start '{Executable}'.", NotFound: true);
            }
        }
        catch (Exception exception) when (exception is Win32Exception or InvalidOperationException)
        {
            return new P4RawResult(127, [], exception.Message, NotFound: true);
        }

        var stdoutTask = ReadAllBytesAsync(process.StandardOutput.BaseStream);
        var stderrTask = process.StandardError.ReadToEndAsync(CancellationToken.None);
        using var timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutSource.CancelAfter(TimeoutMilliseconds);
        try
        {
            if (form is not null)
            {
                await process.StandardInput.WriteLineAsync(form.AsMemory(), timeoutSource.Token).ConfigureAwait(false);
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

            return new P4RawResult(124, await stdoutTask.ConfigureAwait(false), "p4 command timed out.", NotFound: false);
        }

        return new P4RawResult(
            process.ExitCode,
            await stdoutTask.ConfigureAwait(false),
            await stderrTask.ConfigureAwait(false),
            NotFound: false);
    }

    private ProcessStartInfo CreateStartInfo(IReadOnlyList<string> arguments, string? workingDirectory)
    {
        var startInfo = new ProcessStartInfo
        {
            WorkingDirectory = workingDirectory ?? _workingDirectory ?? Environment.CurrentDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        var key = Path.TrimEndingDirectorySeparator(Path.GetFullPath(startInfo.WorkingDirectory));
        // The Unix client can resolve files using inherited PWD even after chdir.
        startInfo.Environment["PWD"] = key;
        var explicitClient = arguments.Count > 0 && arguments[0] == "-c";
        if (_connections.TryGetValue(key, out var connection))
        {
            arguments = ["-p", connection.Server, "-u", connection.User, .. arguments];
            startInfo.Environment.Remove("P4PASSWD");
        }

        if (_clients.TryGetValue(key, out var client))
        {
            startInfo.Environment["P4CLIENT"] = client;
            if (!explicitClient && _connections.ContainsKey(key))
            {
                arguments = ["-c", client, .. arguments];
            }
        }

        if (OperatingSystem.IsWindows() && IsBatchFile(Executable))
        {
            startInfo.FileName = "cmd.exe";
            var command = Quote(Executable);
            if (arguments.Count > 0)
            {
                command += " " + string.Join(" ", arguments.Select(Quote));
            }

            startInfo.Arguments = "/d /s /c \"" + command + "\"";
        }
        else
        {
            startInfo.FileName = Executable;
            foreach (var argument in arguments)
            {
                startInfo.ArgumentList.Add(argument);
            }
        }

        return startInfo;
    }

    private static bool IsBatchFile(string executable)
    {
        return executable.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase)
            || executable.EndsWith(".bat", StringComparison.OrdinalIgnoreCase);
    }

    private static string Quote(string value)
    {
        return "\"" + value + "\"";
    }

    private static async Task<byte[]> ReadAllBytesAsync(Stream stream)
    {
        using var buffer = new MemoryStream();
        await stream.CopyToAsync(buffer, CancellationToken.None).ConfigureAwait(false);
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
            // Best-effort termination of a timed-out p4 command.
        }
    }
}
