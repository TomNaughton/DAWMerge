using System.Text.Json;
using System.Text.Json.Serialization;
using DAWMerge.Audio.Analysis;
using DAWMerge.Audio.Wav;
using DAWMerge.Core.Config;
using DAWMerge.Native.Io;

namespace DAWMerge.Desktop;

internal static class Inspection
{
    private static readonly JsonSerializerOptions AnalysisJson = new(JsonSerializerDefaults.Web)
    {
        NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals,
        Converters = { new JsonStringEnumConverter() },
    };

    internal static JsonElement Measure(JsonElement message)
    {
        var rate = message.GetProperty("rate").GetInt32();
        var channels = message.GetProperty("channels").GetInt32();
        if (rate is < 8000 or > 384000 || channels is < 1 or > 32)
        {
            throw new InvalidDataException("Unsupported playback format.");
        }

        AudioBuffer Decode(string name)
        {
            var bytes = message.GetProperty(name).GetBytesFromBase64();
            if (bytes.Length == 0 || bytes.Length > 10000000 || bytes.Length % (sizeof(float) * channels) != 0)
            {
                throw new InvalidDataException("Select a shorter, non-empty audio region.");
            }

            var samples = new float[bytes.Length / sizeof(float)];
            Buffer.BlockCopy(bytes, 0, samples, 0, bytes.Length);
            if (Array.Exists(samples, s => !float.IsFinite(s)))
            {
                throw new InvalidDataException("Audio contains invalid samples.");
            }

            return new AudioBuffer(rate, channels, samples, samples.Length / channels);
        }

        var analysis = AcousticDeltaAnalyzer.Analyze(Decode("a"), Decode("b"));
        return JsonSerializer.SerializeToElement(analysis, AnalysisJson);
    }

    internal static object Configuration(JsonElement message)
    {
        var root = message.GetProperty("repo").GetString()!;
        if (!Path.IsPathFullyQualified(root) || !Directory.Exists(root))
        {
            throw new InvalidOperationException("Select a project folder.");
        }

        var path = PathSafety.EnsureUnder(root, ".dawmerge/config.json");
        var original = File.Exists(path) ? File.ReadAllText(path) : null;
        if (message.TryGetProperty("document", out var document))
        {
            if (message.GetProperty("previous").GetString() != original)
            {
                throw new IOException("Another application changed the config. Reload it before editing.");
            }

            var next = document.GetRawText() + "\n";
            ConfigLoader.ValidateJson(next);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            if (original is null)
            {
                AtomicFile.WriteNewBytes(path, System.Text.Encoding.UTF8.GetBytes(next));
            }
            else
            {
                AtomicFile.WriteAllText(path, next);
            }

            original = next;
        }

        var loaded = ConfigLoader.Load(root, [], ConfigLoader.ProcessEnvironment());
        return new
        {
            path, previous = original, defaults = ConfigTemplate.CreateJson(), loaded.Warnings,
            loaded.ConfigFilePath, loaded.StateDirectory, effectiveProbe = loaded.Config.PluginProbe.Mode.ToString(),
        };
    }
}
