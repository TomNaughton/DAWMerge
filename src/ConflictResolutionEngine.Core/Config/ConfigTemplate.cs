using System.Text.Json;
using System.Text.Json.Nodes;

namespace ConflictResolutionEngine.Core.Config;

/// <summary>
/// Renders the default <c>.dawmerge/config.json</c> written by <c>dawmerge config init</c>. Every
/// value mirrors <see cref="DawmergeConfig.Default"/> and <c>docs/config.schema.json</c>; loading
/// the rendered file through <see cref="ConfigLoader"/> yields the defaults with no warnings.
/// </summary>
public static class ConfigTemplate
{
    public const string SchemaRelativePath = "../docs/config.schema.json";

    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    public static string CreateJson()
    {
        var root = new JsonObject
        {
            ["$schema"] = SchemaRelativePath,
            ["adapters"] = new JsonObject
            {
                ["disabledFormats"] = new JsonArray(),
                ["opaqueGlobs"] = new JsonArray(),
            },
            ["mergePolicy"] = new JsonObject
            {
                ["rules"] = new JsonArray(),
                ["allowSequenceMerge"] = true,
                ["allowAudioEquivalence"] = false,
            },
            ["pluginProbe"] = new JsonObject
            {
                ["mode"] = "off",
                ["allowedPlugins"] = new JsonArray(),
                ["timeoutSeconds"] = 10,
                ["maxStateBytes"] = 64L * 1024 * 1024,
                ["allowResynthesis"] = false,
                ["bindings"] = new JsonArray(),
            },
            ["audio"] = new JsonObject
            {
                ["sampleRate"] = 48000,
                ["bitDepth"] = 24,
                ["nullTestThresholdDb"] = -60.0,
                ["generateSnippets"] = true,
                ["snippetSeconds"] = 12.0,
                ["maxSnippets"] = 64,
                ["mode"] = AudioModes.Stems,
                ["enablePreviewInvariants"] = true,
                ["autoResolveAudioEquivalent"] = false,
                ["maxScopes"] = 32,
                ["scopePaddingSeconds"] = 1.0,
                ["pluginRender"] = false,
                ["pluginRenderSeconds"] = 2.0,
            },
            ["driver"] = new JsonObject
            {
                ["fallback"] = "ours",
                ["runVerification"] = false,
                ["allowPluginProbe"] = false,
                ["writeReport"] = true,
            },
            ["perforce"] = new JsonObject
            {
                ["p4Executable"] = "p4",
                ["timeoutSeconds"] = 30,
                ["triggerEnabled"] = false,
                ["acceptYoursAfterApply"] = true,
                ["useMergeTool"] = false,
            },
            ["report"] = new JsonObject
            {
                ["includeAudio"] = true,
                ["embedAudioAsDataUri"] = true,
                ["outputDirectory"] = null,
                ["maxEmbeddedSnippets"] = 8,
            },
        };
        return root.ToJsonString(Indented) + "\n";
    }
}
