using System.Text.Json.Serialization;
using ConflictResolutionEngine.Audio.Analysis;
using ConflictResolutionEngine.Audio.Report;
using ConflictResolutionEngine.Audio.Stems;

namespace ConflictResolutionEngine.Audio.Json;

/// <summary>
/// Source-generated JSON contract for the audio pillar: stem manifests and the acoustic report
/// model (embedded verbatim in the HTML report). camelCase, no indentation, nulls omitted, enums
/// as strings and named floating-point literals allowed so a −∞ residual stays valid JSON.
/// </summary>
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    WriteIndented = false,
    UseStringEnumConverter = true,
    NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals)]
[JsonSerializable(typeof(StemManifest))]
[JsonSerializable(typeof(StemEntry))]
[JsonSerializable(typeof(StemFormat))]
[JsonSerializable(typeof(StemScope))]
[JsonSerializable(typeof(AcousticReportModel))]
[JsonSerializable(typeof(AcousticScopeResult))]
[JsonSerializable(typeof(AcousticSideMetrics))]
[JsonSerializable(typeof(AcousticConflictEntry))]
[JsonSerializable(typeof(AcousticSnippetEntry))]
[JsonSerializable(typeof(AcousticWindow))]
[JsonSerializable(typeof(SpectrumResult))]
[JsonSerializable(typeof(BandEnergy))]
[JsonSerializable(typeof(DeltaClassification))]
public partial class AudioJsonContext : JsonSerializerContext
{
}
