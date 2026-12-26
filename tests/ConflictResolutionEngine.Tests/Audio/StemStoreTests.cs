using ConflictResolutionEngine.Audio.Stems;
using ConflictResolutionEngine.Audio.Wav;
using ConflictResolutionEngine.Core.Model;
using ConflictResolutionEngine.Core.State;
using ConflictResolutionEngine.Engine;
using ConflictResolutionEngine.Tests.Core;
using ConflictResolutionEngine.Tests.Fixtures;
using ConflictResolutionEngine.Vcs.Git;

namespace ConflictResolutionEngine.Tests.Audio;

public sealed class StemStoreTests
{
    [Fact]
    public void Add_StoresBlobBySha256_FillsFormat_AndDedupesPayloads()
    {
        using var directory = new TestDirectory();
        var store = new StemStore(directory.Root);
        var bytes = Wav(Constant(0.25f, 0.1));
        var entry = Entry("st-0000000001", "song.als", "Track:als:1");

        var stored = store.Add(bytes, entry);

        Assert.Equal(ContentHash.Of(bytes), stored.BlobHash);
        Assert.Equal(stored.BlobHash + ".wav", stored.BlobFile);
        Assert.Equal(48000, stored.Format.SampleRate);
        Assert.Equal(1, stored.Format.Channels);
        Assert.Equal(16, stored.Format.BitsPerSample);
        Assert.Equal("pcm", stored.Format.Encoding);
        Assert.True(File.Exists(store.BlobPath(stored.BlobFile)));
        Assert.Single(store.LoadManifest().Entries);

        var second = store.Add(bytes, Entry("st-0000000002", "song.als", "Track:als:2"));

        Assert.Equal(stored.BlobFile, second.BlobFile);
        Assert.Single(Directory.GetFiles(store.BlobsDirectory, "*.wav"));
        Assert.Equal(2, store.LoadManifest().Entries.Count);
    }

    [Fact]
    public void Add_SameId_ReplacesTheEntry_AndLeavesTheOldBlobForGc()
    {
        using var directory = new TestDirectory();
        var store = new StemStore(directory.Root);
        var first = store.Add(
            Wav(Constant(0.25f, 0.1)),
            Entry("st-0000000001", "song.als", "Track:als:1") with { Renderer = "bounce-v1" });
        var second = store.Add(
            Wav(Constant(0.5f, 0.1)),
            Entry("st-0000000001", "song.als", "Track:als:1") with { Renderer = "bounce-v2" });

        var entry = Assert.Single(store.LoadManifest().Entries);
        Assert.Equal("bounce-v2", entry.Renderer);
        Assert.Equal(second.BlobFile, entry.BlobFile);
        Assert.NotEqual(first.BlobFile, second.BlobFile);
        Assert.True(File.Exists(store.BlobPath(first.BlobFile)));
        Assert.True(File.Exists(store.BlobPath(second.BlobFile)));
    }

    [Fact]
    public void Add_RejectsPayloadsThatAreNotWav()
    {
        using var directory = new TestDirectory();
        var store = new StemStore(directory.Root);

        var exception = Assert.Throws<ArgumentException>(
            () => store.Add("not a wav"u8.ToArray(), Entry("st-0000000001", "song.als", "Track:als:1")));

        Assert.Contains("WAV", exception.Message, StringComparison.Ordinal);
        Assert.False(Directory.Exists(store.BlobsDirectory));
        Assert.False(File.Exists(store.ManifestPath));
    }

    [Fact]
    public void Gc_KeepsReferencedBlobs_DeletesUnreferenced_AndReportsMissing()
    {
        using var directory = new TestDirectory();
        var store = new StemStore(directory.Root);
        var replaced = store.Add(Wav(Constant(0.25f, 0.1)), Entry("st-0000000001", "song.als", "Track:als:1"));
        var kept = store.Add(Wav(Constant(0.5f, 0.1)), Entry("st-0000000002", "song.als", "Track:als:2"));
        var newest = store.Add(Wav(Constant(0.75f, 0.1)), Entry("st-0000000001", "song.als", "Track:als:1"));
        Assert.NotEqual(replaced.BlobFile, newest.BlobFile);

        var dryRun = store.Gc(dryRun: true);
        Assert.True(dryRun.DryRun);
        Assert.Equal([replaced.BlobFile], dryRun.DeletedBlobs);
        Assert.True(File.Exists(store.BlobPath(replaced.BlobFile)));
        Assert.Equal(new FileInfo(store.BlobPath(replaced.BlobFile)).Length, dryRun.FreedBytes);

        File.Delete(store.BlobPath(kept.BlobFile));
        var collected = store.Gc();

        Assert.False(collected.DryRun);
        Assert.Equal([replaced.BlobFile], collected.DeletedBlobs);
        Assert.Equal([kept.BlobFile], collected.MissingBlobs);
        Assert.False(File.Exists(store.BlobPath(replaced.BlobFile)));
        Assert.True(File.Exists(store.BlobPath(newest.BlobFile)));
    }

    [Fact]
    public void Manifest_RoundTripsThroughDisk_WithCamelCaseJson()
    {
        using var directory = new TestDirectory();
        var store = new StemStore(directory.Root);
        var stored = store.Add(Wav(Constant(0.25f, 0.1)), Entry("st-0000000001", "songs/demo.als", "Track:als:1") with
        {
            Renderer = "bounce",
            StateId = "s-abc123",
            Scope = StemScope.Region,
            StartSeconds = 1.5,
            DurationSeconds = 4.0,
        });

        var reloaded = new StemStore(directory.Root).LoadManifest();
        var entry = Assert.Single(reloaded.Entries);
        Assert.Equal(stored, entry);
        Assert.Equal(1, reloaded.SchemaVersion);
        var json = File.ReadAllText(store.ManifestPath);
        Assert.Contains("\"schemaVersion\":1", json, StringComparison.Ordinal);
        Assert.Contains("\"entries\":[", json, StringComparison.Ordinal);
        Assert.Contains("\"scope\":\"region\"", json, StringComparison.Ordinal);
        Assert.Contains("\"stateId\":\"s-abc123\"", json, StringComparison.Ordinal);
    }

    [Fact]
    public void Locator_FindsNewestEntry_ForExactKeys_AndFilters()
    {
        var revision = ContentHash.OfString("revision");
        var older = Entry("st-0000000001", "song.als", "Track:rpp:t1") with
        {
            RenderedAtUtc = new DateTimeOffset(2024, 1, 1, 0, 0, 0, TimeSpan.Zero),
        };
        var newer = Entry("st-0000000002", "song.als", "Track:rpp:t1") with
        {
            RenderedAtUtc = new DateTimeOffset(2024, 2, 1, 0, 0, 0, TimeSpan.Zero),
        };
        var otherScope = Entry("st-0000000003", "song.als", "Track:rpp:t1") with { Scope = StemScope.Region };
        var otherTrack = Entry("st-0000000004", "song.als", "Track:rpp:t2");
        var otherRevision = Entry("st-0000000005", "song.als", "Track:rpp:t1") with
        {
            ProjectRevision = ContentHash.OfString("other"),
        };
        var manifest = new StemManifest
        {
            Entries = [older, otherScope, otherTrack, otherRevision, newer],
        };

        var found = StemLocator.Find(manifest, "./song.als", revision, "Track:rpp:t1", StemScope.Track);

        Assert.NotNull(found);
        Assert.Equal("st-0000000002", found!.Id);
        Assert.Null(StemLocator.Find(manifest, "other.als", revision, "Track:rpp:t1", StemScope.Track));
        Assert.Null(StemLocator.Find(manifest, "song.als", revision, "Track:rpp:t1", StemScope.Bus));
        Assert.Null(StemLocator.Find(manifest, "song.als", revision, "Track:rpp:nope", StemScope.Track));
        Assert.Equal(3, StemLocator.FindAll(manifest, "song.als", revision, "Track:rpp:t1").Count);
        Assert.Equal(5, StemLocator.FindAll(manifest, "song.als").Count);
    }

    [Fact]
    public void Key_IsStable_AndSensitiveToEveryInput()
    {
        var revision = ContentHash.OfString("revision");
        var key = StemKey.Compute("songs/demo.als", revision, "Track:als:1", StemScope.Track, 0.0, 4.0);

        Assert.StartsWith("st-", key, StringComparison.Ordinal);
        Assert.Equal(13, key.Length);
        Assert.Equal(key, StemKey.Compute("songs\\demo.als", revision, "Track:als:1", StemScope.Track, 0.0, 4.0));
        Assert.Equal(key, StemKey.Compute("songs/demo.als", revision, "Track:als:1", StemScope.Track, 0.0, 4.0000001));
        Assert.NotEqual(key, StemKey.Compute("songs/demo.als", revision, "Track:als:1", StemScope.Track, 1.0, 4.0));
        Assert.NotEqual(key, StemKey.Compute("songs/demo.als", revision, "Track:als:1", StemScope.Track, 0.0, 5.0));
        Assert.NotEqual(key, StemKey.Compute("songs/demo.als", revision, "Track:als:1", StemScope.Region, 0.0, 4.0));
        Assert.NotEqual(key, StemKey.Compute("songs/demo.als", revision, "Track:als:2", StemScope.Track, 0.0, 4.0));
        Assert.NotEqual(key, StemKey.Compute("songs/other.als", revision, "Track:als:1", StemScope.Track, 0.0, 4.0));
        Assert.NotEqual(
            key,
            StemKey.Compute("songs/demo.als", ContentHash.OfString("x"), "Track:als:1", StemScope.Track, 0.0, 4.0));
    }

    [Theory]
    [InlineData("track", StemScope.Track)]
    [InlineData("Bus", StemScope.Bus)]
    [InlineData("MASTER", StemScope.Master)]
    [InlineData("region", StemScope.Region)]
    public void Scope_TokensRoundTrip(string token, StemScope expected)
    {
        Assert.True(StemScopes.TryParse(token, out var parsed));
        Assert.Equal(expected, parsed);
        Assert.Equal(token.ToLowerInvariant(), parsed.ToToken());
    }

    private static StemEntry Entry(string id, string projectPath, string trackKey)
    {
        return new StemEntry
        {
            Id = id,
            ProjectPath = projectPath,
            ProjectRevision = ContentHash.OfString("revision"),
            TrackKey = trackKey,
            TrackName = trackKey,
            Scope = StemScope.Track,
            StartSeconds = 0.0,
            DurationSeconds = 1.0,
            Renderer = "test",
            ToolVersion = "0.1.0",
            RenderedAtUtc = new DateTimeOffset(2024, 6, 1, 12, 0, 0, TimeSpan.Zero),
        };
    }

    private static AudioBuffer Constant(float value, double seconds, int sampleRate = 48000, int channels = 1)
    {
        var frames = (long)Math.Round(seconds * sampleRate);
        var samples = new float[frames * channels];
        Array.Fill(samples, value);
        return new AudioBuffer(sampleRate, channels, samples, frames);
    }

    private static byte[] Wav(AudioBuffer buffer, WavSampleFormat format = WavSampleFormat.Pcm16)
    {
        using var stream = new MemoryStream();
        WavWriter.Write(stream, buffer, format);
        return stream.ToArray();
    }
}

/// <summary>Service-level stem tests: track resolution, revision resolution and layout checks.</summary>
public sealed class StemsServiceTests
{
    [Fact]
    public void AddStem_ResolvesTrackByName_ByKey_AndRejectsUnknownOrAmbiguousNames()
    {
        using var directory = new TestDirectory();
        var projectBytes = DawProjectFixtureBuilder.CreateRich().BuildBytes();
        File.WriteAllBytes(directory.PathOf("song.dawproject"), projectBytes);
        var wavBytes = Wav(Constant(0.25f, 0.2));
        var wavPath = directory.PathOf("drums.wav");
        File.WriteAllBytes(wavPath, wavBytes);
        var service = new StemsService(directory.Root, directory.PathOf("state"));

        var byName = service.AddStem(new AddStemRequest("song.dawproject", wavPath, StemScope.Track, "drums"));

        Assert.Equal("Track:dp:t1", byName.Entry.TrackKey);
        Assert.Equal("Drums", byName.Entry.TrackName);
        Assert.Equal("song.dawproject", byName.Entry.ProjectPath);
        Assert.Equal(ContentHash.Of(projectBytes), byName.Entry.ProjectRevision);
        Assert.Equal("unknown", byName.Entry.Renderer);
        Assert.Equal(0.2, byName.Entry.DurationSeconds, 6);
        Assert.Empty(byName.Warnings);
        Assert.Equal(
            StemKey.Compute("song.dawproject", ContentHash.Of(projectBytes), "Track:dp:t1", StemScope.Track, 0.0, byName.Entry.DurationSeconds),
            byName.Entry.Id);
        Assert.Equal(wavBytes, service.Store.ReadBlob(byName.Entry));

        var byKey = service.AddStem(new AddStemRequest("song.dawproject", wavPath, StemScope.Track, "Track:dp:t2"));
        Assert.Equal("Track:dp:t2", byKey.Entry.TrackKey);

        var unknown = Assert.Throws<InvalidOperationException>(
            () => service.AddStem(new AddStemRequest("song.dawproject", wavPath, StemScope.Track, "Nope")));
        Assert.Contains("Available tracks", unknown.Message, StringComparison.Ordinal);

        var builder = DawProjectFixtureBuilder.CreateRich();
        var bass = builder.Root.Descendants("Track").First(element => element.Attribute("id")?.Value == "t2");
        bass.SetAttributeValue("name", "DRUMS");
        File.WriteAllBytes(directory.PathOf("ambiguous.dawproject"), builder.BuildBytes());

        var ambiguous = Assert.Throws<InvalidOperationException>(
            () => service.AddStem(new AddStemRequest("ambiguous.dawproject", wavPath, StemScope.Track, "drums")));
        Assert.Contains("ambiguous", ambiguous.Message, StringComparison.Ordinal);
        Assert.Contains("Track:dp:t2", ambiguous.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AddStem_ResolvesHeadThroughGit_AndMergedThroughState()
    {
        using var repo = new TempGitRepo();
        var headBytes = DawProjectFixtureBuilder.CreateRich().BuildBytes();
        repo.Write("song.dawproject", headBytes);
        repo.Commit("add project");

        var builder = DawProjectFixtureBuilder.CreateRich();
        var bass = builder.Root.Descendants("Track").First(element => element.Attribute("id")?.Value == "t2");
        bass.SetAttributeValue("name", "Bass Session");
        var worktreeBytes = builder.BuildBytes();
        repo.Write("song.dawproject", worktreeBytes);
        var wavBytes = Wav(Constant(0.25f, 0.1));
        var wavPath = repo.Write("drums.wav", wavBytes);

        var service = new StemsService(
            repo.Root,
            repo.StateDirectory,
            revisionResolver: (relativePath, revision) =>
            {
                var bytes = GitProcess.TryReadFileAtRevision(repo.Root, revision, relativePath);
                return bytes is null ? null : ContentHash.Of(bytes);
            });

        var head = service.AddStem(new AddStemRequest("song.dawproject", wavPath, StemScope.Track, "Drums", Revision: "HEAD"));

        Assert.Equal(ContentHash.Of(headBytes), head.Entry.ProjectRevision);
        Assert.NotEqual(ContentHash.Of(worktreeBytes), head.Entry.ProjectRevision);
        Assert.Equal(wavBytes, service.Store.ReadBlob(head.Entry));

        var stateId = StateId.Compute(
            "song.dawproject",
            ContentHash.OfString("base"),
            ContentHash.OfString("ours"),
            ContentHash.OfString("theirs"));
        new MergeStateStore(repo.StateDirectory).Save(new MergeState
        {
            Id = stateId,
            ProjectPath = "song.dawproject",
            FinalMergedHash = ContentHash.OfString("merged"),
        });

        var merged = service.AddStem(new AddStemRequest(
            "song.dawproject",
            wavPath,
            StemScope.Track,
            "Drums",
            Revision: "merged",
            StateId: stateId.Value));

        Assert.Equal(ContentHash.OfString("merged"), merged.Entry.ProjectRevision);
        Assert.Equal(stateId.Value, merged.Entry.StateId);

        var withoutState = Assert.Throws<InvalidOperationException>(
            () => service.AddStem(new AddStemRequest("song.dawproject", wavPath, StemScope.Track, "Drums", Revision: "merged")));
        Assert.Contains("--state", withoutState.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AddStem_RejectsLayoutMismatch_UnlessAllowedWithAWarning()
    {
        using var directory = new TestDirectory();
        File.WriteAllBytes(directory.PathOf("song.dawproject"), DawProjectFixtureBuilder.CreateRich().BuildBytes());
        var stereo48 = directory.PathOf("drums48k.wav");
        File.WriteAllBytes(stereo48, Wav(Constant(0.25f, 0.1, 48000, 2)));
        var stereo44 = directory.PathOf("bass44k.wav");
        File.WriteAllBytes(stereo44, Wav(Constant(0.25f, 0.1, 44100, 2)));
        var service = new StemsService(directory.Root, directory.PathOf("state"));

        var first = service.AddStem(new AddStemRequest("song.dawproject", stereo48, StemScope.Track, "Drums"));

        Assert.Empty(first.Warnings);
        Assert.Equal(48000, first.Entry.Format.SampleRate);
        Assert.Equal(2, first.Entry.Format.Channels);
        var mismatch = Assert.Throws<InvalidOperationException>(
            () => service.AddStem(new AddStemRequest("song.dawproject", stereo44, StemScope.Track, "Bass")));
        Assert.Contains("--allow-mismatch", mismatch.Message, StringComparison.Ordinal);

        var allowed = service.AddStem(new AddStemRequest(
            "song.dawproject",
            stereo44,
            StemScope.Track,
            "Bass",
            AllowMismatch: true));

        var warning = Assert.Single(allowed.Warnings);
        Assert.Contains("44100", warning, StringComparison.Ordinal);
        Assert.Equal(44100, allowed.Entry.Format.SampleRate);
        Assert.Equal(2, service.ListStems("song.dawproject").Count);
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
