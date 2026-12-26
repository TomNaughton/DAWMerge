using ConflictResolutionEngine.Audio.Stems;
using ConflictResolutionEngine.Audio.Wav;
using ConflictResolutionEngine.Core.Config;
using ConflictResolutionEngine.Core.Conflicts;
using ConflictResolutionEngine.Core.Merge;
using ConflictResolutionEngine.Core.Model;
using ConflictResolutionEngine.Core.State;
using ConflictResolutionEngine.Engine;
using ConflictResolutionEngine.Tests.Core;

namespace ConflictResolutionEngine.Tests.Verify;

/// <summary>
/// A temporary repository with one merge state on disk: a volume conflict on track A over the
/// window <c>[0, 2]</c> s, four side byte blobs and a stem store whose contents each test chooses.
/// </summary>
internal sealed class VerificationFixture : IDisposable
{
    private readonly TestDirectory _directory = new();

    public VerificationFixture()
    {
        RepoRoot = _directory.Root;
        StateDirectory = Path.Combine(RepoRoot, ".dawmerge", "state");
        Directory.CreateDirectory(StateDirectory);
        Store = new StemStore(RepoRoot);
        Graph = VerifyTestSupport.Graph();
        Timeline = VerifyTestSupport.Timeline(4.0);
        BaseHash = ContentHash.Of(BaseBytes);
        OursHash = ContentHash.Of(OursBytes);
        TheirsHash = ContentHash.Of(TheirsBytes);
        MergedHash = ContentHash.Of(MergedBytes);
        Conflict = VerifyTestSupport.FieldConflict(
            VerifyTestSupport.TrackA,
            "volume",
            "Session:s/Track:t1",
            new AcousticScope([VerifyTestSupport.TrackA], 0.0, 2.0, RequiresAudibleCheck: true));
        Result = VerifyTestSupport.Result(Graph, [Conflict]);
        StateId = StateId.Compute(ProjectPath, BaseHash, OursHash, TheirsHash);
    }

    public static string ProjectPath => VerifyTestSupport.ProjectPath;

    public string RepoRoot { get; }

    public string StateDirectory { get; }

    public StemStore Store { get; }

    public ProjectGraph Graph { get; }

    public TimelineProjection Timeline { get; }

    public byte[] BaseBytes { get; } = "base-project"u8.ToArray();

    public byte[] OursBytes { get; } = "ours-project"u8.ToArray();

    public byte[] TheirsBytes { get; } = "theirs-project"u8.ToArray();

    public byte[] MergedBytes { get; } = "merged-project"u8.ToArray();

    public ContentHash BaseHash { get; }

    public ContentHash OursHash { get; }

    public ContentHash TheirsHash { get; }

    public ContentHash MergedHash { get; }

    public Conflict Conflict { get; }

    public MergeResult Result { get; }

    public StateId StateId { get; }

    public static DawmergeConfig Config(AudioConfig audio)
    {
        return DawmergeConfig.Default with { Audio = audio };
    }

    public static AudioConfig StemsConfig()
    {
        return new AudioConfig { Mode = AudioModes.Stems, ScopePaddingSeconds = 0.0 };
    }

    public static AudioConfig PreviewConfig()
    {
        return new AudioConfig
        {
            Mode = AudioModes.StemsAndPreview,
            ScopePaddingSeconds = 0.0,
            EnablePreviewInvariants = false,
        };
    }

    public StemEntry Stem(ContentHash revision, AudioBuffer buffer, string renderer = "bounce", EntityId? track = null)
    {
        return VerifyTestSupport.AddStem(
            Store,
            ProjectPath,
            revision,
            (track ?? VerifyTestSupport.TrackA).ToString(),
            buffer,
            renderer);
    }

    public StemEntry MergedStem(AudioBuffer buffer) => Stem(MergedHash, buffer, "merged-bounce");

    public MergeState State(params Conflict[] conflicts)
    {
        var records = new List<ConflictStateRecord>();
        foreach (var conflict in conflicts.Length == 0 ? [Conflict] : conflicts)
        {
            records.Add(new ConflictStateRecord(
                conflict.Id,
                conflict.Kind.ToString(),
                conflict.Entity,
                conflict.Field,
                conflict.Resolution?.OptionId,
                conflict.Resolution?.Action.ToString()));
        }

        return new MergeState
        {
            Id = StateId,
            ProjectPath = ProjectPath,
            FormatId = "ableton.als",
            ToolVersion = "0.1.0",
            CreatedAtUtc = VerifyTestSupport.RenderedAt,
            Sides = new SideFingerprints(BaseHash, OursHash, TheirsHash),
            Status = MergeStateStatus.Conflicted,
            Conflicts = records,
            FinalMergedHash = MergedHash,
        };
    }

    public VerifyRequest Request(
        DawmergeConfig? config = null,
        MergeResult? result = null,
        MergeState? state = null,
        bool saveState = true,
        bool writeReport = true,
        VerificationTimelines? timelines = null,
        bool includeStems = true)
    {
        return new VerifyRequest(
            StateId,
            state ?? State(),
            result ?? Result,
            BaseBytes,
            OursBytes,
            TheirsBytes,
            MergedBytes,
            ProjectPath,
            config ?? Config(StemsConfig()),
            Stems: includeStems ? Store.LoadManifest() : StemManifest.Empty,
            Timelines: timelines ?? new VerificationTimelines(Timeline, Timeline, Timeline, Timeline),
            SaveState: saveState,
            WriteReport: writeReport,
            NowUtc: VerifyTestSupport.RenderedAt);
    }

    public AcousticVerificationSummary Verify(VerifyRequest request)
    {
        var service = new VerificationService(
            RepoRoot,
            StateDirectory,
            toolVersion: "0.1.0",
            nowUtc: () => VerifyTestSupport.RenderedAt);
        return service.Verify(request, CancellationToken.None);
    }

    public void Dispose()
    {
        _directory.Dispose();
    }
}