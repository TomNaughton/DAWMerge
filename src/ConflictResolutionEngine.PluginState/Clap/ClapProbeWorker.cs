using System.Globalization;
using ConflictResolutionEngine.Native.Io;
using ConflictResolutionEngine.PluginState.Text;

namespace ConflictResolutionEngine.PluginState.Clap;

/// <summary>
/// Runs one v1 probe request document inside the isolated worker process: validates the plugin
/// path (under the allowed root and outside any directory containing <c>.git</c>), executes the
/// inspect/resynthesize operations with a fresh plugin instance per state blob and writes the
/// response atomically. Test hook: <c>DAWMERGE_TEST_PROBE_SLEEP_MS</c> delays execution so the
/// parent timeout/kill path can be exercised.
/// </summary>
public static class ClapProbeWorker
{
    public const string TestSleepEnvironmentVariable = "DAWMERGE_TEST_PROBE_SLEEP_MS";

    private const int MaxTestSleepMs = 120_000;

    /// <summary>Runs the worker for request/response files; returns 0 when the response is ok, else 1.</summary>
    public static int Run(string requestPath, string responsePath)
    {
        ArgumentException.ThrowIfNullOrEmpty(requestPath);
        ArgumentException.ThrowIfNullOrEmpty(responsePath);
        ClapProbeResponseDocument response;
        try
        {
            SleepForTestHook();
            var request = ClapProbeProtocol.ParseRequest(File.ReadAllText(requestPath));
            response = Execute(request);
        }
        catch (ClapProbeException exception)
        {
            response = Failure(exception.Code, exception.Message);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            response = Failure(ClapProbeProtocol.Unsupported, exception.Message);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            response = Failure(ClapProbeProtocol.PluginCrashed, exception.Message);
        }

        try
        {
            var directory = Path.GetDirectoryName(Path.GetFullPath(responsePath));
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            AtomicFile.WriteAllText(responsePath, ClapProbeProtocol.SerializeResponse(response));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return 1;
        }

        return response.Ok ? 0 : 1;
    }

    private static ClapProbeResponseDocument Execute(ClapProbeRequestDocument request)
    {
        string pluginPath;
        try
        {
            pluginPath = PathSafety.EnsureUnder(request.AllowedRoot, request.PluginPath);
        }
        catch (ArgumentException exception)
        {
            throw new ClapProbeException(ClapProbeProtocol.ProbeDenied, exception.Message);
        }

        if (ClapProbePolicy.IsInsideGitWorkTree(pluginPath))
        {
            throw new ClapProbeException(
                ClapProbeProtocol.ProbeDenied,
                $"Plugin path '{pluginPath}' is inside a Git work tree; repository paths are never probed.");
        }

        var results = new List<ClapProbeResultDocument>(request.Operations.Count);
        foreach (var operation in request.Operations)
        {
            results.Add(ExecuteOperation(request, pluginPath, operation));
        }

        return new ClapProbeResponseDocument(true, results, null);
    }

    private static ClapProbeResultDocument ExecuteOperation(
        ClapProbeRequestDocument request,
        string pluginPath,
        ClapProbeOperationDocument operation)
    {
        switch (operation.Op)
        {
            case ClapProbeProtocol.OpInspect:
            {
                var state = ReadStateFile(operation.StatePath, ClapProbeProtocol.LoadFailed, "state");
                using var session = ClapProbeSession.Create(pluginPath, request.AllowedRoot, request.PluginId);
                session.LoadState(state);
                return new ClapProbeResultDocument(operation.Op, Params: ToDocuments(session.ReadParameters()));
            }

            case ClapProbeProtocol.OpResynthesize:
            {
                var baseState = ReadStateFile(operation.BaseStatePath, ClapProbeProtocol.LoadFailed, "base state");
                var outputStatePath = RequireOutputPath(operation.OutputStatePath, "resynthesize");
                var edits = operation.Edits ?? [];
                byte[] saved;
                using (var session = ClapProbeSession.Create(pluginPath, request.AllowedRoot, request.PluginId))
                {
                    session.LoadState(baseState);
                    if (edits.Count > 0)
                    {
                        var parameterEdits = new List<ParameterEdit>(edits.Count);
                        foreach (var edit in edits)
                        {
                            parameterEdits.Add(new ParameterEdit(edit.Id, edit.Value));
                        }

                        session.ApplyParameterEdits(parameterEdits);
                    }

                    saved = session.SaveState();
                }

                AtomicFile.WriteAllBytes(outputStatePath, saved);
                using var reload = ClapProbeSession.Create(pluginPath, request.AllowedRoot, request.PluginId);
                reload.LoadState(saved);
                return new ClapProbeResultDocument(operation.Op, ReloadParams: ToDocuments(reload.ReadParameters()));
            }

            case ClapProbeProtocol.OpRender:
            {
                var state = ReadStateFile(operation.StatePath, ClapProbeProtocol.LoadFailed, "state");
                var stimulus = operation.Stimulus
                    ?? throw new ClapProbeException(ClapProbeProtocol.Unsupported, "The render operation requires a stimulus.");
                var seconds = operation.Seconds ?? ClapRenderStimulus.DefaultSeconds;
                var sampleRate = operation.SampleRate ?? ClapRenderStimulus.DefaultSampleRate;
                var outputAudioPath = RequireOutputPath(operation.OutputAudioPath, "render");
                byte[] audio;
                using (var session = ClapProbeSession.Create(pluginPath, request.AllowedRoot, request.PluginId))
                {
                    session.LoadState(state);
                    audio = session.Render(stimulus, seconds, sampleRate);
                }

                AtomicFile.WriteAllBytes(outputAudioPath, audio);
                return new ClapProbeResultDocument(operation.Op, OutputAudioPath: outputAudioPath);
            }

            default:
                throw new ClapProbeException(ClapProbeProtocol.Unsupported, $"Unknown probe operation '{operation.Op}'.");
        }
    }

    private static byte[] ReadStateFile(string? path, string errorCode, string label)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path))
        {
            throw new ClapProbeException(
                ClapProbeProtocol.Unsupported,
                $"The {label} path is missing or not absolute.");
        }

        FileInfo info;
        try
        {
            info = new FileInfo(path);
            if (!info.Exists)
            {
                throw new ClapProbeException(errorCode, $"The {label} file '{path}' does not exist.");
            }
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
            throw new ClapProbeException(errorCode, exception.Message);
        }

        if (info.Length > ClapProbeProtocol.MaxStateBytes)
        {
            throw new ClapProbeException(
                errorCode,
                $"The {label} file exceeds {ClapProbeProtocol.MaxStateBytes} bytes.");
        }

        try
        {
            return File.ReadAllBytes(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw new ClapProbeException(errorCode, exception.Message);
        }
    }

    private static string RequireOutputPath(string? path, string operation)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path))
        {
            throw new ClapProbeException(
                ClapProbeProtocol.Unsupported,
                $"The {operation} operation requires an absolute output path.");
        }

        return path;
    }

    private static List<ClapProbeParameterDocument> ToDocuments(IReadOnlyList<PluginParameterValue> parameters)
    {
        var documents = new List<ClapProbeParameterDocument>(parameters.Count);
        foreach (var parameter in parameters)
        {
            var value = parameter.Normalized ?? parameter.Plain ?? double.NaN;
            if (!double.IsFinite(value))
            {
                throw new ClapProbeException(
                    ClapProbeProtocol.Unsupported,
                    $"Parameter '{parameter.Id}' reported a non-finite value.");
            }

            documents.Add(new ClapProbeParameterDocument(
                parameter.Id,
                parameter.Module ?? string.Empty,
                parameter.Name ?? string.Empty,
                value,
                parameter.Display,
                ClapProbeIntrospector.FormatFlags(parameter.Flags)));
        }

        return documents;
    }

    private static void SleepForTestHook()
    {
        var raw = Environment.GetEnvironmentVariable(TestSleepEnvironmentVariable);
        if (!int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var milliseconds)
            || milliseconds <= 0)
        {
            return;
        }

        Thread.Sleep(Math.Min(milliseconds, MaxTestSleepMs));
    }

    private static ClapProbeResponseDocument Failure(string code, string message)
    {
        return new ClapProbeResponseDocument(false, [], new ClapProbeErrorDocument(code, message));
    }
}
