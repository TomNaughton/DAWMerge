using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace ConflictResolutionEngine.PluginState.Clap;

/// <summary>Error raised by the CLAP probe stack; <see cref="Code"/> is one of the protocol error codes.</summary>
public sealed class ClapProbeException : Exception
{
    public ClapProbeException(string code, string message)
        : base(message)
    {
        Code = code;
    }

    public string Code { get; }
}

/// <summary>One parameter edit sent to the resynthesize operation.</summary>
public sealed record ClapProbeParameterEdit(string Id, double Value);

/// <summary>One parameter value reported by the probe (<c>value</c> and its plugin-provided display text).</summary>
public sealed record ClapProbeParameter(
    string Id,
    string Module,
    string Name,
    double Value,
    string Display,
    IReadOnlyList<string> Flags);

/// <summary>One probe command; only the fields relevant for <see cref="Op"/> are set.</summary>
public sealed record ClapProbeOperation
{
    public required string Op { get; init; }

    public byte[]? State { get; init; }

    public byte[]? BaseState { get; init; }

    public IReadOnlyList<ClapProbeParameterEdit>? Edits { get; init; }

    public string? Stimulus { get; init; }

    public double? Seconds { get; init; }

    public int? SampleRate { get; init; }

    public static ClapProbeOperation Inspect(byte[] state)
        => new() { Op = ClapProbeProtocol.OpInspect, State = state };

    public static ClapProbeOperation Resynthesize(byte[] baseState, IReadOnlyList<ClapProbeParameterEdit> edits)
        => new() { Op = ClapProbeProtocol.OpResynthesize, BaseState = baseState, Edits = edits };

    public static ClapProbeOperation Render(byte[] state, string stimulus, double seconds, int sampleRate)
        => new()
        {
            Op = ClapProbeProtocol.OpRender,
            State = state,
            Stimulus = stimulus,
            Seconds = seconds,
            SampleRate = sampleRate,
        };
}

/// <summary>Result of one probe operation: parsed parameters, reload parameters, state or audio bytes.</summary>
public sealed record ClapProbeOperationResult(
    string Op,
    IReadOnlyList<ClapProbeParameter>? Params = null,
    IReadOnlyList<ClapProbeParameter>? ReloadParams = null,
    byte[]? OutputState = null,
    byte[]? OutputAudio = null);

public sealed record ClapProbeError(string Code, string Message);

/// <summary>Client-side response of one probe invocation: results or one explicit protocol error.</summary>
public sealed record ClapProbeResponse(
    bool Ok,
    IReadOnlyList<ClapProbeOperationResult> Results,
    ClapProbeError? Error = null)
{
    public static ClapProbeResponse Failure(string code, string message)
        => new(false, [], new ClapProbeError(code, message));

    public static ClapProbeResponse Success(IReadOnlyList<ClapProbeOperationResult> results)
        => new(true, results);
}

/// <summary>Client-side request of one process-isolated probe invocation (state blobs travel as bytes).</summary>
public sealed record ClapProbeRequest(
    string PluginPath,
    string AllowedRoot,
    string? PluginId,
    int TimeoutMs,
    IReadOnlyList<ClapProbeOperation> Operations);

/// <summary>Wire parameter record of the v1 JSON protocol.</summary>
public sealed record ClapProbeParameterDocument(
    string Id,
    string Module,
    string Name,
    double Value,
    string Display,
    IReadOnlyList<string> Flags);

/// <summary>Wire operation of the v1 JSON protocol: state blobs are file paths inside the worker workspace.</summary>
public sealed record ClapProbeOperationDocument(
    string Op,
    string? StatePath = null,
    string? BaseStatePath = null,
    IReadOnlyList<ClapProbeParameterEdit>? Edits = null,
    string? OutputStatePath = null,
    string? Stimulus = null,
    double? Seconds = null,
    int? SampleRate = null,
    string? OutputAudioPath = null);

/// <summary>Wire request document of the v1 JSON protocol (<c>schemaVersion</c> 1).</summary>
public sealed record ClapProbeRequestDocument(
    int SchemaVersion,
    string PluginPath,
    string AllowedRoot,
    string? PluginId,
    int TimeoutMs,
    IReadOnlyList<ClapProbeOperationDocument> Operations);

/// <summary>Wire result document of the v1 JSON protocol.</summary>
public sealed record ClapProbeResultDocument(
    string Op,
    IReadOnlyList<ClapProbeParameterDocument>? Params = null,
    IReadOnlyList<ClapProbeParameterDocument>? ReloadParams = null,
    string? OutputAudioPath = null);

public sealed record ClapProbeErrorDocument(string Code, string Message);

/// <summary>Wire response document of the v1 JSON protocol.</summary>
public sealed record ClapProbeResponseDocument(
    bool Ok,
    IReadOnlyList<ClapProbeResultDocument> Results,
    ClapProbeErrorDocument? Error = null);

/// <summary>
/// Version 1 JSON protocol between <see cref="ProcessClapProbeClient"/> and
/// <see cref="ClapProbeWorker"/>: request/response documents, round-trip serialization and
/// validation (schema version, known operations, required fields per operation). Error codes:
/// <c>probe-denied</c>, <c>unsupported</c>, <c>load-failed</c>, <c>apply-failed</c>,
/// <c>plugin-crashed</c>.
/// </summary>
public static class ClapProbeProtocol
{
    public const int SchemaVersion = 1;
    public const string OpInspect = "inspect";
    public const string OpResynthesize = "resynthesize";
    public const string OpRender = "render";
    public const string ProbeDenied = "probe-denied";
    public const string Unsupported = "unsupported";
    public const string LoadFailed = "load-failed";
    public const string ApplyFailed = "apply-failed";
    public const string PluginCrashed = "plugin-crashed";
    public const long MaxStateBytes = 64L * 1024 * 1024;

    public static bool IsKnownOperation(string? op)
    {
        return string.Equals(op, OpInspect, StringComparison.Ordinal)
            || string.Equals(op, OpResynthesize, StringComparison.Ordinal)
            || string.Equals(op, OpRender, StringComparison.Ordinal);
    }

    public static string SerializeRequest(ClapProbeRequestDocument request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var root = new JsonObject
        {
            ["schemaVersion"] = request.SchemaVersion,
            ["pluginPath"] = request.PluginPath,
            ["allowedRoot"] = request.AllowedRoot,
        };
        if (request.PluginId is not null)
        {
            root["pluginId"] = request.PluginId;
        }

        root["timeoutMs"] = request.TimeoutMs;
        var operations = new JsonArray();
        foreach (var operation in request.Operations)
        {
            var item = new JsonObject { ["op"] = operation.Op };
            if (operation.StatePath is not null)
            {
                item["statePath"] = operation.StatePath;
            }

            if (operation.BaseStatePath is not null)
            {
                item["baseStatePath"] = operation.BaseStatePath;
            }

            if (operation.Edits is not null)
            {
                var edits = new JsonArray();
                foreach (var edit in operation.Edits)
                {
                    if (!double.IsFinite(edit.Value))
                    {
                        throw new ClapProbeException(
                            Unsupported,
                            $"Parameter edit for '{edit.Id}' is not a finite number.");
                    }

                    edits.Add(new JsonObject { ["id"] = edit.Id, ["value"] = edit.Value });
                }

                item["edits"] = edits;
            }

            if (operation.OutputStatePath is not null)
            {
                item["outputStatePath"] = operation.OutputStatePath;
            }

            if (operation.Stimulus is not null)
            {
                item["stimulus"] = operation.Stimulus;
            }

            if (operation.Seconds is { } seconds)
            {
                item["seconds"] = seconds;
            }

            if (operation.SampleRate is { } sampleRate)
            {
                item["sampleRate"] = sampleRate;
            }

            if (operation.OutputAudioPath is not null)
            {
                item["outputAudioPath"] = operation.OutputAudioPath;
            }

            operations.Add(item);
        }

        root["operations"] = operations;
        return root.ToJsonString();
    }

    public static ClapProbeRequestDocument ParseRequest(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        using var document = ParseDocument(json, "request");
        var root = document.RootElement;
        RequireObject(root, "probe request");
        var schemaVersion = RequireInt(root, "schemaVersion", "probe request");
        if (schemaVersion != SchemaVersion)
        {
            throw new ClapProbeException(
                Unsupported,
                $"Unsupported probe schema version {schemaVersion}; expected {SchemaVersion}.");
        }

        var pluginPath = RequireNonEmptyString(root, "pluginPath", "probe request");
        var allowedRoot = RequireNonEmptyString(root, "allowedRoot", "probe request");
        var pluginId = OptionalString(root, "pluginId", "probe request");
        var timeoutMs = RequireInt(root, "timeoutMs", "probe request");
        if (timeoutMs <= 0)
        {
            throw new ClapProbeException(Unsupported, "Probe request field 'timeoutMs' must be positive.");
        }

        if (!root.TryGetProperty("operations", out var operationsElement)
            || operationsElement.ValueKind != JsonValueKind.Array)
        {
            throw new ClapProbeException(Unsupported, "Probe request field 'operations' must be an array.");
        }

        var operations = new List<ClapProbeOperationDocument>();
        var index = 0;
        foreach (var item in operationsElement.EnumerateArray())
        {
            operations.Add(ParseOperation(item, index));
            index++;
        }

        return new ClapProbeRequestDocument(schemaVersion, pluginPath, allowedRoot, pluginId, timeoutMs, operations);
    }

    public static string SerializeResponse(ClapProbeResponseDocument response)
    {
        ArgumentNullException.ThrowIfNull(response);
        var root = new JsonObject { ["ok"] = response.Ok };
        var results = new JsonArray();
        foreach (var result in response.Results)
        {
            var item = new JsonObject { ["op"] = result.Op };
            if (result.Params is not null)
            {
                item["params"] = SerializeParameters(result.Params);
            }

            if (result.ReloadParams is not null)
            {
                item["reloadParams"] = SerializeParameters(result.ReloadParams);
            }

            if (result.OutputAudioPath is not null)
            {
                item["outputAudioPath"] = result.OutputAudioPath;
            }

            results.Add(item);
        }

        root["results"] = results;
        if (response.Error is not null)
        {
            root["error"] = new JsonObject
            {
                ["code"] = response.Error.Code,
                ["message"] = response.Error.Message,
            };
        }

        return root.ToJsonString();
    }

    public static ClapProbeResponseDocument ParseResponse(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        using var document = ParseDocument(json, "response");
        var root = document.RootElement;
        RequireObject(root, "probe response");
        if (!root.TryGetProperty("ok", out var okElement)
            || (okElement.ValueKind != JsonValueKind.True && okElement.ValueKind != JsonValueKind.False))
        {
            throw new ClapProbeException(Unsupported, "Probe response field 'ok' must be a boolean.");
        }

        var ok = okElement.GetBoolean();
        if (!root.TryGetProperty("results", out var resultsElement)
            || resultsElement.ValueKind != JsonValueKind.Array)
        {
            throw new ClapProbeException(Unsupported, "Probe response field 'results' must be an array.");
        }

        var results = new List<ClapProbeResultDocument>();
        var index = 0;
        foreach (var item in resultsElement.EnumerateArray())
        {
            results.Add(ParseResult(item, index));
            index++;
        }

        ClapProbeErrorDocument? error = null;
        if (root.TryGetProperty("error", out var errorElement) && errorElement.ValueKind != JsonValueKind.Null)
        {
            RequireObject(errorElement, "probe response error");
            error = new ClapProbeErrorDocument(
                RequireNonEmptyString(errorElement, "code", "probe response", "error"),
                RequireString(errorElement, "message", "probe response", "error"));
        }

        return new ClapProbeResponseDocument(ok, results, error);
    }

    private static ClapProbeOperationDocument ParseOperation(JsonElement element, int index)
    {
        var path = string.Create(CultureInfo.InvariantCulture, $"operations[{index}]");
        RequireObject(element, "probe request " + path);
        var op = RequireNonEmptyString(element, "op", "probe request", path);
        if (!IsKnownOperation(op))
        {
            throw new ClapProbeException(Unsupported, $"Unknown probe operation '{op}'.");
        }

        switch (op)
        {
            case OpInspect:
                return new ClapProbeOperationDocument(
                    op,
                    StatePath: RequireNonEmptyString(element, "statePath", "probe request", path));

            case OpResynthesize:
            {
                var baseStatePath = RequireNonEmptyString(element, "baseStatePath", "probe request", path);
                var outputStatePath = RequireNonEmptyString(element, "outputStatePath", "probe request", path);
                if (!element.TryGetProperty("edits", out var editsElement)
                    || editsElement.ValueKind != JsonValueKind.Array)
                {
                    throw new ClapProbeException(
                        Unsupported,
                        $"Probe request field '{path}.edits' must be an array.");
                }

                var edits = new List<ClapProbeParameterEdit>();
                var editIndex = 0;
                foreach (var editElement in editsElement.EnumerateArray())
                {
                    var editPath = string.Create(CultureInfo.InvariantCulture, $"{path}.edits[{editIndex}]");
                    RequireObject(editElement, "probe request " + editPath);
                    edits.Add(new ClapProbeParameterEdit(
                        RequireNonEmptyString(editElement, "id", "probe request", editPath),
                        RequireFiniteDouble(editElement, "value", "probe request", editPath)));
                    editIndex++;
                }

                return new ClapProbeOperationDocument(
                    op,
                    BaseStatePath: baseStatePath,
                    Edits: edits,
                    OutputStatePath: outputStatePath);
            }

            case OpRender:
            {
                var statePath = RequireNonEmptyString(element, "statePath", "probe request", path);
                var stimulus = RequireNonEmptyString(element, "stimulus", "probe request", path);
                var seconds = RequireFiniteDouble(element, "seconds", "probe request", path);
                if (seconds <= 0)
                {
                    throw new ClapProbeException(Unsupported, $"Probe request field '{path}.seconds' must be positive.");
                }

                var sampleRate = RequireInt(element, "sampleRate", "probe request", path);
                if (sampleRate <= 0)
                {
                    throw new ClapProbeException(Unsupported, $"Probe request field '{path}.sampleRate' must be positive.");
                }

                var outputAudioPath = RequireNonEmptyString(element, "outputAudioPath", "probe request", path);
                return new ClapProbeOperationDocument(
                    op,
                    StatePath: statePath,
                    Stimulus: stimulus,
                    Seconds: seconds,
                    SampleRate: sampleRate,
                    OutputAudioPath: outputAudioPath);
            }

            default:
                throw new ClapProbeException(Unsupported, $"Unknown probe operation '{op}'.");
        }
    }

    private static ClapProbeResultDocument ParseResult(JsonElement element, int index)
    {
        var path = string.Create(CultureInfo.InvariantCulture, $"results[{index}]");
        RequireObject(element, "probe response " + path);
        var op = RequireNonEmptyString(element, "op", "probe response", path);
        if (!IsKnownOperation(op))
        {
            throw new ClapProbeException(Unsupported, $"Unknown probe result operation '{op}'.");
        }

        var parameters = OptionalParameters(element, "params", path);
        var reloadParameters = OptionalParameters(element, "reloadParams", path);
        var outputAudioPath = OptionalString(element, "outputAudioPath", "probe response", path);
        return new ClapProbeResultDocument(op, parameters, reloadParameters, outputAudioPath);
    }

    private static JsonArray SerializeParameters(IReadOnlyList<ClapProbeParameterDocument> parameters)
    {
        var array = new JsonArray();
        foreach (var parameter in parameters)
        {
            if (!double.IsFinite(parameter.Value))
            {
                throw new ClapProbeException(
                    Unsupported,
                    $"Parameter '{parameter.Id}' has a non-finite value.");
            }

            var flags = new JsonArray();
            foreach (var flag in parameter.Flags)
            {
                flags.Add(flag);
            }

            array.Add(new JsonObject
            {
                ["id"] = parameter.Id,
                ["module"] = parameter.Module,
                ["name"] = parameter.Name,
                ["value"] = parameter.Value,
                ["display"] = parameter.Display,
                ["flags"] = flags,
            });
        }

        return array;
    }

    private static List<ClapProbeParameterDocument>? OptionalParameters(
        JsonElement element,
        string name,
        string resultPath)
    {
        if (!element.TryGetProperty(name, out var value) || value.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        if (value.ValueKind != JsonValueKind.Array)
        {
            throw new ClapProbeException(
                Unsupported,
                $"Probe response field '{resultPath}.{name}' must be an array.");
        }

        var parameters = new List<ClapProbeParameterDocument>();
        var index = 0;
        foreach (var item in value.EnumerateArray())
        {
            var parameterPath = string.Create(
                CultureInfo.InvariantCulture,
                $"{resultPath}.{name}[{index}]");
            parameters.Add(ParseParameter(item, parameterPath));
            index++;
        }

        return parameters;
    }

    private static ClapProbeParameterDocument ParseParameter(JsonElement element, string path)
    {
        RequireObject(element, "probe response " + path);
        var id = RequireNonEmptyString(element, "id", "probe response", path);
        var module = RequireString(element, "module", "probe response", path);
        var name = RequireString(element, "name", "probe response", path);
        var value = RequireFiniteDouble(element, "value", "probe response", path);
        var display = RequireString(element, "display", "probe response", path);
        if (!element.TryGetProperty("flags", out var flagsElement)
            || flagsElement.ValueKind != JsonValueKind.Array)
        {
            throw new ClapProbeException(
                Unsupported,
                $"Probe response field '{path}.flags' must be an array.");
        }

        var flags = new List<string>();
        var flagIndex = 0;
        foreach (var flag in flagsElement.EnumerateArray())
        {
            if (flag.ValueKind != JsonValueKind.String)
            {
                throw new ClapProbeException(
                    Unsupported,
                    $"Probe response field '{path}.flags[{flagIndex}]' must be a string.");
            }

            flags.Add(flag.GetString() ?? string.Empty);
            flagIndex++;
        }

        return new ClapProbeParameterDocument(id, module, name, value, display, flags);
    }

    private static JsonDocument ParseDocument(string json, string what)
    {
        try
        {
            return JsonDocument.Parse(json);
        }
        catch (JsonException exception)
        {
            throw new ClapProbeException(Unsupported, $"Invalid probe {what} JSON: {exception.Message}");
        }
    }

    private static void RequireObject(JsonElement element, string what)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            throw new ClapProbeException(Unsupported, $"The {what} must be a JSON object.");
        }
    }

    private static string RequireNonEmptyString(JsonElement element, string name, string owner, string? path = null)
    {
        var field = FieldName(path, name);
        if (!element.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.String)
        {
            throw new ClapProbeException(Unsupported, $"{owner} field '{field}' must be a string.");
        }

        var text = value.GetString() ?? string.Empty;
        if (text.Length == 0)
        {
            throw new ClapProbeException(Unsupported, $"{owner} field '{field}' must not be empty.");
        }

        return text;
    }

    private static string RequireString(JsonElement element, string name, string owner, string? path = null)
    {
        var field = FieldName(path, name);
        if (!element.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.String)
        {
            throw new ClapProbeException(Unsupported, $"{owner} field '{field}' must be a string.");
        }

        return value.GetString() ?? string.Empty;
    }

    private static string? OptionalString(JsonElement element, string name, string owner, string? path = null)
    {
        if (!element.TryGetProperty(name, out var value) || value.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        var field = FieldName(path, name);
        if (value.ValueKind != JsonValueKind.String)
        {
            throw new ClapProbeException(Unsupported, $"{owner} field '{field}' must be a string.");
        }

        return value.GetString();
    }

    private static int RequireInt(JsonElement element, string name, string owner, string? path = null)
    {
        var field = FieldName(path, name);
        if (!element.TryGetProperty(name, out var value)
            || value.ValueKind != JsonValueKind.Number
            || !value.TryGetInt32(out var number))
        {
            throw new ClapProbeException(Unsupported, $"{owner} field '{field}' must be a 32-bit integer.");
        }

        return number;
    }

    private static double RequireFiniteDouble(JsonElement element, string name, string owner, string? path = null)
    {
        var field = FieldName(path, name);
        if (!element.TryGetProperty(name, out var value)
            || value.ValueKind != JsonValueKind.Number
            || !value.TryGetDouble(out var number)
            || !double.IsFinite(number))
        {
            throw new ClapProbeException(Unsupported, $"{owner} field '{field}' must be a finite number.");
        }

        return number;
    }

    private static string FieldName(string? path, string name)
    {
        return path is null ? name : path + "." + name;
    }
}
