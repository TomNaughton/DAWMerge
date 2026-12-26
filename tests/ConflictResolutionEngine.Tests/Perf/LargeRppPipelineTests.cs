using System.Diagnostics;
using System.Globalization;
using System.Text;
using ConflictResolutionEngine.Core.Config;
using ConflictResolutionEngine.Engine;
using ConflictResolutionEngine.Tests.Fixtures;

namespace ConflictResolutionEngine.Tests.Perf;

/// <summary>
/// Large RPP pipeline performance gate: 40 tracks, 200 items and 20 plugin chunks. Measures
/// decode+lift+disjoint merge+patch+encode through <see cref="MergeOrchestrator"/>: ceiling 10 s.
/// </summary>
[Trait("Category", "Perf")]
public sealed class LargeRppPipelineTests
{
    private const int TrackCount = 40;
    private const int ItemsPerTrack = 5;
    private const int PluginTracks = 20;

    [Fact]
    public void LargeProject_DisjointMerge_CompletesWithinCeiling()
    {
        var baseText = BuildLargeText();
        var oursText = ReplaceOnce(baseText, "NAME \"Track 00\"", "NAME \"Track 00 Ours\"");
        var theirsText = ReplaceOnce(baseText, "NAME \"Track 01\"", "NAME \"Track 01 Theirs\"");
        var orchestrator = new MergeOrchestrator();
        var request = new MergeRunRequest(
            "large.rpp",
            Encoding.UTF8.GetBytes(baseText),
            Encoding.UTF8.GetBytes(oursText),
            Encoding.UTF8.GetBytes(theirsText),
            DawmergeConfig.Default,
            NowUtc: new DateTimeOffset(2025, 1, 2, 3, 4, 5, TimeSpan.Zero));

        var stopwatch = Stopwatch.StartNew();
        var result = orchestrator.Run(request, CancellationToken.None);
        stopwatch.Stop();

        Assert.True(result.IsClean, result.ErrorMessage);
        Assert.True(result.SelfCheckPassed, "self-check failed");
        Assert.True(
            stopwatch.Elapsed < TimeSpan.FromSeconds(10),
            $"large RPP merge took {stopwatch.Elapsed.TotalSeconds:F1} s (ceiling 10 s)");
    }

    private static string BuildLargeText()
    {
        var builder = RppFixtureBuilder.Create("large-rpp");
        for (var trackIndex = 0; trackIndex < TrackCount; trackIndex++)
        {
            var track = builder.WithTrack($"Track {trackIndex:00}");
            if (trackIndex < PluginTracks)
            {
                track.WithPluginVst3(
                    "VSTi: Synth " + trackIndex.ToString(CultureInfo.InvariantCulture),
                    @"C:\Program Files\Common Files\VST3\Synth.vst3",
                    "Preset " + trackIndex.ToString(CultureInfo.InvariantCulture),
                    RppFixtureBuilder.CreateStateBytes("large-rpp", "state:" + trackIndex.ToString(CultureInfo.InvariantCulture)));
            }

            for (var itemIndex = 0; itemIndex < ItemsPerTrack; itemIndex++)
            {
                var name = $"item-{trackIndex:00}-{itemIndex}";
                if (itemIndex % 2 == 0)
                {
                    track.WithMidiItem(
                        name,
                        itemIndex * 4.0,
                        4.0,
                        [new RppMidiNoteSpec(0, 960, 60 + (itemIndex % 12), 100), new RppMidiNoteSpec(960, 1920, 64, 90)]);
                }
                else
                {
                    track.WithAudioItem(name, itemIndex * 4.0, 4.0, @"C:\Audio\" + name + ".wav");
                }
            }
        }

        return builder.BuildText();
    }

    private static string ReplaceOnce(string text, string oldValue, string newValue)
    {
        var index = text.IndexOf(oldValue, StringComparison.Ordinal);
        Assert.True(index >= 0, $"marker '{oldValue}' not found");
        return string.Concat(text.AsSpan(0, index), newValue, text.AsSpan(index + oldValue.Length));
    }
}