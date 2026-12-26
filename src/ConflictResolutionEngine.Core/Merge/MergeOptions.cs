using ConflictResolutionEngine.Core.Abstractions;
using ConflictResolutionEngine.Core.Model;
using ConflictResolutionEngine.Core.State;

namespace ConflictResolutionEngine.Core.Merge;

/// <summary>
/// Options controlling a three-way merge. Defaults perform a pure three-way merge with no plugin
/// hook and unresolved conflicts defaulting to our side.
/// </summary>
public sealed record MergeOptions
{
    public static MergeOptions Default { get; } = new();

    /// <summary>Policy rules that override the built-in defaults.</summary>
    public PolicySet Policies { get; init; } = PolicySet.Default;

    /// <summary>Optional plugin-state interpretation hook; when absent plugin blobs conflict.</summary>
    public IPluginStateMergeHook? PluginStateHook { get; init; }

    /// <summary>Optional id allocator; defaults to a deterministic <c>~merge:</c> allocator.</summary>
    public IEntityIdAllocator? IdAllocator { get; init; }

    /// <summary>Whether child sequences may be merged (false reports every child list change as a reorder conflict).</summary>
    public bool AllowSequenceMerge { get; init; } = true;

    /// <summary>Whether unresolved conflicts emit our side (the default and only supported mode).</summary>
    public bool EmitOursForUnresolved { get; init; } = true;

    /// <summary>Optional descriptor resolver; defaults to <see cref="FieldDescriptors.Describe"/>.</summary>
    public Func<ProjectEntity, string, FieldValue?, FieldDescriptor>? DescriptorResolver { get; init; }

    /// <summary>Decision records applied while merging.</summary>
    public IReadOnlyList<DecisionRecord> Decisions { get; init; } = [];

    /// <summary>Whether a CLAP probe is allowed for plugin-state merges.</summary>
    public bool ProbeAllowed { get; init; }

    /// <summary>Whether plugin-state merges may resynthesise state through a probe.</summary>
    public bool AllowResynthesis { get; init; }
}

/// <summary>
/// Default field descriptors derived from the field name and value. Fields known to be presentation
/// only (<c>name</c>, <c>color</c>, <c>*.name</c>, <c>*.color</c>) are <see cref="FieldSensitivity.Cosmetic"/>;
/// plugin-state blobs carry <c>MediaType = "plugin-state"</c>.
/// </summary>
public static class FieldDescriptors
{
    public const string PluginStateField = "plugin.state";
    public const string PluginStateMediaType = "plugin-state";

    public static FieldDescriptor Describe(ProjectEntity entity, string fieldName, FieldValue? value)
    {
        ArgumentNullException.ThrowIfNull(entity);
        ArgumentNullException.ThrowIfNull(fieldName);
        var unit = value is NumberFieldValue number ? number.Unit : ValueUnit.None;
        var sensitivity = IsCosmetic(fieldName) ? FieldSensitivity.Cosmetic : FieldSensitivity.Parametric;
        var mediaType = IsPluginState(fieldName, value) ? PluginStateMediaType : null;
        var strategy = sensitivity == FieldSensitivity.Cosmetic
            ? MergeStrategy.PreferOurs
            : MergeStrategy.ThreeWay;
        return new FieldDescriptor(fieldName, unit, strategy, sensitivity, 1e-6, 1e-9, mediaType);
    }

    public static bool IsCosmetic(string fieldName)
    {
        return string.Equals(fieldName, "name", StringComparison.Ordinal)
            || string.Equals(fieldName, "color", StringComparison.Ordinal)
            || fieldName.EndsWith(".name", StringComparison.Ordinal)
            || fieldName.EndsWith(".color", StringComparison.Ordinal);
    }

    public static bool IsPluginState(string fieldName, FieldValue? value)
    {
        return string.Equals(fieldName, PluginStateField, StringComparison.Ordinal)
            || string.Equals((value as BlobFieldValue)?.MediaType, PluginStateMediaType, StringComparison.Ordinal);
    }
}
