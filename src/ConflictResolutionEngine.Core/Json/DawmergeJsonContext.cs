using System.Text.Json.Serialization;
using ConflictResolutionEngine.Core.Config;
using ConflictResolutionEngine.Core.Diff;
using ConflictResolutionEngine.Core.Model;
using ConflictResolutionEngine.Core.State;

namespace ConflictResolutionEngine.Core.Json;

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    WriteIndented = false)]
[JsonSerializable(typeof(MergeState))]
[JsonSerializable(typeof(DecisionLog))]
[JsonSerializable(typeof(DecisionRecord))]
[JsonSerializable(typeof(ConfigLoadResult))]
[JsonSerializable(typeof(DawmergeConfig))]
[JsonSerializable(typeof(AdaptersConfig))]
[JsonSerializable(typeof(MergePolicyConfig))]
[JsonSerializable(typeof(MergePolicyRuleConfig))]
[JsonSerializable(typeof(PluginProbeConfig))]
[JsonSerializable(typeof(AudioConfig))]
[JsonSerializable(typeof(DriverConfig))]
[JsonSerializable(typeof(PerforceConfig))]
[JsonSerializable(typeof(ReportConfig))]
[JsonSerializable(typeof(FieldValue))]
[JsonSerializable(typeof(ContentHash))]
[JsonSerializable(typeof(EntityId))]
[JsonSerializable(typeof(StateId))]
[JsonSerializable(typeof(SemanticDiff))]
[JsonSerializable(typeof(EntityChange))]
[JsonSerializable(typeof(FieldChange))]
[JsonSerializable(typeof(PluginStateChange))]
[JsonSerializable(typeof(DiffSummary))]
[JsonSerializable(typeof(EntityChangeType))]
public partial class DawmergeJsonContext : JsonSerializerContext
{
}
