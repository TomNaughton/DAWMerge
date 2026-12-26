using System.Text.Json;
using ConflictResolutionEngine.Audio.Render;
using ConflictResolutionEngine.Audio.Wav;
using ConflictResolutionEngine.Cli;
using ConflictResolutionEngine.Core.Model;
using ConflictResolutionEngine.Core.State;
using ConflictResolutionEngine.Tests.Core;
using ConflictResolutionEngine.Tests.Fixtures;

namespace ConflictResolutionEngine.Tests.Cli;

public sealed class AudioVerbTests
{
    [Fact]
    public void AudioAddStem_ListStems_AndGc_FollowTheJsonContract()
    {
        using var directory = new TestDirectory();
        var projectBytes = ProjectBytes();
        File.WriteAllBytes(directory.PathOf("song.dawproject"), projectBytes);
        var wavBytes = Wav(Constant(0.25f, 0.2, channels: 2));
        var wavPath = directory.PathOf("drums.wav");
        File.WriteAllBytes(wavPath, wavBytes);

        var add = CliHarness.Run(
        [
            "audio",
            "add-stem",
            "--project",
            "song.dawproject",
            "--file",
            wavPath,
            "--scope",
            "track",
            "--track",
            "Drums",
            "--renderer",
            "bounce",
            "--json",
            "--repo",
            directory.Root,
        ]);

        Assert.Equal(ExitCodes.Success, add.ExitCode);
        Assert.Equal(string.Empty, add.Stderr);
        string id;
        string blobFile;
        using (var document = CliHarness.ParseJsonObject(add))
        {
            var root = document.RootElement;
            Assert.True(root.GetProperty("ok").GetBoolean());
            Assert.Equal(0, root.GetProperty("exitCode").GetInt32());
            id = root.GetProperty("id").GetString()!;
            Assert.StartsWith("st-", id, StringComparison.Ordinal);
            Assert.Equal(13, id.Length);
            Assert.Equal("song.dawproject", root.GetProperty("projectPath").GetString());
            Assert.Equal(ContentHash.Of(projectBytes).ToString(), root.GetProperty("projectRevision").GetString());
            Assert.Equal("Track:dp:t1", root.GetProperty("trackKey").GetString());
            Assert.Equal("Drums", root.GetProperty("trackName").GetString());
            Assert.Equal("track", root.GetProperty("scope").GetString());
            Assert.Equal(0.0, root.GetProperty("startSeconds").GetDouble());
            Assert.Equal(0.2, root.GetProperty("durationSeconds").GetDouble(), 6);
            var format = root.GetProperty("format").GetString()!;
            Assert.Contains("48000 Hz", format, StringComparison.Ordinal);
            Assert.Contains("2 ch", format, StringComparison.Ordinal);
            Assert.Equal("bounce", root.GetProperty("renderer").GetString());
            blobFile = root.GetProperty("blobFile").GetString()!;
            Assert.EndsWith(".wav", blobFile, StringComparison.Ordinal);
            Assert.Equal(68, blobFile.Length);
            Assert.Equal(64, root.GetProperty("blobHash").GetString()!.Length);
            Assert.Equal(JsonValueKind.Null, root.GetProperty("stateId").ValueKind);
            Assert.Equal(0, root.GetProperty("warnings").GetArrayLength());
        }

        Assert.True(File.Exists(directory.PathOf(".dawmerge/audio/manifest.json")));
        Assert.True(File.Exists(directory.PathOf(".dawmerge/audio/blobs/" + blobFile)));

        var list = CliHarness.Run(["audio", "list-stems", "--json", "--repo", directory.Root]);
        Assert.Equal(ExitCodes.Success, list.ExitCode);
        using (var document = CliHarness.ParseJsonObject(list))
        {
            var entries = document.RootElement.GetProperty("entries");
            Assert.Equal(1, entries.GetArrayLength());
            Assert.Equal(id, entries[0].GetProperty("id").GetString());
        }

        var text = CliHarness.Run(["audio", "list-stems", "--repo", directory.Root]);
        Assert.Equal(ExitCodes.Success, text.ExitCode);
        Assert.Equal(string.Empty, text.Stderr);
        Assert.Contains(id, text.Stdout, StringComparison.Ordinal);
        Assert.Contains("Drums", text.Stdout, StringComparison.Ordinal);

        var orphan = new string('a', 64) + ".wav";
        File.WriteAllBytes(directory.PathOf(".dawmerge/audio/blobs/" + orphan), wavBytes);
        var dryRun = CliHarness.Run(["audio", "gc", "--dry-run", "--json", "--repo", directory.Root]);
        Assert.Equal(ExitCodes.Success, dryRun.ExitCode);
        using (var document = CliHarness.ParseJsonObject(dryRun))
        {
            var root = document.RootElement;
            Assert.True(root.GetProperty("dryRun").GetBoolean());
            Assert.Equal([orphan], root.GetProperty("deletedBlobs").EnumerateArray().Select(static item => item.GetString()));
            Assert.Equal(wavBytes.Length, root.GetProperty("freedBytes").GetInt64());
            Assert.Equal(0, root.GetProperty("missingBlobs").GetArrayLength());
        }

        Assert.True(File.Exists(directory.PathOf(".dawmerge/audio/blobs/" + orphan)));
        var collect = CliHarness.Run(["audio", "gc", "--json", "--repo", directory.Root]);
        Assert.Equal(ExitCodes.Success, collect.ExitCode);
        Assert.False(File.Exists(directory.PathOf(".dawmerge/audio/blobs/" + orphan)));
        Assert.True(File.Exists(directory.PathOf(".dawmerge/audio/blobs/" + blobFile)));

        File.Delete(directory.PathOf(".dawmerge/audio/blobs/" + blobFile));
        var missing = CliHarness.Run(["audio", "gc", "--dry-run", "--json", "--repo", directory.Root]);
        using (var document = CliHarness.ParseJsonObject(missing))
        {
            Assert.Equal([blobFile], document.RootElement.GetProperty("missingBlobs").EnumerateArray().Select(static item => item.GetString()));
            Assert.Equal(0, document.RootElement.GetProperty("deletedBlobs").GetArrayLength());
        }
    }

    [Fact]
    public void AudioAddStem_RejectsUnknownAmbiguousAndMismatchedStems()
    {
        using var directory = new TestDirectory();
        File.WriteAllBytes(directory.PathOf("song.dawproject"), ProjectBytes());
        var stereo48 = directory.PathOf("drums48k.wav");
        File.WriteAllBytes(stereo48, Wav(Constant(0.25f, 0.2, channels: 2)));
        var stereo44 = directory.PathOf("bass44k.wav");
        File.WriteAllBytes(stereo44, Wav(Constant(0.25f, 0.2, sampleRate: 44100, channels: 2)));

        var unknown = CliHarness.Run(
        [
            "audio", "add-stem", "--project", "song.dawproject", "--file", stereo48,
            "--scope", "track", "--track", "Nope", "--json", "--repo", directory.Root,
        ]);
        Assert.Equal(ExitCodes.ConflictsOrFailed, unknown.ExitCode);
        Assert.Contains("Available tracks", unknown.Stderr, StringComparison.Ordinal);
        using (var document = CliHarness.ParseJsonObject(unknown))
        {
            Assert.False(document.RootElement.GetProperty("ok").GetBoolean());
            Assert.Equal("stem-add-failed", document.RootElement.GetProperty("error").GetProperty("code").GetString());
        }

        var builder = DawProjectFixtureBuilder.CreateRich();
        builder.Root.Descendants("Track").First(element => element.Attribute("id")?.Value == "t2").SetAttributeValue("name", "DRUMS");
        File.WriteAllBytes(directory.PathOf("ambiguous.dawproject"), builder.BuildBytes());
        var ambiguous = CliHarness.Run(
        [
            "audio", "add-stem", "--project", "ambiguous.dawproject", "--file", stereo48,
            "--scope", "track", "--track", "drums", "--repo", directory.Root,
        ]);
        Assert.Equal(ExitCodes.ConflictsOrFailed, ambiguous.ExitCode);
        Assert.Contains("ambiguous", ambiguous.Stderr, StringComparison.Ordinal);
        Assert.Contains("Track:dp:t2", ambiguous.Stderr, StringComparison.Ordinal);

        var first = CliHarness.Run(
        [
            "audio", "add-stem", "--project", "song.dawproject", "--file", stereo48,
            "--scope", "track", "--track", "Drums", "--repo", directory.Root,
        ]);
        Assert.Equal(ExitCodes.Success, first.ExitCode);

        var mismatch = CliHarness.Run(
        [
            "audio", "add-stem", "--project", "song.dawproject", "--file", stereo44,
            "--scope", "track", "--track", "Bass", "--repo", directory.Root,
        ]);
        Assert.Equal(ExitCodes.ConflictsOrFailed, mismatch.ExitCode);
        Assert.Contains("--allow-mismatch", mismatch.Stderr, StringComparison.Ordinal);

        var allowed = CliHarness.Run(
        [
            "audio", "add-stem", "--project", "song.dawproject", "--file", stereo44,
            "--scope", "track", "--track", "Bass", "--allow-mismatch", "--json", "--repo", directory.Root,
        ]);
        Assert.Equal(ExitCodes.Success, allowed.ExitCode);
        Assert.Contains("warning: WAV layout", allowed.Stderr, StringComparison.Ordinal);
        using (var document = CliHarness.ParseJsonObject(allowed))
        {
            Assert.Equal(1, document.RootElement.GetProperty("warnings").GetArrayLength());
        }

        var badScope = CliHarness.Run(
        [
            "audio", "add-stem", "--project", "song.dawproject", "--file", stereo48,
            "--scope", "nope", "--track", "Drums", "--repo", directory.Root,
        ]);
        Assert.Equal(ExitCodes.UsageError, badScope.ExitCode);

        var badAction = CliHarness.Run(["audio", "frobnicate", "--repo", directory.Root]);
        Assert.Equal(ExitCodes.UsageError, badAction.ExitCode);
    }

    [Fact]
    public void AudioRenderPlan_ListsTracks_ConflictRegions_AndCopyReadyCommands()
    {
        using var directory = new TestDirectory();
        File.WriteAllBytes(directory.PathOf("song.dawproject"), ProjectBytes());

        var plan = CliHarness.Run(["audio", "render-plan", "--project", "song.dawproject", "--repo", directory.Root]);

        Assert.Equal(ExitCodes.Success, plan.ExitCode);
        Assert.Equal(string.Empty, plan.Stderr);
        Assert.Contains("# Stem render plan — song.dawproject", plan.Stdout, StringComparison.Ordinal);
        Assert.Contains("| Drums | `Track:dp:t1` | audio+midi |", plan.Stdout, StringComparison.Ordinal);
        Assert.Contains("| Bass | `Track:dp:t2` | empty |", plan.Stdout, StringComparison.Ordinal);
        Assert.Contains(
            "dawmerge audio add-stem --project \"song.dawproject\" --track \"Track:dp:t1\" --scope track --file <drums.wav>",
            plan.Stdout,
            StringComparison.Ordinal);
        Assert.DoesNotContain("## Conflict regions", plan.Stdout, StringComparison.Ordinal);

        var stateId = new StateId("s-plan000001");
        new MergeStateStore(directory.PathOf(".dawmerge/state")).Save(new MergeState
        {
            Id = stateId,
            ProjectPath = "song.dawproject",
            Conflicts =
            [
                new ConflictStateRecord("c1", "FieldValue", new EntityId(EntityKind.Track, "dp:t1"), "mixer.volume"),
            ],
        });

        var withState = CliHarness.Run(
        [
            "audio", "render-plan", "--project", "song.dawproject", "--state", stateId.Value, "--repo", directory.Root,
        ]);

        Assert.Equal(ExitCodes.Success, withState.ExitCode);
        Assert.Contains("## Conflict regions", withState.Stdout, StringComparison.Ordinal);
        Assert.Contains("### Drums — `Track:dp:t1`", withState.Stdout, StringComparison.Ordinal);
        Assert.Contains("`c1` FieldValue on `mixer.volume` (unresolved)", withState.Stdout, StringComparison.Ordinal);

        var outPath = directory.PathOf("plan.md");
        var written = CliHarness.Run(
        [
            "audio", "render-plan", "--project", "song.dawproject", "--state", stateId.Value,
            "--out", outPath, "--repo", directory.Root,
        ]);
        Assert.Equal(ExitCodes.Success, written.ExitCode);
        Assert.Equal(outPath, written.Stdout.Trim());
        Assert.Equal(withState.Stdout, File.ReadAllText(outPath));

        var json = CliHarness.Run(["audio", "render-plan", "--project", "song.dawproject", "--json", "--repo", directory.Root]);
        Assert.Equal(ExitCodes.Success, json.ExitCode);
        using var document = CliHarness.ParseJsonObject(json);
        Assert.Contains(
            "# Stem render plan",
            document.RootElement.GetProperty("markdown").GetString(),
            StringComparison.Ordinal);
    }

    [Fact]
    public void Hear_WritesTheRequestedSide_AndExplainsMissingMergedSnippets()
    {
        using var directory = new TestDirectory();
        File.WriteAllBytes(directory.PathOf("song.dawproject"), ProjectBytes());
        var stateId = new StateId("s-hear000001");
        var stateDirectory = directory.PathOf(".dawmerge/state");
        SaveStateWithSnippets(stateDirectory, stateId);

        var outPath = directory.PathOf("out/ours.wav");
        var heard = CliHarness.Run(
        [
            "hear", "sc-1", "--side", "ours", "--state", stateId.Value, "--out", outPath,
            "--json", "--repo", directory.Root,
        ]);

        Assert.Equal(ExitCodes.Success, heard.ExitCode);
        Assert.Equal(string.Empty, heard.Stderr);
        using (var document = CliHarness.ParseJsonObject(heard))
        {
            var root = document.RootElement;
            Assert.Equal(stateId.Value, root.GetProperty("stateId").GetString());
            Assert.Equal("sc-1", root.GetProperty("target").GetString());
            Assert.Equal("ours", root.GetProperty("side").GetString());
            Assert.Equal("sc-1-ours.wav", root.GetProperty("snippet").GetString());
            Assert.Equal(Path.GetFullPath(outPath), root.GetProperty("path").GetString());
            Assert.False(root.GetProperty("opened").GetBoolean());
        }

        Assert.True(File.Exists(outPath));
        var wavBytes = File.ReadAllBytes(outPath);
        Assert.Equal(
            File.ReadAllBytes(Path.Combine(stateDirectory, stateId.Value, "snippets", "sc-1-ours.wav")),
            wavBytes);
        using (var stream = new MemoryStream(wavBytes))
        {
            var info = WavReader.ReadInfo(stream);
            Assert.Equal(48000, info.SampleRate);
            Assert.Equal(16, info.Format.BitsPerSample);
        }

        var latest = CliHarness.Run(
            ["hear", "sc-1", "--side", "base", "--out", directory.PathOf("out/base.wav"), "--repo", directory.Root]);
        Assert.Equal(ExitCodes.Success, latest.ExitCode);
        Assert.True(File.Exists(directory.PathOf("out/base.wav")));

        var merged = CliHarness.Run(
            ["hear", "sc-1", "--side", "merged", "--state", stateId.Value, "--repo", directory.Root]);
        Assert.Equal(ExitCodes.ConflictsOrFailed, merged.ExitCode);
        Assert.Contains("No merged snippet", merged.Stderr, StringComparison.Ordinal);
        Assert.Contains("audio add-stem", merged.Stderr, StringComparison.Ordinal);

        var missing = CliHarness.Run(
            ["hear", "sc-1", "--side", "theirs", "--state", stateId.Value, "--repo", directory.Root]);
        Assert.Equal(ExitCodes.ConflictsOrFailed, missing.ExitCode);
        Assert.Contains("Available:", missing.Stderr, StringComparison.Ordinal);
        Assert.Contains("sc-1-base.wav", missing.Stderr, StringComparison.Ordinal);

        var badSide = CliHarness.Run(["hear", "sc-1", "--side", "sideways", "--repo", directory.Root]);
        Assert.Equal(ExitCodes.UsageError, badSide.ExitCode);
    }

    [Fact]
    public void Report_PrintsTheReportPath_AndWritesTheOfflineHtml()
    {
        using var directory = new TestDirectory();
        File.WriteAllBytes(directory.PathOf("song.dawproject"), ProjectBytes());
        var stateId = new StateId("s-report0001");
        var stateDirectory = directory.PathOf(".dawmerge/state");
        SaveStateWithSnippets(stateDirectory, stateId);

        var text = CliHarness.Run(["report", "--state", stateId.Value, "--repo", directory.Root]);

        Assert.Equal(ExitCodes.Success, text.ExitCode);
        Assert.Equal(string.Empty, text.Stderr);
        var expectedPath = Path.Combine(stateDirectory, stateId.Value, "report.html");
        Assert.Equal(expectedPath, text.Stdout.Trim());
        Assert.True(File.Exists(expectedPath));
        var html = File.ReadAllText(expectedPath);
        Assert.Contains(
            "default-src 'none'; style-src 'unsafe-inline'; media-src data:",
            html,
            StringComparison.Ordinal);
        Assert.Contains("<audio controls", html, StringComparison.Ordinal);
        Assert.DoesNotContain("http://", html, StringComparison.Ordinal);
        Assert.DoesNotContain("https://", html, StringComparison.Ordinal);

        var json = CliHarness.Run(["report", "--json", "--repo", directory.Root]);
        Assert.Equal(ExitCodes.Success, json.ExitCode);
        using (var document = CliHarness.ParseJsonObject(json))
        {
            var root = document.RootElement;
            Assert.Equal(stateId.Value, root.GetProperty("stateId").GetString());
            Assert.Equal(expectedPath, root.GetProperty("reportPath").GetString());
            Assert.Equal("VerifiedWithWarnings", root.GetProperty("verdict").GetString());
            Assert.False(root.GetProperty("opened").GetBoolean());
        }

        var unknown = CliHarness.Run(["report", "--state", "s-nope000001", "--repo", directory.Root]);
        Assert.Equal(ExitCodes.ConflictsOrFailed, unknown.ExitCode);
        Assert.Contains("s-nope000001", unknown.Stderr, StringComparison.Ordinal);
    }

    /// <summary>The rich DAWproject fixture with a real generated WAV in its media entry.</summary>
    private static byte[] ProjectBytes()
    {
        return DawProjectFixtureBuilder.CreateRich()
            .WithEntry("audio/kick.wav", Wav(Constant(0.25f, 0.2, channels: 2)))
            .BuildBytes();
    }

    private static void SaveStateWithSnippets(string stateDirectory, StateId stateId)
    {
        new MergeStateStore(stateDirectory).Save(new MergeState
        {
            Id = stateId,
            ProjectPath = "song.dawproject",
            FormatId = "dawproject",
            ToolVersion = "0.1.0",
            Status = MergeStateStatus.Conflicted,
            Conflicts =
            [
                new ConflictStateRecord("c1", "FieldValue", new EntityId(EntityKind.Track, "dp:t1"), "mixer.volume"),
            ],
            Verification = new VerificationSummary(VerificationVerdict.VerifiedWithWarnings),
        });
        SnippetBuilder.Build(
            new SnippetScope("sc-1", 0.25, 0.5),
            new Dictionary<SnippetSide, AudioBuffer>
            {
                [SnippetSide.Base] = Constant(0.1f, 1.0),
                [SnippetSide.Ours] = Constant(0.25f, 1.0),
            },
            new SnippetBuildOptions
            {
                Directory = Path.Combine(stateDirectory, stateId.Value, "snippets"),
                StateId = stateId.Value,
            });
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
