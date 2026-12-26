using System.Text.Json;
using ConflictResolutionEngine.Audio.Analysis;
using ConflictResolutionEngine.Audio.Render;
using ConflictResolutionEngine.Audio.Report;
using ConflictResolutionEngine.Audio.Wav;
using ConflictResolutionEngine.Core.Model;
using ConflictResolutionEngine.Core.State;
using ConflictResolutionEngine.Engine;
using ConflictResolutionEngine.Tests.Core;
using ConflictResolutionEngine.Tests.Fixtures;

namespace ConflictResolutionEngine.Tests.Audio;

public sealed class SnippetAndReportTests
{
    [Fact]
    public void SnippetBuilder_Writes16BitWavPerSide_WithDelta_AndDeterministicDither()
    {
        using var directory = new TestDirectory();
        var snippetsDirectory = directory.PathOf("state/s-test01/snippets");
        var sides = new Dictionary<SnippetSide, AudioBuffer>
        {
            [SnippetSide.Base] = Constant(0.1f, 3.0),
            [SnippetSide.Ours] = Constant(0.5f, 3.0),
            [SnippetSide.Theirs] = Constant(0.25f, 3.0),
        };
        var options = new SnippetBuildOptions
        {
            Directory = snippetsDirectory,
            StateId = "s-test01",
            PadSeconds = 1.0,
            Dither = true,
        };
        var scope = new SnippetScope("sc-1", 1.0, 1.5);

        var set = SnippetBuilder.Build(scope, sides, options);

        Assert.False(set.Truncated);
        Assert.Equal(
            ["sc-1-base.wav", "sc-1-ours.wav", "sc-1-theirs.wav", "sc-1-delta.wav"],
            set.Snippets.Select(static snippet => snippet.File));
        foreach (var snippet in set.Snippets)
        {
            Assert.True(File.Exists(snippet.Path));
            Assert.Equal(snippet.WavBytes, File.ReadAllBytes(snippet.Path));
            Assert.Equal(0.0, snippet.StartSeconds);
            Assert.Equal(2.5, snippet.EndSeconds);
            using var stream = new MemoryStream(snippet.WavBytes);
            var info = WavReader.ReadInfo(stream);
            Assert.Equal(48000, info.SampleRate);
            Assert.Equal(1, info.Channels);
            Assert.Equal(16, info.Format.BitsPerSample);
            Assert.Equal(WavEncoding.Pcm, info.Format.Encoding);
            Assert.Equal(120000, info.FrameCount);
        }

        var delta = set.Snippets.Single(static snippet => snippet.Side == SnippetSide.Delta);
        var decodedDelta = WavReader.ReadAll(new MemoryStream(delta.WavBytes));
        for (long frame = 0; frame < decodedDelta.FrameCount; frame++)
        {
            Assert.InRange(decodedDelta.Interleaved[frame], 0.2499f, 0.2501f);
        }

        var repeated = SnippetBuilder.Build(scope, sides, options with { Directory = directory.PathOf("other/snippets") });

        Assert.Equal(set.Snippets.Count, repeated.Snippets.Count);
        for (var index = 0; index < set.Snippets.Count; index++)
        {
            Assert.Equal(set.Snippets[index].WavBytes, repeated.Snippets[index].WavBytes);
        }
    }

    [Fact]
    public void SnippetBuilder_CapsFilesAtMaxSnippets_AndClampsTheRegionToTheBuffer()
    {
        using var directory = new TestDirectory();
        var sides = new Dictionary<SnippetSide, AudioBuffer>
        {
            [SnippetSide.Base] = Constant(0.1f, 3.0),
            [SnippetSide.Ours] = Constant(0.5f, 3.0),
            [SnippetSide.Theirs] = Constant(0.25f, 3.0),
        };
        var options = new SnippetBuildOptions
        {
            Directory = directory.PathOf("snippets"),
            StateId = "s-test02",
            PadSeconds = 1.0,
            MaxSnippets = 2,
        };

        var capped = SnippetBuilder.Build(new SnippetScope("sc-1", 1.0, 1.5), sides, options);
        Assert.True(capped.Truncated);
        Assert.Equal(["sc-1-base.wav", "sc-1-ours.wav"], capped.Snippets.Select(static snippet => snippet.File));

        var clamped = SnippetBuilder.Build(new SnippetScope("sc-2", 2.5, 3.0), sides, options with { MaxSnippets = 64 });
        Assert.False(clamped.Truncated);
        Assert.Equal(1.5, clamped.Snippets[0].StartSeconds);
        Assert.Equal(3.0, clamped.Snippets[0].EndSeconds);
        var clampedFrames = WavReader.ReadInfo(new MemoryStream(clamped.Snippets[0].WavBytes)).FrameCount;
        Assert.Equal(72000, clampedFrames);

        var outside = SnippetBuilder.Build(new SnippetScope("sc-3", 10.0, 11.0), sides, options with { MaxSnippets = 64 });
        Assert.Empty(outside.Snippets);
        Assert.False(outside.Truncated);
    }

    [Fact]
    public void HtmlReport_HasCspMeta_DataUris_Svg_AndModelJson_WithNoExternalUrls()
    {
        using var directory = new TestDirectory();
        var reference = TestSignals.Sine(440.0, -20.0, 1.0);
        var candidate = TestSignals.Gain(reference, -1.0);
        var spectrum = SpectrumAnalyzer.Analyze(reference, candidate);
        var model = ReportModel(spectrum);
        var wavBytes = Wav(Constant(0.25f, 0.2));
        var snippets = new List<ReportSnippet>
        {
            new("sc-1", "base", "sc-1-base.wav", wavBytes),
            new("sc-1", "ours", "sc-1-ours.wav", wavBytes),
        };
        var path = directory.PathOf("report.html");

        HtmlReportWriter.Write(model, snippets, path);
        var html = File.ReadAllText(path);

        Assert.Contains(
            "<meta http-equiv=\"Content-Security-Policy\" content=\"default-src 'none'; style-src 'unsafe-inline'; media-src data:\">",
            html,
            StringComparison.Ordinal);
        Assert.DoesNotContain("http://", html, StringComparison.Ordinal);
        Assert.DoesNotContain("https://", html, StringComparison.Ordinal);
        Assert.DoesNotContain("javascript:", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("<script>", html, StringComparison.Ordinal);
        Assert.Equal(1, CountOccurrences(html, "</script>"));
        Assert.Equal(2, CountOccurrences(html, "<audio controls"));
        Assert.Contains("data:audio/wav;base64,", html, StringComparison.Ordinal);
        Assert.Contains("<script id=\"dawmerge-report\" type=\"application/json\">", html, StringComparison.Ordinal);
        Assert.Contains("<svg", html, StringComparison.Ordinal);
        Assert.Contains("<rect", html, StringComparison.Ordinal);
        Assert.DoesNotContain("xmlns", html, StringComparison.Ordinal);
        Assert.Contains("Verified with warnings", html, StringComparison.Ordinal);
        Assert.Contains("Drums &lt;/script&gt;", html, StringComparison.Ordinal);
        Assert.Contains("s-abc123", html, StringComparison.Ordinal);
        Assert.Contains("songs/demo.dawproject", html, StringComparison.Ordinal);
        Assert.Contains("note one", html, StringComparison.Ordinal);

        var json = ExtractModelJson(html);
        Assert.DoesNotContain("</script", json, StringComparison.OrdinalIgnoreCase);
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        Assert.Equal("s-abc123", root.GetProperty("stateId").GetString());
        Assert.Equal("VerifiedWithWarnings", root.GetProperty("verdict").GetString());
        Assert.Equal(1, root.GetProperty("conflicts").GetArrayLength());
        Assert.Equal(1, root.GetProperty("scopes").GetArrayLength());
        var snippetsNode = root.GetProperty("snippets");
        Assert.Equal(2, snippetsNode.GetArrayLength());
        Assert.StartsWith(
            "data:audio/wav;base64,",
            snippetsNode[0].GetProperty("dataUri").GetString(),
            StringComparison.Ordinal);
        Assert.Equal("ours", snippetsNode[1].GetProperty("side").GetString());
    }

    [Fact]
    public void HtmlReport_RespectsTheEmbedBudget_AndLinksTheRest()
    {
        var model = ReportModel(spectrum: null);
        var wavBytes = Wav(Constant(0.25f, 0.2));
        var snippets = new List<ReportSnippet>
        {
            new("sc-1", "base", "sc-1-base.wav", wavBytes),
            new("sc-1", "ours", "sc-1-ours.wav", wavBytes),
        };

        var embedded = HtmlReportWriter.Render(model, snippets, new HtmlReportOptions { EmbedAudio = true, MaxEmbeddedSnippets = 8 });
        var budget = HtmlReportWriter.Render(model, snippets, new HtmlReportOptions { EmbedAudio = true, MaxEmbeddedSnippets = 1 });
        var linked = HtmlReportWriter.Render(model, snippets, new HtmlReportOptions { EmbedAudio = false, MaxEmbeddedSnippets = 8 });

        Assert.Equal(2, CountOccurrences(embedded, "<audio controls"));
        Assert.Equal(1, CountOccurrences(budget, "<audio controls"));
        Assert.Equal(0, CountOccurrences(linked, "<audio controls"));
        Assert.Contains("<a href=\"snippets/sc-1-ours.wav\">", budget, StringComparison.Ordinal);
        Assert.Contains("<a href=\"snippets/sc-1-base.wav\">", linked, StringComparison.Ordinal);
        Assert.True(budget.Length < embedded.Length, "embedding fewer snippets must shrink the report");
        Assert.Contains("no band energy measurements", embedded, StringComparison.Ordinal);
        Assert.StartsWith("data:audio/wav;base64,", SnippetEmbedder.ToDataUri(wavBytes), StringComparison.Ordinal);
    }

    [Fact]
    public void SvgChart_WithoutMeasurements_IsAPlaceholder_WithNoExternalReferences()
    {
        var placeholder = SvgChart.BandEnergy(null);
        var empty = SvgChart.BandEnergy(new SpectrumResult());

        Assert.StartsWith("<svg", placeholder, StringComparison.Ordinal);
        Assert.Contains("no band energy measurements", placeholder, StringComparison.Ordinal);
        Assert.Contains("no band energy measurements", empty, StringComparison.Ordinal);
        Assert.DoesNotContain("http", placeholder, StringComparison.Ordinal);
        Assert.DoesNotContain("xmlns", placeholder, StringComparison.Ordinal);
    }

    [Fact]
    public void ReportService_WritesReportFromState_AndEmbedsStoredSnippets()
    {
        using var directory = new TestDirectory();
        var stateDirectory = directory.PathOf("state");
        var stateId = StateId.Compute(
            "songs/demo.dawproject",
            ContentHash.OfString("base"),
            ContentHash.OfString("ours"),
            ContentHash.OfString("theirs"));
        var state = new MergeState
        {
            Id = stateId,
            ProjectPath = "songs/demo.dawproject",
            FormatId = "dawproject",
            ToolVersion = "0.1.0",
            Status = MergeStateStatus.Conflicted,
            Conflicts =
            [
                new ConflictStateRecord("c1", "FieldValue", new EntityId(EntityKind.Track, "dp:t1"), "mixer.volume"),
            ],
            Verification = new VerificationSummary(VerificationVerdict.VerifiedWithWarnings),
        };
        new MergeStateStore(stateDirectory).Save(state);
        var snippetsDirectory = Path.Combine(stateDirectory, stateId.Value, "snippets");
        SnippetBuilder.Build(
            new SnippetScope("sc-1", 0.5, 1.0),
            new Dictionary<SnippetSide, AudioBuffer>
            {
                [SnippetSide.Base] = Constant(0.1f, 2.0),
                [SnippetSide.Ours] = Constant(0.25f, 2.0),
            },
            new SnippetBuildOptions { Directory = snippetsDirectory, StateId = stateId.Value });

        var service = new ReportService(
            directory.Root,
            stateDirectory,
            toolVersion: "0.1.0",
            nowUtc: () => new DateTimeOffset(2024, 6, 1, 12, 0, 0, TimeSpan.Zero));
        var path = service.WriteReport(state);

        Assert.Equal(service.ReportPath(stateId), path);
        Assert.True(File.Exists(path));
        var html = File.ReadAllText(path);
        Assert.Contains(stateId.Value, html, StringComparison.Ordinal);
        Assert.Contains("Verified with warnings", html, StringComparison.Ordinal);
        Assert.Contains("linear balance pan approximation", html, StringComparison.Ordinal);
        Assert.Contains("c1", html, StringComparison.Ordinal);
        Assert.Equal(2, CountOccurrences(html, "<audio controls"));
        var json = ExtractModelJson(html);
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        Assert.Equal(stateId.Value, root.GetProperty("stateId").GetString());
        Assert.Equal("VerifiedWithWarnings", root.GetProperty("verdict").GetString());
        Assert.Equal(0, root.GetProperty("scopes").GetArrayLength());
        Assert.Equal(2, root.GetProperty("snippets").GetArrayLength());
    }

    private static AcousticReportModel ReportModel(SpectrumResult? spectrum)
    {
        return new AcousticReportModel
        {
            StateId = "s-abc123",
            ProjectPath = "songs/demo.dawproject",
            GeneratedAtUtc = new DateTimeOffset(2024, 6, 1, 12, 0, 0, TimeSpan.Zero),
            ToolVersion = "0.1.0",
            Verdict = VerificationVerdict.VerifiedWithWarnings,
            Conflicts =
            [
                new AcousticConflictEntry(
                    "c1",
                    "FieldValue",
                    "Track:dp:t1",
                    "mixer.volume",
                    ["ours", "theirs", "merged"],
                    null,
                    "values diverge </script><script>alert(1)</script>"),
            ],
            Scopes =
            [
                new AcousticScopeResult
                {
                    ScopeId = "sc-1",
                    ConflictId = "c1",
                    Track = "Drums </script>",
                    Window = new AcousticWindow(1.0, 2.0),
                    Sides =
                    [
                        new AcousticSideMetrics
                        {
                            Side = "base",
                            Source = "stem:bounce",
                            Available = true,
                            ResidualRmsDbfs = double.NegativeInfinity,
                            LoudnessLufs = -20.0,
                            TruePeakDbtp = -18.5,
                            Classification = DeltaClassification.BitIdentical,
                        },
                        new AcousticSideMetrics
                        {
                            Side = "ours",
                            Source = "preview",
                            Available = true,
                            ResidualRmsDbfs = -62.5,
                            LoudnessLufs = -20.2,
                            TruePeakDbtp = -18.4,
                            Classification = DeltaClassification.InaudiblyDifferent,
                        },
                        new AcousticSideMetrics { Side = "theirs", Available = false },
                    ],
                    Classification = DeltaClassification.Subtle,
                    Reasons = ["residual-below-floor: residual is below the floor"],
                    Findings = ["conflict-inaudible"],
                    Spectrum = spectrum,
                },
            ],
            Notes = ["note one"],
        };
    }

    private static string ExtractModelJson(string html)
    {
        const string open = "<script id=\"dawmerge-report\" type=\"application/json\">";
        var start = html.IndexOf(open, StringComparison.Ordinal);
        Assert.True(start >= 0, "the model script block is missing");
        start += open.Length;
        var end = html.IndexOf("</script>", start, StringComparison.Ordinal);
        Assert.True(end > start, "the model script block is not closed");
        return html[start..end];
    }

    private static int CountOccurrences(string text, string needle)
    {
        var count = 0;
        var index = text.IndexOf(needle, StringComparison.Ordinal);
        while (index >= 0)
        {
            count++;
            index = text.IndexOf(needle, index + needle.Length, StringComparison.Ordinal);
        }

        return count;
    }

    private static AudioBuffer Constant(float value, double seconds, int sampleRate = 48000, int channels = 1)
    {
        var frames = (long)Math.Round(seconds * sampleRate);
        var samples = new float[frames * channels];
        Array.Fill(samples, value);
        return new AudioBuffer(sampleRate, channels, samples, frames);
    }

    private static byte[] Wav(AudioBuffer buffer)
    {
        using var stream = new MemoryStream();
        WavWriter.Write(stream, buffer, WavSampleFormat.Pcm16);
        return stream.ToArray();
    }
}
