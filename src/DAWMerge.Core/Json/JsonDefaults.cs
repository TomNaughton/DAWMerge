using System.Text.Json;

namespace DAWMerge.Core.Json;

/// <summary>Shared JSON options: camelCase properties, no indentation, nulls omitted.</summary>
public static class JsonDefaults
{
    public static JsonSerializerOptions Options { get; } = DawmergeJsonContext.Default.Options;
}
