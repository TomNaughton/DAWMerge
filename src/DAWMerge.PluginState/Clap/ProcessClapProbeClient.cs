using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using DAWMerge.Native.Io;

namespace DAWMerge.PluginState.Clap;

/// <summary>
/// Runs every probe request in a killable child process: writes the request and state files into
/// a <see cref="TempWorkspace"/>, starts <c>dawmerge plugin-probe --request &lt;file&gt; --response
/// &lt;file&gt;</c> with a minimal environment, waits with the request timeout and cancellation, kills
/// the process tree on timeout/cancellation and maps a missing or invalid response to
/// <c>plugin-crashed</c> (with the exit code).
/// </summary>
public sealed class ProcessClapProbeClient : IClapProbeClient
{
    private const int DefaultTimeoutMs = 10_000;
    private const int DrainTimeoutMs = 2_000;

    private readonly string _workerExecutable;

    public ProcessClapProbeClient(string? workerExecutable = null)
    {
        _workerExecutable = string.IsNullOrWhiteSpace(workerExecutable)
            ? ResolveWorkerExecutable()
            : workerExecutable;
    }

    public ClapProbeResponse Invoke(ClapProbeRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(request.PluginPath))
        {
            return ClapProbeResponse.Failure(ClapProbeProtocol.ProbeDenied, "A plugin path is required.");
        }

        if (string.IsNullOrWhiteSpace(request.AllowedRoot))
        {
            return ClapProbeResponse.Failure(ClapProbeProtocol.ProbeDenied, "An allowed root is required.");
        }

        if (request.Operations.Count == 0)
        {
            return ClapProbeResponse.Success([]);
        }

        var timeoutMs = request.TimeoutMs > 0 ? request.TimeoutMs : DefaultTimeoutMs;
        try
        {
            using var workspace = TempWorkspace.Create("clap-probe");
            var operations = new List<ClapProbeOperationDocument>(request.Operations.Count);
            var outputStatePaths = new List<string?>(request.Operations.Count);
            for (var index = 0; index < request.Operations.Count; index++)
            {
                var built = TryBuildOperation(workspace, index, request.Operations[index], operations, outputStatePaths);
                if (built is not null)
                {
                    return built;
                }
            }

            return InvokePrepared(workspace, request, operations, outputStatePaths, timeoutMs, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or ArgumentException
            or InvalidOperationException
            or Win32Exception
            or NotSupportedException)
        {
            return ClapProbeResponse.Failure(ClapProbeProtocol.PluginCrashed, "The CLAP probe worker failed: " + exception.Message);
        }
    }

    private static ClapProbeResponse? TryBuildOperation(
        TempWorkspace workspace,
        int index,
        ClapProbeOperation operation,
        List<ClapProbeOperationDocument> operations,
        List<string?> outputStatePaths)
    {
        switch (operation.Op)
        {
            case ClapProbeProtocol.OpInspect:
                if (operation.State is null)
                {
                    return ClapProbeResponse.Failure(
                        ClapProbeProtocol.Unsupported,
                        "The 'inspect' operation requires a state blob.");
                }

                operations.Add(new ClapProbeOperationDocument(
                    ClapProbeProtocol.OpInspect,
                    StatePath: WriteState(workspace, "state-in-" + FileSuffix(index), operation.State)));
                outputStatePaths.Add(null);
                return null;

            case ClapProbeProtocol.OpResynthesize:
                if (operation.BaseState is null)
                {
                    return ClapProbeResponse.Failure(
                        ClapProbeProtocol.Unsupported,
                        "The 'resynthesize' operation requires a base state blob.");
                }

                var outputStatePath = workspace.PathOf("state-out-" + FileSuffix(index));
                operations.Add(new ClapProbeOperationDocument(
                    ClapProbeProtocol.OpResynthesize,
                    BaseStatePath: WriteState(workspace, "base-in-" + FileSuffix(index), operation.BaseState),
                    Edits: operation.Edits ?? [],
                    OutputStatePath: outputStatePath));
                outputStatePaths.Add(outputStatePath);
                return null;

            case ClapProbeProtocol.OpRender:
                if (operation.State is null)
                {
                    return ClapProbeResponse.Failure(
                        ClapProbeProtocol.Unsupported,
                        "The 'render' operation requires a state blob.");
                }

                operations.Add(new ClapProbeOperationDocument(
                    ClapProbeProtocol.OpRender,
                    StatePath: WriteState(workspace, "render-in-" + FileSuffix(index), operation.State),
                    Stimulus: operation.Stimulus,
                    Seconds: operation.Seconds,
                    SampleRate: operation.SampleRate,
                    OutputAudioPath: workspace.PathOf("audio-out-" + FileSuffix(index))));
                outputStatePaths.Add(null);
                return null;

            default:
                return ClapProbeResponse.Failure(
                    ClapProbeProtocol.Unsupported,
                    $"Unknown probe operation '{operation.Op}'.");
        }
    }

    private ClapProbeResponse InvokePrepared(
        TempWorkspace workspace,
        ClapProbeRequest request,
        List<ClapProbeOperationDocument> operations,
        List<string?> outputStatePaths,
        int timeoutMs,
        CancellationToken cancellationToken)
    {
        var document = new ClapProbeRequestDocument(
            ClapProbeProtocol.SchemaVersion,
            request.PluginPath,
            request.AllowedRoot,
            request.PluginId,
            timeoutMs,
            operations);
        var requestPath = workspace.PathOf("request.json");
        var responsePath = workspace.PathOf("response.json");
        AtomicFile.WriteAllText(requestPath, ClapProbeProtocol.SerializeRequest(document));
        var run = RunWorker(requestPath, responsePath, workspace.DirectoryPath, timeoutMs, cancellationToken);
        if (run.TimedOut)
        {
            return ClapProbeResponse.Failure(
                ClapProbeProtocol.PluginCrashed,
                $"The CLAP probe worker timed out after {timeoutMs.ToString(CultureInfo.InvariantCulture)} ms.");
        }

        if (!File.Exists(responsePath))
        {
            return ClapProbeResponse.Failure(
                ClapProbeProtocol.PluginCrashed,
                $"The CLAP probe worker exited with code {run.ExitCode.ToString(CultureInfo.InvariantCulture)} without writing a response.");
        }

        ClapProbeResponseDocument responseDocument;
        try
        {
            responseDocument = ClapProbeProtocol.ParseResponse(File.ReadAllText(responsePath));
        }
        catch (ClapProbeException exception)
        {
            return ClapProbeResponse.Failure(
                ClapProbeProtocol.PluginCrashed,
                "The CLAP probe worker response was invalid: " + exception.Message);
        }

        var error = responseDocument.Error is null
            ? null
            : new ClapProbeError(responseDocument.Error.Code, responseDocument.Error.Message);
        if (!responseDocument.Ok)
        {
            return new ClapProbeResponse(
                false,
                [],
                error ?? new ClapProbeError(
                    ClapProbeProtocol.PluginCrashed,
                    $"The CLAP probe worker exited with code {run.ExitCode.ToString(CultureInfo.InvariantCulture)}."));
        }

        return MapResponse(workspace, responseDocument, outputStatePaths);
    }

    private static ClapProbeResponse MapResponse(
        TempWorkspace workspace,
        ClapProbeResponseDocument document,
        List<string?> outputStatePaths)
    {
        var results = new List<ClapProbeOperationResult>(document.Results.Count);
        for (var index = 0; index < document.Results.Count; index++)
        {
            var result = document.Results[index];
            byte[]? outputState = null;
            if (string.Equals(result.Op, ClapProbeProtocol.OpResynthesize, StringComparison.Ordinal))
            {
                var outputPath = index < outputStatePaths.Count ? outputStatePaths[index] : null;
                if (outputPath is null || !File.Exists(outputPath))
                {
                    return ClapProbeResponse.Failure(
                        ClapProbeProtocol.ApplyFailed,
                        "The CLAP probe worker did not write the resynthesized state.");
                }

                outputState = File.ReadAllBytes(outputPath);
            }

            byte[]? outputAudio = null;
            if (string.Equals(result.Op, ClapProbeProtocol.OpRender, StringComparison.Ordinal)
                && result.OutputAudioPath is not null)
            {
                string resolved;
                try
                {
                    resolved = PathSafety.EnsureUnder(workspace.DirectoryPath, result.OutputAudioPath);
                }
                catch (ArgumentException)
                {
                    return ClapProbeResponse.Failure(
                        ClapProbeProtocol.PluginCrashed,
                        "The CLAP probe worker returned an audio path outside its workspace.");
                }

                if (File.Exists(resolved))
                {
                    outputAudio = File.ReadAllBytes(resolved);
                }
            }

            results.Add(new ClapProbeOperationResult(
                result.Op,
                MapParameters(result.Params),
                MapParameters(result.ReloadParams),
                outputState,
                outputAudio));
        }

        return new ClapProbeResponse(true, results);
    }

    private static List<ClapProbeParameter>? MapParameters(
        IReadOnlyList<ClapProbeParameterDocument>? parameters)
    {
        if (parameters is null)
        {
            return null;
        }

        var mapped = new List<ClapProbeParameter>(parameters.Count);
        foreach (var parameter in parameters)
        {
            mapped.Add(new ClapProbeParameter(
                parameter.Id,
                parameter.Module,
                parameter.Name,
                parameter.Value,
                parameter.Display,
                parameter.Flags));
        }

        return mapped;
    }

    private (int ExitCode, bool TimedOut) RunWorker(
        string requestPath,
        string responsePath,
        string workingDirectory,
        int timeoutMs,
        CancellationToken cancellationToken)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = _workerExecutable,
            WorkingDirectory = workingDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        startInfo.ArgumentList.Add("plugin-probe");
        startInfo.ArgumentList.Add("--request");
        startInfo.ArgumentList.Add(requestPath);
        startInfo.ArgumentList.Add("--response");
        startInfo.ArgumentList.Add(responsePath);
        ApplyMinimalEnvironment(startInfo);

        using var process = Process.Start(startInfo)
            ?? throw new InvalidOperationException("Could not start the CLAP probe worker process.");
        try
        {
            process.StandardInput.Close();
        }
        catch (IOException)
        {
            // The worker may have exited before reading stdin.
        }

        var stdout = process.StandardOutput.ReadToEndAsync(CancellationToken.None);
        var stderr = process.StandardError.ReadToEndAsync(CancellationToken.None);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(timeoutMs);
        var timedOut = false;
        try
        {
            process.WaitForExitAsync(timeout.Token).GetAwaiter().GetResult();
        }
        catch (OperationCanceledException)
        {
            KillProcessTree(process);
            if (cancellationToken.IsCancellationRequested)
            {
                throw;
            }

            timedOut = true;
        }

        try
        {
            Task.WaitAll([stdout, stderr], DrainTimeoutMs, CancellationToken.None);
        }
        catch (AggregateException)
        {
            // Redirected pipes close with the process; diagnostics are not part of the protocol.
        }

        var exitCode = process.HasExited ? process.ExitCode : -1;
        return (exitCode, timedOut);
    }

    private static void ApplyMinimalEnvironment(ProcessStartInfo startInfo)
    {
        startInfo.Environment.Clear();
        CopyEnvironment(startInfo, "PATH");
        CopyEnvironment(startInfo, "SystemRoot");
        var temp = Environment.GetEnvironmentVariable("TEMP");
        startInfo.Environment["TEMP"] = string.IsNullOrEmpty(temp) ? Path.GetTempPath() : temp;
        CopyEnvironment(startInfo, "TMP");
        // Test hook: forwarded so the parent timeout/kill path can be exercised end to end.
        CopyEnvironment(startInfo, ClapProbeWorker.TestSleepEnvironmentVariable);
    }

    private static void CopyEnvironment(ProcessStartInfo startInfo, string name)
    {
        var value = Environment.GetEnvironmentVariable(name);
        if (!string.IsNullOrEmpty(value))
        {
            startInfo.Environment[name] = value;
        }
    }

    private static void KillProcessTree(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch (Exception exception) when (exception is InvalidOperationException
            or Win32Exception
            or NotSupportedException)
        {
            // The worker may have exited between the check and the kill.
        }

        try
        {
            process.WaitForExit(DrainTimeoutMs);
        }
        catch (InvalidOperationException)
        {
            // No process is associated with this object anymore.
        }
    }

    private static string ResolveWorkerExecutable()
    {
        var processPath = Environment.ProcessPath;
        if (!string.IsNullOrWhiteSpace(processPath))
        {
            var fileName = Path.GetFileName(processPath);
            if (IsWorkerHost(fileName))
            {
                return processPath;
            }
        }

        var executableName = OperatingSystem.IsWindows() ? "dawmerge.exe" : "dawmerge";
        var candidate = Path.Combine(AppContext.BaseDirectory, executableName);
        if (File.Exists(candidate))
        {
            return candidate;
        }

        throw new InvalidOperationException(
            "Could not locate the dawmerge executable used as the CLAP probe worker.");
    }

    // Unix app hosts can have dots in their names. Stripping arbitrary extensions
    // would mistake DAWMerge.Tests for the CLI and re-enter the test runner.
    internal static bool IsWorkerHost(string name) =>
        name.Equals("dawmerge", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("dawmerge.exe", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("DAWMerge.Desktop", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("DAWMerge.Desktop.exe", StringComparison.OrdinalIgnoreCase);

    private static string WriteState(TempWorkspace workspace, string fileName, byte[] state)
    {
        var path = workspace.PathOf(fileName);
        AtomicFile.WriteAllBytes(path, state);
        return path;
    }

    private static string FileSuffix(int index)
    {
        return index.ToString("D3", CultureInfo.InvariantCulture) + ".bin";
    }
}
