using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using ConflictResolutionEngine.Core.Model;

namespace ConflictResolutionEngine.PluginState.Text;

/// <summary>
/// Parameter codec for self-describing JSON state (<c>json.leaves</c>). Leaves are addressed by
/// object path (<c>a.b.c</c>), index (<c>a[0]</c>) or, when array elements are objects with a unique
/// string <c>id</c>/<c>name</c>, by that key (<c>a[id=xyz].gain</c>). Numbers and bools map to
/// <c>Normalized</c>/<c>Plain</c> (bools as 1/0); strings and null map to <c>Display</c> only.
/// <see cref="TryApply"/> clones the tree, re-serialises it indented (UTF-8, no BOM) and requires the
/// re-decoded snapshot to equal the original except for the edited parameters; otherwise it fails
/// with <c>codec.roundtrip-unsafe</c>.
/// </summary>
public sealed class JsonStateCodec : IParameterMapCodec
{
    public const string MethodName = "json.leaves";
    public const string RoundtripUnsafe = "codec.roundtrip-unsafe";

    private static readonly string[] ArrayKeyProperties = ["id", "name"];
    private static readonly JsonSerializerOptions IndentedOptions = new() { WriteIndented = true };

    private enum JsonLeafKind
    {
        Number,
        Bool,
        String,
        Null,
    }

    private enum JsonStepKind
    {
        Property,
        Index,
    }

    public string Method => MethodName;

    public bool TryDecode(byte[] payload, out ParameterSnapshot? snapshot, out string? reason)
    {
        ArgumentNullException.ThrowIfNull(payload);
        return TryDecodePayload(payload, out _, out snapshot, out reason);
    }

    private static bool TryDecodePayload(
        byte[] payload,
        out List<JsonLeaf>? leaves,
        out ParameterSnapshot? snapshot,
        out string? reason)
    {
        leaves = null;
        snapshot = null;
        reason = null;
        List<JsonLeaf>? collected;
        try
        {
            using var document = JsonDocument.Parse(payload);
            collected = FlattenRoot(document.RootElement, out var flattenReason);
            if (collected is null)
            {
                reason = flattenReason;
                return false;
            }
        }
        catch (JsonException exception)
        {
            reason = "json.invalid: " + exception.Message;
            return false;
        }
        catch (InvalidOperationException exception)
        {
            reason = "json.invalid-string: " + exception.Message;
            return false;
        }

        var parameters = new PluginParameterValue[collected.Count];
        for (var index = 0; index < collected.Count; index++)
        {
            parameters[index] = collected[index].Value;
        }

        leaves = collected;
        snapshot = new ParameterSnapshot(MethodName, parameters, IsComplete: true, ContentHash.Of(payload));
        return true;
    }

    private static List<JsonLeaf>? FlattenRoot(JsonElement root, out string? reason)
    {
        reason = null;
        var leaves = new List<JsonLeaf>();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        if (root.ValueKind is JsonValueKind.Object or JsonValueKind.Array)
        {
            return VisitContainer(root, string.Empty, [], leaves, ids, out reason) ? leaves : null;
        }

        return AddLeaf(root, "$", null, "$", [], leaves, ids, out reason) ? leaves : null;
    }

    private static bool VisitContainer(
        JsonElement element,
        string path,
        List<JsonStep> steps,
        List<JsonLeaf> leaves,
        HashSet<string> ids,
        out string? reason)
    {
        reason = null;
        if (element.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in element.EnumerateObject())
            {
                var childPath = path.Length == 0 ? property.Name : path + "." + property.Name;
                var childSteps = Append(steps, new JsonStep(JsonStepKind.Property, property.Name, 0));
                if (property.Value.ValueKind is JsonValueKind.Object or JsonValueKind.Array)
                {
                    if (!VisitContainer(property.Value, childPath, childSteps, leaves, ids, out reason))
                    {
                        return false;
                    }
                }
                else if (!AddLeaf(
                    property.Value,
                    childPath,
                    path.Length == 0 ? null : path,
                    property.Name,
                    childSteps,
                    leaves,
                    ids,
                    out reason))
                {
                    return false;
                }
            }

            return true;
        }

        var keyProperty = ArrayKeyProperty(element);
        var index = 0;
        foreach (var item in element.EnumerateArray())
        {
            var bracket = keyProperty is not null
                ? "[" + keyProperty + "=" + (item.GetProperty(keyProperty).GetString() ?? string.Empty) + "]"
                : "[" + index.ToString(CultureInfo.InvariantCulture) + "]";
            var childPath = path + bracket;
            var childSteps = Append(steps, new JsonStep(JsonStepKind.Index, null, index));
            if (item.ValueKind is JsonValueKind.Object or JsonValueKind.Array)
            {
                if (!VisitContainer(item, childPath, childSteps, leaves, ids, out reason))
                {
                    return false;
                }
            }
            else if (!AddLeaf(item, childPath, path.Length == 0 ? null : path, bracket, childSteps, leaves, ids, out reason))
            {
                return false;
            }

            index++;
        }

        return true;
    }

    private static string? ArrayKeyProperty(JsonElement array)
    {
        var elements = 0;
        foreach (var item in array.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            elements++;
        }

        if (elements == 0)
        {
            return null;
        }

        foreach (var property in ArrayKeyProperties)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var usable = true;
            foreach (var item in array.EnumerateArray())
            {
                if (!item.TryGetProperty(property, out var keyElement) || keyElement.ValueKind != JsonValueKind.String)
                {
                    usable = false;
                    break;
                }

                var key = keyElement.GetString();
                if (key is null || !seen.Add(key))
                {
                    usable = false;
                    break;
                }
            }

            if (usable)
            {
                return property;
            }
        }

        return null;
    }

    private static bool AddLeaf(
        JsonElement value,
        string id,
        string? module,
        string? name,
        List<JsonStep> steps,
        List<JsonLeaf> leaves,
        HashSet<string> ids,
        out string? reason)
    {
        reason = null;
        if (!ids.Add(id))
        {
            reason = $"json.duplicate-id: '{id}'";
            return false;
        }

        PluginParameterValue parameter;
        JsonLeafKind kind;
        switch (value.ValueKind)
        {
            case JsonValueKind.Number:
                if (!value.TryGetDouble(out var number))
                {
                    reason = $"json.number-range: '{id}'";
                    return false;
                }

                parameter = new PluginParameterValue(
                    id,
                    module,
                    name,
                    number,
                    number,
                    ParameterSnapshotComparer.FormatNumber(number));
                kind = JsonLeafKind.Number;
                break;
            case JsonValueKind.True:
            case JsonValueKind.False:
                var boolean = value.GetBoolean();
                parameter = new PluginParameterValue(
                    id,
                    module,
                    name,
                    boolean ? 1 : 0,
                    boolean ? 1 : 0,
                    boolean ? "true" : "false");
                kind = JsonLeafKind.Bool;
                break;
            case JsonValueKind.String:
                parameter = new PluginParameterValue(id, module, name, null, null, value.GetString() ?? string.Empty);
                kind = JsonLeafKind.String;
                break;
            case JsonValueKind.Null:
                parameter = new PluginParameterValue(id, module, name, null, null, "null");
                kind = JsonLeafKind.Null;
                break;
            default:
                reason = $"json.unsupported-value: '{id}'";
                return false;
        }

        leaves.Add(new JsonLeaf(parameter, kind, [.. steps]));
        return true;
    }

    private static List<JsonStep> Append(List<JsonStep> steps, JsonStep step)
    {
        var copy = new List<JsonStep>(steps.Count + 1);
        copy.AddRange(steps);
        copy.Add(step);
        return copy;
    }

    private readonly record struct JsonStep(JsonStepKind Kind, string? Property, int Index);

    private sealed record JsonLeaf(PluginParameterValue Value, JsonLeafKind Kind, JsonStep[] Steps);

    public bool TryApply(byte[] payload, IReadOnlyList<ParameterEdit> edits, out byte[]? result, out string? reason)
    {
        ArgumentNullException.ThrowIfNull(payload);
        ArgumentNullException.ThrowIfNull(edits);
        result = null;
        reason = null;
        if (!TryDecodePayload(payload, out var leaves, out var original, out reason) || leaves is null || original is null)
        {
            return false;
        }

        if (edits.Count == 0)
        {
            result = [.. payload];
            return true;
        }

        var leafById = new Dictionary<string, JsonLeaf>(leaves.Count, StringComparer.Ordinal);
        foreach (var leaf in leaves)
        {
            leafById[leaf.Value.Id] = leaf;
        }

        JsonNode? root;
        try
        {
            root = JsonNode.Parse(payload);
        }
        catch (Exception exception) when (exception is JsonException or ArgumentException or InvalidOperationException)
        {
            reason = $"{RoundtripUnsafe}: cloning the tree failed ({exception.Message})";
            return false;
        }

        if (root is null)
        {
            reason = $"{RoundtripUnsafe}: the payload did not produce a JSON tree";
            return false;
        }

        var edited = new Dictionary<string, ParameterEdit>(StringComparer.Ordinal);
        foreach (var edit in edits)
        {
            ArgumentNullException.ThrowIfNull(edit);
            if (!leafById.TryGetValue(edit.Id, out var leaf))
            {
                reason = $"json.leaf-missing: '{edit.Id}'";
                return false;
            }

            if (!edited.TryAdd(edit.Id, edit))
            {
                reason = $"json.duplicate-edit: '{edit.Id}'";
                return false;
            }

            if (!TryApplyEdit(root, leaf, edit, out reason))
            {
                return false;
            }
        }

        byte[] serialized;
        try
        {
            serialized = Encoding.UTF8.GetBytes(root.ToJsonString(IndentedOptions));
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or JsonException)
        {
            reason = $"{RoundtripUnsafe}: re-serialisation failed ({exception.Message})";
            return false;
        }

        if (!TryDecodePayload(serialized, out _, out var redecoded, out var decodeReason) || redecoded is null)
        {
            reason = $"{RoundtripUnsafe}: re-decoded payload is invalid ({decodeReason})";
            return false;
        }

        if (!Verify(original, redecoded, edited))
        {
            reason = $"{RoundtripUnsafe}: re-decoded snapshot differs from the original outside the edited parameters";
            return false;
        }

        result = serialized;
        return true;
    }

    private static bool TryApplyEdit(JsonNode root, JsonLeaf leaf, ParameterEdit edit, out string? reason)
    {
        reason = null;
        var steps = leaf.Steps;
        JsonNode? parent = root;
        for (var index = 0; index < steps.Length - 1; index++)
        {
            var step = steps[index];
            parent = step.Kind == JsonStepKind.Property
                ? (parent as JsonObject)?[step.Property!]
                : (parent as JsonArray)?[step.Index];
            if (parent is null)
            {
                reason = $"json.path-missing: '{edit.Id}'";
                return false;
            }
        }

        if (!TryCreateNode(leaf, edit, out var node, out reason))
        {
            return false;
        }

        var last = steps[^1];
        if (last.Kind == JsonStepKind.Property)
        {
            if (parent is not JsonObject obj)
            {
                reason = $"json.path-missing: '{edit.Id}'";
                return false;
            }

            obj[last.Property!] = node;
            return true;
        }

        if (parent is not JsonArray array || last.Index < 0 || last.Index >= array.Count)
        {
            reason = $"json.path-missing: '{edit.Id}'";
            return false;
        }

        array[last.Index] = node;
        return true;
    }

    private static bool TryCreateNode(JsonLeaf leaf, ParameterEdit edit, out JsonNode? node, out string? reason)
    {
        node = null;
        reason = null;
        switch (leaf.Kind)
        {
            case JsonLeafKind.Number:
                double? number = edit.Normalized;
                if (number is null
                    && edit.Display is not null
                    && double.TryParse(edit.Display, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsedNumber))
                {
                    number = parsedNumber;
                }

                if (number is null)
                {
                    reason = $"json.edit-not-numeric: '{edit.Id}'";
                    return false;
                }

                node = JsonValue.Create(number.Value);
                return true;
            case JsonLeafKind.Bool:
                bool? boolean = null;
                if (edit.Normalized is { } normalized)
                {
                    boolean = normalized != 0;
                }
                else if (edit.Display is not null && bool.TryParse(edit.Display, out var parsedBoolean))
                {
                    boolean = parsedBoolean;
                }

                if (boolean is null)
                {
                    reason = $"json.edit-not-boolean: '{edit.Id}'";
                    return false;
                }

                node = JsonValue.Create(boolean.Value);
                return true;
            case JsonLeafKind.String:
                var text = edit.Display
                    ?? (edit.Normalized is { } numeric ? ParameterSnapshotComparer.FormatNumber(numeric) : string.Empty);
                node = JsonValue.Create(text);
                return true;
            case JsonLeafKind.Null:
                if (edit.Normalized is null
                    && (edit.Display is null || string.Equals(edit.Display, "null", StringComparison.Ordinal)))
                {
                    node = null;
                    return true;
                }

                node = JsonValue.Create(edit.Display ?? string.Empty);
                return true;
            default:
                reason = $"json.unsupported-value: '{edit.Id}'";
                return false;
        }
    }

    private static bool Verify(ParameterSnapshot original, ParameterSnapshot redecoded, Dictionary<string, ParameterEdit> edited)
    {
        if (redecoded.Parameters.Count != original.Parameters.Count)
        {
            return false;
        }

        for (var index = 0; index < original.Parameters.Count; index++)
        {
            var originalValue = original.Parameters[index];
            var redecodedValue = redecoded.Parameters[index];
            if (!string.Equals(originalValue.Id, redecodedValue.Id, StringComparison.Ordinal))
            {
                return false;
            }

            var expected = edited.TryGetValue(originalValue.Id, out var edit)
                ? ParameterSnapshotComparer.ExpectedFromEdit(edit)
                : originalValue;
            if (!ParameterSnapshotComparer.ValuesEquivalent(redecodedValue, expected))
            {
                return false;
            }
        }

        return true;
    }
}
