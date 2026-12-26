using System.Text.Json;
using System.Text.Json.Nodes;
using ConflictResolutionEngine.Core.Json;

namespace ConflictResolutionEngine.Cli.Output;

/// <summary>
/// One JSON document per invocation. Envelopes always carry <c>schemaVersion</c>, <c>ok</c>,
/// <c>exitCode</c>, the command payload, <c>error</c> and <c>warnings</c> in that fixed order.
/// </summary>
public static class JsonOutput
{
    public const int SchemaVersion = 1;

    public static string Serialize<T>(T value)
    {
        var typeInfo = DawmergeJsonContext.Default.GetTypeInfo(typeof(T))
            ?? throw new InvalidOperationException(
                $"Type '{typeof(T).Name}' is not registered in {nameof(DawmergeJsonContext)}.");
        return JsonSerializer.Serialize(value, typeInfo);
    }

    public static JsonObject ToObject<T>(T value)
    {
        var node = JsonNode.Parse(Serialize(value))
            ?? throw new InvalidOperationException($"Serializing '{typeof(T).Name}' produced no JSON value.");
        return node.AsObject();
    }

    public static JsonObject Error(string code, string message)
    {
        ArgumentException.ThrowIfNullOrEmpty(code);
        ArgumentNullException.ThrowIfNull(message);
        return new JsonObject
        {
            ["code"] = code,
            ["message"] = message,
        };
    }

    public static string Envelope(
        JsonObject? data,
        int exitCode,
        IReadOnlyList<string>? warnings = null,
        JsonObject? error = null)
    {
        var root = new JsonObject
        {
            ["schemaVersion"] = SchemaVersion,
            ["ok"] = exitCode == ExitCodes.Success,
            ["exitCode"] = exitCode,
        };
        if (data is not null)
        {
            foreach (var pair in data)
            {
                root[pair.Key] = pair.Value?.DeepClone();
            }
        }

        root["error"] = error?.DeepClone();
        var warningArray = new JsonArray();
        foreach (var warning in warnings ?? [])
        {
            warningArray.Add(warning);
        }

        root["warnings"] = warningArray;
        return root.ToJsonString();
    }

    public static void WriteEnvelope(
        TextWriter writer,
        JsonObject? data,
        int exitCode,
        IReadOnlyList<string>? warnings = null,
        JsonObject? error = null)
    {
        ArgumentNullException.ThrowIfNull(writer);
        writer.WriteLine(Envelope(data, exitCode, warnings, error));
    }
}
