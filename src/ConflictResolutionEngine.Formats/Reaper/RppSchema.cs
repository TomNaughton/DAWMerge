using System.Globalization;
using ConflictResolutionEngine.Core.Model;
using ConflictResolutionEngine.Native.Text;

namespace ConflictResolutionEngine.Formats.Reaper;

/// <summary>Interpretation of a raw RPP parameter.</summary>
public enum RppFieldValueType
{
    Text,
    Number,
    Bool,
}

/// <summary>Where a lifted field lives inside its native entity.</summary>
public enum RppBindingKind
{
    /// <summary>Computed by the lifter; no single native span.</summary>
    Derived,
    /// <summary>The entity node itself is a struct; read its <c>ParamIndex</c> parameter.</summary>
    StructParam,
    /// <summary>A direct child struct named <c>Token</c>; read its <c>ParamIndex</c> parameter.</summary>
    ChildStructParam,
    /// <summary>A direct child struct named <c>Token</c>; read bit <c>BitIndex</c> of its <c>ParamIndex</c> parameter.</summary>
    ChildStructBit,
    /// <summary>A header parameter of the entity chunk.</summary>
    ChunkHeaderParam,
    /// <summary>The first <c>PT</c> point of the child chunk named <c>Token</c> (for example <c>TEMPOENVEX</c>).</summary>
    FirstPointParam,
    /// <summary>A struct inside a child chunk (<c>ChunkToken</c>, optionally filtered by its first header parameter).</summary>
    SourceStructParam,
    /// <summary>A struct preceding the plugin chunk inside its FXCHAIN (for example <c>BYPASS</c>).</summary>
    SiblingStructParam,
    /// <summary>The base64 payload of a plugin chunk (<c>plugin.state</c>).</summary>
    BlobPayload,
    /// <summary>The project tempo: <c>TEMPO</c> parameter 0, falling back to the first <c>TEMPOENVEX</c> point.</summary>
    Tempo,
    /// <summary>A field computed by <see cref="RppMidiCodec"/> from MIDI event lines.</summary>
    MidiNote,
}

/// <summary>One row of the RPP lift schema.</summary>
public sealed record RppFieldBinding(
    RppBindingKind Kind,
    string? Token = null,
    int ParamIndex = -1,
    int BitIndex = -1,
    string? ChunkToken = null,
    string? HeaderFilter = null,
    RppFieldValueType ValueType = RppFieldValueType.Text,
    ValueUnit Unit = ValueUnit.None,
    bool Optional = false);

/// <summary>
/// Schema table and locator metadata for the REAPER <c>.rpp</c> subset. Every lifted field is a row
/// <c>(EntityKind, fieldName) → RppFieldBinding</c>; derived fields have no single native span.
/// The binding table is used by the lifter to read values and by tests (and step 8 patchers) to
/// resolve the exact <see cref="RppSpan"/> of a semantic field in the lossless document.
/// </summary>
public static class RppSchema
{
    public const string FormatId = RppCodec.FormatIdValue;
    public const int AdapterVersion = 1;

    /// <summary>Local id of the project/session entity (<c>rpp:project</c>).</summary>
    public const string SessionEntityId = "rpp:project";

    /// <summary>Chunk tokens that carry plugin state (<c>VST</c>, <c>CLAP</c>, <c>JS</c>, <c>AU</c>, <c>DX</c>).</summary>
    public static IReadOnlyList<string> PluginChunkTokens { get; } = ["VST", "CLAP", "JS", "AU", "DX"];

    /// <summary>Chunk tokens that carry automation envelopes.</summary>
    public static IReadOnlyList<string> EnvelopeChunkTokens { get; } = ["VOLENV2", "PANENV2", "WIDTHENV2", "ENVELOPE"];

    /// <summary>Plain control tokens inside an <c>&lt;FXCHAIN</c> that are not plugin chunks.</summary>
    public static IReadOnlyList<string> FxControlTokens { get; } = ["BYPASS", "PRESETNAME", "FLOATPOS", "FXID", "WAK", "PARMENV"];

    private static readonly HashSet<string> PluginTokenSet = new(PluginChunkTokens, StringComparer.Ordinal);

    private static readonly HashSet<string> EnvelopeTokenSet = new(EnvelopeChunkTokens, StringComparer.Ordinal);

    private static readonly HashSet<string> FxTrailingControlSet = new(["FLOATPOS", "FXID", "WAK", "PRESETNAME"], StringComparer.Ordinal);

    private static readonly (Dictionary<(EntityKind Kind, string FieldName), RppFieldBinding> Bindings, Dictionary<EntityKind, string[]> Orders) Schema = BuildSchema();

    private static readonly Dictionary<(EntityKind Kind, string FieldName), RppFieldBinding> FieldBindings = Schema.Bindings;

    private static readonly Dictionary<EntityKind, string[]> FieldOrders = Schema.Orders;

    /// <summary>True when <paramref name="token"/> is a plugin chunk token.</summary>
    public static bool IsPluginChunkToken(string token)
    {
        ArgumentNullException.ThrowIfNull(token);
        return PluginTokenSet.Contains(token);
    }

    /// <summary>True when <paramref name="token"/> is an automation envelope chunk token.</summary>
    public static bool IsEnvelopeChunkToken(string token)
    {
        ArgumentNullException.ThrowIfNull(token);
        return EnvelopeTokenSet.Contains(token);
    }

    /// <summary>True when <paramref name="token"/> is a trailing control struct of an FX slot.</summary>
    public static bool IsFxTrailingControlToken(string token)
    {
        ArgumentNullException.ThrowIfNull(token);
        return FxTrailingControlSet.Contains(token);
    }

    /// <summary>Maps an envelope chunk token to the identity <c>&lt;kind&gt;</c> segment.</summary>
    public static string EnvelopeKindName(string token)
    {
        return token switch
        {
            "VOLENV2" => "volenv2",
            "PANENV2" => "panenv2",
            "WIDTHENV2" => "widthenv2",
            "ENVELOPE" => "envelope",
            _ => throw new FormatException($"Unsupported envelope chunk '<{token}>'."),
        };
    }

    /// <summary>
    /// Derives <c>plugin.format</c> from the header prefix of <c>pluginName</c>
    /// (<c>VST3:</c>→vst3, <c>VST:</c>→vst2, <c>CLAP:</c>→clap, <c>JS:</c>→js, <c>AU:</c>→au,
    /// <c>DX:</c>→dx), falling back to the chunk token when the prefix is absent.
    /// </summary>
    public static string? PluginFormatFromHeader(string? pluginName, string chunkToken)
    {
        if (!string.IsNullOrEmpty(pluginName))
        {
            var colon = pluginName.IndexOf(':', StringComparison.Ordinal);
            if (colon > 0)
            {
                var mapped = pluginName[..colon].Trim().ToUpperInvariant() switch
                {
                    "VST3" => "vst3",
                    "VST" => "vst2",
                    "CLAP" => "clap",
                    "JS" => "js",
                    "AU" => "au",
                    "DX" => "dx",
                    _ => null,
                };
                if (mapped is not null)
                {
                    return mapped;
                }
            }
        }

        return chunkToken switch
        {
            "VST" => "vst2",
            "CLAP" => "clap",
            "JS" => "js",
            "AU" => "au",
            "DX" => "dx",
            _ => null,
        };
    }

    /// <summary>Returns the binding row for a field, or <c>null</c>.</summary>
    public static RppFieldBinding? GetFieldBinding(EntityKind kind, string fieldName)
    {
        ArgumentNullException.ThrowIfNull(fieldName);
        return FieldBindings.TryGetValue((kind, fieldName), out var binding) ? binding : null;
    }

    /// <summary>Field names of <paramref name="kind"/> in schema order.</summary>
    public static IReadOnlyList<string> FieldOrder(EntityKind kind)
    {
        return FieldOrders.TryGetValue(kind, out var order) ? order : [];
    }

    /// <summary>True for computed fields that have no single native span.</summary>
    public static bool IsDerivedField(EntityKind kind, string fieldName)
    {
        return GetFieldBinding(kind, fieldName)?.Kind == RppBindingKind.Derived;
    }

    /// <summary>True for MIDI-note fields computed from event lines.</summary>
    public static bool IsMidiNoteField(EntityKind kind, string fieldName)
    {
        return GetFieldBinding(kind, fieldName)?.Kind == RppBindingKind.MidiNote;
    }

    /// <summary>
    /// Reads a chunk-local field according to <paramref name="binding"/>. Lifter-specific bindings
    /// (<see cref="RppBindingKind.Derived"/>, <see cref="RppBindingKind.MidiNote"/>,
    /// <see cref="RppBindingKind.BlobPayload"/>, <see cref="RppBindingKind.SiblingStructParam"/>,
    /// <see cref="RppBindingKind.StructParam"/>) return <c>false</c> with an explanatory error.
    /// </summary>
    public static bool TryReadField(RppChunkNode chunk, RppFieldBinding binding, out FieldValue? value, out string? error)
    {
        ArgumentNullException.ThrowIfNull(chunk);
        ArgumentNullException.ThrowIfNull(binding);
        value = null;
        error = null;
        switch (binding.Kind)
        {
            case RppBindingKind.ChildStructParam:
            case RppBindingKind.ChildStructBit:
                var structure = binding.Token is null ? null : chunk.FindStruct(binding.Token);
                if (structure is null)
                {
                    error = $"struct '{binding.Token}' was not found";
                    return false;
                }

                return TryReadStructField(structure, binding, out value, out error);
            case RppBindingKind.ChunkHeaderParam:
                if (binding.ParamIndex < 0 || binding.ParamIndex >= chunk.HeaderParams.Count)
                {
                    error = $"header parameter {binding.ParamIndex} is missing on '<{chunk.Token}>'";
                    return false;
                }

                return TryConvertParam(chunk.HeaderParams[binding.ParamIndex], binding.ValueType, binding.Unit, out value, out error);
            case RppBindingKind.SourceStructParam:
                var source = FindChildChunk(chunk, binding.ChunkToken ?? string.Empty, binding.HeaderFilter);
                if (source is null)
                {
                    error = $"chunk '<{binding.ChunkToken}>' was not found";
                    return false;
                }

                var sourceStruct = binding.Token is null ? null : source.FindStruct(binding.Token);
                if (sourceStruct is null)
                {
                    error = $"struct '{binding.Token}' was not found";
                    return false;
                }

                return TryReadStructField(sourceStruct, binding, out value, out error);
            case RppBindingKind.FirstPointParam:
                var pointChunk = binding.Token is null ? null : FindChildChunk(chunk, binding.Token, null);
                var point = pointChunk?.ChildStructs.FirstOrDefault(static item => string.Equals(item.Token, "PT", StringComparison.Ordinal));
                if (point is null)
                {
                    error = $"'{binding.Token}' point was not found";
                    return false;
                }

                return TryReadStructField(point, binding, out value, out error);
            case RppBindingKind.Tempo:
                return TryReadTempo(chunk, out value, out error);
            default:
                error = $"binding kind '{binding.Kind}' is handled by the lifter";
                return false;
        }
    }

    /// <summary>Reads a parameter of a struct according to <paramref name="binding"/>.</summary>
    public static bool TryReadStructField(RppStructNode structure, RppFieldBinding binding, out FieldValue? value, out string? error)
    {
        ArgumentNullException.ThrowIfNull(structure);
        ArgumentNullException.ThrowIfNull(binding);
        value = null;
        error = null;
        if (binding.ParamIndex < 0 || binding.ParamIndex >= structure.Params.Count)
        {
            error = $"parameter {binding.ParamIndex} is missing on struct '{structure.Token}'";
            return false;
        }

        var raw = structure.Params[binding.ParamIndex];
        if (binding.Kind == RppBindingKind.ChildStructBit)
        {
            if (!TryParseInt(raw, out var integer))
            {
                error = $"'{raw}' is not an integer";
                return false;
            }

            value = new BoolFieldValue((integer & (1 << binding.BitIndex)) != 0);
            return true;
        }

        return TryConvertParam(raw, binding.ValueType, binding.Unit, out value, out error);
    }

    /// <summary>Converts a raw RPP parameter to a <see cref="FieldValue"/>.</summary>
    public static bool TryConvertParam(
        string raw,
        RppFieldValueType valueType,
        ValueUnit unit,
        out FieldValue? value,
        out string? error)
    {
        ArgumentNullException.ThrowIfNull(raw);
        value = null;
        error = null;
        switch (valueType)
        {
            case RppFieldValueType.Text:
                value = new TextFieldValue(raw);
                return true;
            case RppFieldValueType.Number:
                if (double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var number))
                {
                    value = new NumberFieldValue(number, unit, raw);
                    return true;
                }

                error = $"'{raw}' is not a number";
                return false;
            case RppFieldValueType.Bool:
                if (TryParseInt(raw, out var integer))
                {
                    value = new BoolFieldValue(integer != 0);
                    return true;
                }

                if (bool.TryParse(raw, out var boolean))
                {
                    value = new BoolFieldValue(boolean);
                    return true;
                }

                error = $"'{raw}' is not a boolean";
                return false;
            default:
                error = $"unsupported value type '{valueType}'";
                return false;
        }
    }

    private static bool TryReadTempo(RppChunkNode chunk, out FieldValue? value, out string? error)
    {
        value = null;
        error = null;
        var tempoStruct = chunk.FindStruct("TEMPO");
        if (tempoStruct is not null
            && tempoStruct.Params.Count > 0
            && TryConvertParam(tempoStruct.Params[0], RppFieldValueType.Number, ValueUnit.Tempo, out value, out error))
        {
            return true;
        }

        var envelope = FindChildChunk(chunk, "TEMPOENVEX", null);
        var point = envelope?.ChildStructs.FirstOrDefault(static item => string.Equals(item.Token, "PT", StringComparison.Ordinal));
        if (point is not null && point.Params.Count > 1)
        {
            return TryConvertParam(point.Params[1], RppFieldValueType.Number, ValueUnit.Tempo, out value, out error);
        }

        error = "TEMPO struct and TEMPOENVEX point were not found";
        return false;
    }

    private static bool TryParseInt(string raw, out int value)
    {
        return int.TryParse(raw, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out value);
    }

    internal static RppChunkNode? FindChildChunk(RppChunkNode parent, string token, string? headerFilter)
    {
        foreach (var chunk in parent.ChildChunks)
        {
            if (!string.Equals(chunk.Token, token, StringComparison.Ordinal))
            {
                continue;
            }

            if (headerFilter is null
                || (chunk.HeaderParams.Count > 0
                    && string.Equals(chunk.HeaderParams[0], headerFilter, StringComparison.OrdinalIgnoreCase)))
            {
                return chunk;
            }
        }

        return null;
    }

    /// <summary>
    /// Resolves the exact <see cref="RppSpan"/> of a semantic field in the lossless document using
    /// the entity's locator and the schema binding. Returns <c>false</c> for derived fields, MIDI
    /// note fields and missing native parameters.
    /// </summary>
    public static bool TryResolveFieldSpan(
        LosslessChunkDocument document,
        NativeLocator locator,
        EntityKind kind,
        string fieldName,
        out RppSpan span,
        out string? error)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(locator);
        ArgumentNullException.ThrowIfNull(fieldName);
        span = default;
        error = null;
        var binding = GetFieldBinding(kind, fieldName);
        if (binding is null)
        {
            error = $"no binding for field '{fieldName}' on {kind}";
            return false;
        }

        var node = document.TryFindByPath(locator.NodePath);
        if (node is null)
        {
            error = $"locator path '{locator.NodePath}' did not resolve";
            return false;
        }

        switch (binding.Kind)
        {
            case RppBindingKind.Derived:
                error = $"field '{fieldName}' is derived and has no native span";
                return false;
            case RppBindingKind.MidiNote:
                error = $"field '{fieldName}' is computed from MIDI event lines";
                return false;
            case RppBindingKind.StructParam:
                if (node is not RppStructNode selfStruct)
                {
                    return Fail("locator does not point at a struct", out span, out error);
                }

                return TryParamSpan(selfStruct, binding.ParamIndex, out span, out error);
            case RppBindingKind.ChildStructParam:
            case RppBindingKind.ChildStructBit:
                if (node is not RppChunkNode childOwner)
                {
                    return Fail("locator does not point at a chunk", out span, out error);
                }

                var structure = binding.Token is null ? null : childOwner.FindStruct(binding.Token);
                return TryParamSpan(structure, binding.ParamIndex, out span, out error);
            case RppBindingKind.ChunkHeaderParam:
                if (node is not RppChunkNode headerOwner)
                {
                    return Fail("locator does not point at a chunk", out span, out error);
                }

                if (binding.ParamIndex < 0 || binding.ParamIndex >= headerOwner.HeaderParamSpans.Count)
                {
                    return Fail($"header parameter {binding.ParamIndex} is missing on '<{headerOwner.Token}>'", out span, out error);
                }

                span = headerOwner.HeaderParamSpans[binding.ParamIndex];
                return true;
            case RppBindingKind.FirstPointParam:
                if (node is not RppChunkNode pointOwner)
                {
                    return Fail("locator does not point at a chunk", out span, out error);
                }

                var pointChunk = binding.Token is null ? null : FindChildChunk(pointOwner, binding.Token, null);
                var point = pointChunk?.ChildStructs.FirstOrDefault(static item => string.Equals(item.Token, "PT", StringComparison.Ordinal));
                return TryParamSpan(point, binding.ParamIndex, out span, out error);
            case RppBindingKind.Tempo:
                if (node is not RppChunkNode tempoOwner)
                {
                    return Fail("locator does not point at a chunk", out span, out error);
                }

                var tempoStruct = tempoOwner.FindStruct("TEMPO");
                if (tempoStruct is not null)
                {
                    return TryParamSpan(tempoStruct, 0, out span, out error);
                }

                var tempoEnvelope = FindChildChunk(tempoOwner, "TEMPOENVEX", null);
                var tempoPoint = tempoEnvelope?.ChildStructs.FirstOrDefault(static item => string.Equals(item.Token, "PT", StringComparison.Ordinal));
                return TryParamSpan(tempoPoint, 1, out span, out error);
            case RppBindingKind.SourceStructParam:
                if (node is not RppChunkNode sourceOwner)
                {
                    return Fail("locator does not point at a chunk", out span, out error);
                }

                var source = FindChildChunk(sourceOwner, binding.ChunkToken ?? string.Empty, binding.HeaderFilter);
                if (source is null)
                {
                    return Fail($"chunk '<{binding.ChunkToken}>' was not found", out span, out error);
                }

                var sourceStruct = binding.Token is null ? null : source.FindStruct(binding.Token);
                return TryParamSpan(sourceStruct, binding.ParamIndex, out span, out error);
            case RppBindingKind.SiblingStructParam:
                if (node is not RppChunkNode pluginChunk)
                {
                    return Fail("locator does not point at a chunk", out span, out error);
                }

                var parent = FindParentChunk(document, pluginChunk);
                if (parent is null || !string.Equals(parent.Token, "FXCHAIN", StringComparison.Ordinal))
                {
                    return Fail("plugin chunk is not inside an FXCHAIN", out span, out error);
                }

                var sibling = FindPrecedingSiblingStruct(parent, pluginChunk, binding.Token ?? string.Empty);
                return TryParamSpan(sibling, binding.ParamIndex, out span, out error);
            case RppBindingKind.BlobPayload:
                if (node is not RppChunkNode blobChunk)
                {
                    return Fail("locator does not point at a chunk", out span, out error);
                }

                if (!RppPluginChunkCodec.TryExtract(blobChunk, out var blob) || blob is null)
                {
                    return Fail("plugin chunk has no parsable base64 payload", out span, out error);
                }

                span = new RppSpan(blob.PayloadStart, blob.PayloadLength);
                return true;
            default:
                return Fail($"binding kind '{binding.Kind}' has no native span", out span, out error);
        }
    }

    private static bool Fail(string message, out RppSpan span, out string? error)
    {
        span = default;
        error = message;
        return false;
    }

    private static bool TryParamSpan(RppStructNode? structure, int index, out RppSpan span, out string? error)
    {
        span = default;
        if (structure is null)
        {
            error = "struct was not found";
            return false;
        }

        if (index < 0 || index >= structure.ParamSpans.Count)
        {
            error = $"struct '{structure.Token}' has no parameter {index}";
            return false;
        }

        span = structure.ParamSpans[index];
        error = null;
        return true;
    }

    private static RppChunkNode? FindParentChunk(LosslessChunkDocument document, RppChunkNode target)
    {
        foreach (var node in document.Nodes)
        {
            if (node is RppChunkNode chunk)
            {
                var found = SearchParent(chunk, target);
                if (found is not null)
                {
                    return found;
                }
            }
        }

        return null;
    }

    private static RppChunkNode? SearchParent(RppChunkNode candidate, RppChunkNode target)
    {
        foreach (var child in candidate.ChildChunks)
        {
            if (ReferenceEquals(child, target))
            {
                return candidate;
            }

            var nested = SearchParent(child, target);
            if (nested is not null)
            {
                return nested;
            }
        }

        return null;
    }

    private static RppStructNode? FindPrecedingSiblingStruct(RppChunkNode parent, RppChunkNode pluginChunk, string token)
    {
        var index = -1;
        for (var position = 0; position < parent.Children.Count; position++)
        {
            if (ReferenceEquals(parent.Children[position], pluginChunk))
            {
                index = position;
                break;
            }
        }

        for (var position = index - 1; position >= 0; position--)
        {
            var node = parent.Children[position];
            if (node is RppChunkNode)
            {
                break;
            }

            if (node is RppStructNode structure && string.Equals(structure.Token, token, StringComparison.Ordinal))
            {
                return structure;
            }
        }

        return null;
    }

    private static (Dictionary<(EntityKind Kind, string FieldName), RppFieldBinding> Bindings, Dictionary<EntityKind, string[]> Orders) BuildSchema()
    {
        var bindings = new Dictionary<(EntityKind, string), RppFieldBinding>();
        var orders = new Dictionary<EntityKind, List<string>>();
        AddSession(bindings, orders);
        AddTrack(bindings, orders);
        AddDevice(bindings, orders);
        AddClip(bindings, orders);
        AddNote(bindings, orders);
        AddEnvelope(bindings, orders);
        AddAutomationEvent(bindings, orders);
        var orderArrays = new Dictionary<EntityKind, string[]>();
        foreach (var pair in orders)
        {
            orderArrays[pair.Key] = pair.Value.ToArray();
        }

        return (bindings, orderArrays);
    }

    private static void Add(
        Dictionary<(EntityKind Kind, string FieldName), RppFieldBinding> bindings,
        Dictionary<EntityKind, List<string>> orders,
        EntityKind kind,
        string fieldName,
        RppFieldBinding binding)
    {
        bindings.Add((kind, fieldName), binding);
        if (!orders.TryGetValue(kind, out var order))
        {
            order = [];
            orders.Add(kind, order);
        }

        order.Add(fieldName);
    }

    private static RppFieldBinding Field(
        RppBindingKind kind,
        string? token = null,
        int paramIndex = -1,
        RppFieldValueType valueType = RppFieldValueType.Text,
        ValueUnit unit = ValueUnit.None,
        bool optional = false)
    {
        return new RppFieldBinding(kind, token, paramIndex, -1, null, null, valueType, unit, optional);
    }

    private static RppFieldBinding Bit(string token, int paramIndex, int bitIndex)
    {
        return new RppFieldBinding(RppBindingKind.ChildStructBit, token, paramIndex, bitIndex, null, null, RppFieldValueType.Bool);
    }

    private static void AddSession(Dictionary<(EntityKind Kind, string FieldName), RppFieldBinding> bindings, Dictionary<EntityKind, List<string>> orders)
    {
        Add(bindings, orders, EntityKind.Session, "tempo", Field(RppBindingKind.Tempo, "TEMPO", 0, RppFieldValueType.Number, ValueUnit.Tempo));
        Add(bindings, orders, EntityKind.Session, "timeSignature", Field(RppBindingKind.FirstPointParam, "TEMPOENVEX", 3, optional: true));
        Add(bindings, orders, EntityKind.Session, "sampleRate", Field(RppBindingKind.ChildStructParam, "SAMPLERATE", 0, RppFieldValueType.Number, ValueUnit.Hertz, optional: true));
        Add(bindings, orders, EntityKind.Session, "loopStart", Field(RppBindingKind.ChildStructParam, "LOOP", 0, RppFieldValueType.Number, ValueUnit.Seconds, optional: true));
        Add(bindings, orders, EntityKind.Session, "loopEnd", Field(RppBindingKind.ChildStructParam, "LOOP", 1, RppFieldValueType.Number, ValueUnit.Seconds, optional: true));
        Add(bindings, orders, EntityKind.Session, "projectLength", Field(RppBindingKind.ChildStructParam, "PROJECT_LENGTH", 0, RppFieldValueType.Number, ValueUnit.Seconds, optional: true));
    }

    private static void AddTrack(Dictionary<(EntityKind Kind, string FieldName), RppFieldBinding> bindings, Dictionary<EntityKind, List<string>> orders)
    {
        Add(bindings, orders, EntityKind.Track, "name", Field(RppBindingKind.ChildStructParam, "NAME", 0, optional: true));
        Add(bindings, orders, EntityKind.Track, "volume", Field(RppBindingKind.ChildStructParam, "VOLPAN", 0, RppFieldValueType.Number, ValueUnit.LinearGain, optional: true));
        Add(bindings, orders, EntityKind.Track, "pan", Field(RppBindingKind.ChildStructParam, "VOLPAN", 1, RppFieldValueType.Number, ValueUnit.None, optional: true));
        Add(bindings, orders, EntityKind.Track, "mute", Bit("MUTESOLO", 0, 0));
        Add(bindings, orders, EntityKind.Track, "solo", Bit("MUTESOLO", 0, 1));
        Add(bindings, orders, EntityKind.Track, "phase", Field(RppBindingKind.ChildStructParam, "IPHASE", 0, RppFieldValueType.Bool, optional: true));
        Add(bindings, orders, EntityKind.Track, "width", Field(RppBindingKind.ChildStructParam, "WIDTH", 0, RppFieldValueType.Number, ValueUnit.None, optional: true));
        Add(bindings, orders, EntityKind.Track, "isBus", Field(RppBindingKind.ChildStructParam, "ISBUS", 0, RppFieldValueType.Number, ValueUnit.None, optional: true));
        Add(bindings, orders, EntityKind.Track, "busComp", Field(RppBindingKind.ChildStructParam, "BUSCOMP", 0, RppFieldValueType.Bool, optional: true));
        Add(bindings, orders, EntityKind.Track, "mainSend", Field(RppBindingKind.ChildStructParam, "MAINSEND", 0, RppFieldValueType.Bool, optional: true));
        Add(bindings, orders, EntityKind.Track, "automationMode", Field(RppBindingKind.ChildStructParam, "AUTOMODE", 0, RppFieldValueType.Number, ValueUnit.None, optional: true));
        Add(bindings, orders, EntityKind.Track, "color", Field(RppBindingKind.ChildStructParam, "PEAKCOL", 0, RppFieldValueType.Number, ValueUnit.None, optional: true));
    }

    private static void AddDevice(Dictionary<(EntityKind Kind, string FieldName), RppFieldBinding> bindings, Dictionary<EntityKind, List<string>> orders)
    {
        Add(bindings, orders, EntityKind.Device, "pluginName", Field(RppBindingKind.ChunkHeaderParam, paramIndex: 0, optional: true));
        Add(bindings, orders, EntityKind.Device, "pluginPath", Field(RppBindingKind.ChunkHeaderParam, paramIndex: 1, optional: true));
        Add(bindings, orders, EntityKind.Device, "presetName", Field(RppBindingKind.ChunkHeaderParam, paramIndex: 2, optional: true));
        Add(bindings, orders, EntityKind.Device, "plugin.format", Field(RppBindingKind.Derived));
        Add(bindings, orders, EntityKind.Device, "plugin.id", Field(RppBindingKind.Derived));
        Add(bindings, orders, EntityKind.Device, "bypassed", Field(RppBindingKind.SiblingStructParam, "BYPASS", 0, RppFieldValueType.Bool, optional: true));
        Add(bindings, orders, EntityKind.Device, "plugin.state", Field(RppBindingKind.BlobPayload));
    }

    private static void AddClip(Dictionary<(EntityKind Kind, string FieldName), RppFieldBinding> bindings, Dictionary<EntityKind, List<string>> orders)
    {
        Add(bindings, orders, EntityKind.Clip, "position", Field(RppBindingKind.ChildStructParam, "POSITION", 0, RppFieldValueType.Number, ValueUnit.Seconds, optional: true));
        Add(bindings, orders, EntityKind.Clip, "length", Field(RppBindingKind.ChildStructParam, "LENGTH", 0, RppFieldValueType.Number, ValueUnit.Seconds, optional: true));
        Add(bindings, orders, EntityKind.Clip, "snapOffset", Field(RppBindingKind.ChildStructParam, "SNAPOFFS", 0, RppFieldValueType.Number, ValueUnit.Seconds, optional: true));
        Add(bindings, orders, EntityKind.Clip, "mute", Field(RppBindingKind.ChildStructParam, "MUTE", 0, RppFieldValueType.Bool, optional: true));
        Add(bindings, orders, EntityKind.Clip, "loopSource", Field(RppBindingKind.ChildStructParam, "LOOP", 0, RppFieldValueType.Bool, optional: true));
        Add(bindings, orders, EntityKind.Clip, "volume", Field(RppBindingKind.ChildStructParam, "VOLPAN", 0, RppFieldValueType.Number, ValueUnit.LinearGain, optional: true));
        Add(bindings, orders, EntityKind.Clip, "pan", Field(RppBindingKind.ChildStructParam, "VOLPAN", 1, RppFieldValueType.Number, ValueUnit.None, optional: true));
        Add(bindings, orders, EntityKind.Clip, "takeName", Field(RppBindingKind.ChildStructParam, "NAME", 0, optional: true));
        Add(bindings, orders, EntityKind.Clip, "fadeIn", Field(RppBindingKind.ChildStructParam, "FADEIN", 0, RppFieldValueType.Number, ValueUnit.Seconds, optional: true));
        Add(bindings, orders, EntityKind.Clip, "fadeOut", Field(RppBindingKind.ChildStructParam, "FADEOUT", 0, RppFieldValueType.Number, ValueUnit.Seconds, optional: true));
        Add(bindings, orders, EntityKind.Clip, "playbackRate", Field(RppBindingKind.ChildStructParam, "PLAYRATE", 0, RppFieldValueType.Number, ValueUnit.Ratio, optional: true));
        Add(bindings, orders, EntityKind.Clip, "sourceType", Field(RppBindingKind.Derived));
        Add(bindings, orders, EntityKind.Clip, "sourceFile", new RppFieldBinding(RppBindingKind.SourceStructParam, "FILE", 0, -1, "SOURCE", "WAVE", RppFieldValueType.Text, ValueUnit.None, Optional: true));
        Add(bindings, orders, EntityKind.Clip, "itemNotes", Field(RppBindingKind.ChildStructParam, "NOTES", 0, optional: true));
        Add(bindings, orders, EntityKind.Clip, "stretchMarkerCount", Field(RppBindingKind.Derived));
        Add(bindings, orders, EntityKind.Clip, "takeFx", Field(RppBindingKind.Derived));
    }

    private static void AddNote(Dictionary<(EntityKind Kind, string FieldName), RppFieldBinding> bindings, Dictionary<EntityKind, List<string>> orders)
    {
        Add(bindings, orders, EntityKind.MidiNote, "note.pitch", Field(RppBindingKind.MidiNote, unit: ValueUnit.MidiPitch));
        Add(bindings, orders, EntityKind.MidiNote, "note.startSeconds", Field(RppBindingKind.MidiNote, unit: ValueUnit.Seconds));
        Add(bindings, orders, EntityKind.MidiNote, "note.durationSeconds", Field(RppBindingKind.MidiNote, unit: ValueUnit.Seconds));
        Add(bindings, orders, EntityKind.MidiNote, "note.velocity", Field(RppBindingKind.MidiNote));
        Add(bindings, orders, EntityKind.MidiNote, "note.channel", Field(RppBindingKind.MidiNote));
    }

    private static void AddEnvelope(Dictionary<(EntityKind Kind, string FieldName), RppFieldBinding> bindings, Dictionary<EntityKind, List<string>> orders)
    {
        Add(bindings, orders, EntityKind.AutomationEnvelope, "envelope.kind", Field(RppBindingKind.Derived));
    }

    private static void AddAutomationEvent(Dictionary<(EntityKind Kind, string FieldName), RppFieldBinding> bindings, Dictionary<EntityKind, List<string>> orders)
    {
        Add(bindings, orders, EntityKind.AutomationEvent, "event.time", Field(RppBindingKind.StructParam, "PT", 0, RppFieldValueType.Number, ValueUnit.Seconds));
        Add(bindings, orders, EntityKind.AutomationEvent, "event.value", Field(RppBindingKind.StructParam, "PT", 1, RppFieldValueType.Number));
        Add(bindings, orders, EntityKind.AutomationEvent, "event.shape", Field(RppBindingKind.StructParam, "PT", 2, RppFieldValueType.Number, optional: true));
        Add(bindings, orders, EntityKind.AutomationEvent, "event.tension", Field(RppBindingKind.StructParam, "PT", 3, RppFieldValueType.Number, optional: true));
    }
}
