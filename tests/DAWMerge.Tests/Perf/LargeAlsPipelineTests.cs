using System.Diagnostics;
using DAWMerge.Core.Config;
using DAWMerge.Engine;
using DAWMerge.Formats.Ableton;
using DAWMerge.Native.Text;
using DAWMerge.Tests.Fixtures;

namespace DAWMerge.Tests.Perf;

// GC.GetTotalMemory and the timed merge need an otherwise idle test process.
[CollectionDefinition("ALS pipeline", DisableParallelization = true)]
public sealed class AlsPipelineTestGroup;

/// <summary>
/// Large ALS pipeline performance gate: 20 tracks × 40 clips × 64 notes × 10 devices with long
/// parameter blocks (XML ≥ 200,000 lines). Measures decode+lift+disjoint merge+patch+encode
/// through <see cref="MergeOrchestrator"/>: ceiling 20 s and allocated memory below 1 GB.
/// </summary>
[Trait("Category", "Perf")]
[Collection("ALS pipeline")]
public sealed class LargeAlsPipelineTests
{
    private const int TrackCount = 20;
    private const int ClipsPerTrack = 40;
    private const int NotesPerClip = 64;
    private const int DevicesPerTrack = 10;
    private const int ParamsPerDevice = 120;

    [Fact]
    public void LargeProject_DisjointMerge_CompletesWithinCeilings()
    {
        var adapter = new AbletonAlsAdapter();
        var baseBytes = BuildLargeBase(out _);
        var baseDocument = Assert.IsType<AlsDocument>(adapter.Codec.Decode(baseBytes, "large.als"));
        var baseText = baseDocument.Xml.Text;
        var oursBytes = Encode(adapter, baseDocument, ReplaceOnce(baseText, "Value=\"Track 00\"", "Value=\"Track 00 Ours\""));
        var theirsBytes = Encode(adapter, baseDocument, ReplaceOnce(baseText, "Value=\"Track 01\"", "Value=\"Track 01 Theirs\""));
        var orchestrator = new MergeOrchestrator();
        var request = new MergeRunRequest(
            "large.als",
            baseBytes,
            oursBytes,
            theirsBytes,
            DawmergeConfig.Default,
            NowUtc: new DateTimeOffset(2025, 1, 2, 3, 4, 5, TimeSpan.Zero));

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        var liveMemoryBefore = GC.GetTotalMemory(forceFullCollection: true);
        var stopwatch = Stopwatch.StartNew();
        var result = orchestrator.Run(request, CancellationToken.None);
        stopwatch.Stop();
        var liveMemoryAfter = GC.GetTotalMemory(forceFullCollection: true);
        var retained = liveMemoryAfter - liveMemoryBefore;

        Assert.True(result.IsClean, result.ErrorMessage);
        Assert.True(result.SelfCheckPassed, "self-check failed");
        Assert.True(
            stopwatch.Elapsed < TimeSpan.FromSeconds(20),
            $"large ALS merge took {stopwatch.Elapsed.TotalSeconds:F1} s (ceiling 20 s)");
        Assert.True(
            retained < 1_000_000_000L,
            $"large ALS merge retained {retained / 1_000_000} MB of live heap (ceiling 1000 MB)");
    }

    private static byte[] BuildLargeBase(out int lineCount)
    {
        var builder = AlsFixtureBuilder.Create();
        var nextId = 1;
        for (var trackIndex = 0; trackIndex < TrackCount; trackIndex++)
        {
            var track = builder.WithTrack($"Track {trackIndex:00}", "MidiTrack", nextId++);
            track.SetVolume(0.5 + (trackIndex * 0.01));
            for (var deviceIndex = 0; deviceIndex < DevicesPerTrack; deviceIndex++)
            {
                var parameters = new Dictionary<string, double>(StringComparer.Ordinal);
                for (var parameterIndex = 0; parameterIndex < ParamsPerDevice; parameterIndex++)
                {
                    parameters[$"Param{parameterIndex:00}"] = (parameterIndex + trackIndex + deviceIndex + 1) / 100.0;
                }

                builder.WithBuiltinDevice(track, deviceIndex % 2 == 0 ? "Compressor2" : "Eq8", parameters, nextId++);
            }

            for (var clipIndex = 0; clipIndex < ClipsPerTrack; clipIndex++)
            {
                var notes = new AlsNote[NotesPerClip];
                for (var noteIndex = 0; noteIndex < NotesPerClip; noteIndex++)
                {
                    notes[noteIndex] = new AlsNote(
                        noteIndex + 1,
                        48 + (noteIndex % 16),
                        noteIndex * 0.125,
                        0.1,
                        80 + (noteIndex % 40));
                }

                builder.WithMidiClip(track, nextId++, clipIndex * 8.0, notes);
            }
        }

        var xml = builder.BuildXml();
        lineCount = xml.Split('\n').Length;
        Assert.True(lineCount >= 200_000, $"large ALS XML has {lineCount} lines (expected ≥ 200,000)");
        return builder.BuildBytes();
    }

    private static string ReplaceOnce(string text, string oldValue, string newValue)
    {
        var index = text.IndexOf(oldValue, StringComparison.Ordinal);
        Assert.True(index >= 0, $"marker '{oldValue}' not found");
        return string.Concat(text.AsSpan(0, index), newValue, text.AsSpan(index + oldValue.Length));
    }

    private static byte[] Encode(AbletonAlsAdapter adapter, AlsDocument template, string text)
    {
        var xml = LosslessXmlParser.Parse(text, AlsCodec.StreamId, AlsCodec.FormatIdValue, AlsCodec.ContainerKind);
        return adapter.Codec.Encode(new AlsDocument(xml, template.Header));
    }
}
