using ConflictResolutionEngine.Audio.Stems;
using ConflictResolutionEngine.Core.Config;
using ConflictResolutionEngine.Core.Conflicts;
using ConflictResolutionEngine.Core.Model;
using ConflictResolutionEngine.Engine;
using ConflictResolutionEngine.Tests.Core;

namespace ConflictResolutionEngine.Tests.Verify;

public sealed class VerificationScopeBuilderTests
{
    private static readonly AudioConfig Config = new()
    {
        ScopePaddingSeconds = 1.0,
        MaxScopes = 32,
    };

    [Fact]
    public void Build_ConflictWithAcousticScope_CreatesPaddedWindowScope()
    {
        var graph = VerifyTestSupport.Graph();
        var scope = new AcousticScope([VerifyTestSupport.TrackA], 4.0, 8.0, RequiresAudibleCheck: true);
        var conflict = VerifyTestSupport.FieldConflict(
            VerifyTestSupport.TrackA,
            "volume",
            "Session:s/Track:t1",
            scope);
        var result = VerifyTestSupport.Result(graph, [conflict]);
        var timeline = VerifyTestSupport.Timeline(16.0);

        var built = VerificationScopeBuilder.Build(result, timeline, timeline, StemManifest.Empty, Config, VerifyTestSupport.ProjectPath);

        var only = Assert.Single(built.Scopes);
        Assert.Equal(conflict.Id, only.ScopeId);
        Assert.Equal(conflict.Id, only.ConflictId);
        Assert.Equal(VerificationScopeKind.Conflict, only.Kind);
        Assert.Equal([VerifyTestSupport.TrackA], only.TrackIds);
        Assert.Equal("Drums", only.TrackLabel);
        Assert.Equal(3.0, only.StartSeconds, 9);
        Assert.Equal(9.0, only.EndSeconds, 9);
        Assert.Empty(built.Findings);
    }

    [Fact]
    public void Build_CosmeticConflict_SkipsTheScope()
    {
        var graph = VerifyTestSupport.Graph();
        var conflict = VerifyTestSupport.FieldConflict(
            VerifyTestSupport.TrackA,
            "color",
            "Session:s/Track:t1",
            new AcousticScope([VerifyTestSupport.TrackA], 0.0, 16.0, RequiresAudibleCheck: false));
        var result = VerifyTestSupport.Result(graph, [conflict]);
        var timeline = VerifyTestSupport.Timeline(16.0);

        var built = VerificationScopeBuilder.Build(result, timeline, timeline, StemManifest.Empty, Config, VerifyTestSupport.ProjectPath);

        Assert.Empty(built.Scopes);
    }

    [Fact]
    public void Build_AutoResolutionOnAudibleField_CreatesAutoResolvedScope_AndNonAudibleIsSkipped()
    {
        var graph = VerifyTestSupport.Graph(withClip: true);
        var result = VerifyTestSupport.Result(
            graph,
            autoResolutions:
            [
                new AutoResolution("policy.prefer-ours", VerifyTestSupport.TrackA, "volume", "ours"),
                new AutoResolution("policy.cosmetic", VerifyTestSupport.TrackA, "color", "ours"),
            ]);
        var timeline = VerifyTestSupport.Timeline(16.0);

        var built = VerificationScopeBuilder.Build(result, timeline, timeline, StemManifest.Empty, Config, VerifyTestSupport.ProjectPath);

        var only = Assert.Single(built.Scopes);
        Assert.Equal(VerificationScopeKind.AutoResolved, only.Kind);
        Assert.Null(only.ConflictId);
        Assert.StartsWith(VerificationScopeBuilder.AutoResolutionScopePrefix, only.ScopeId, StringComparison.Ordinal);
        Assert.Equal([VerifyTestSupport.TrackA], only.TrackIds);
    }

    [Fact]
    public void Build_ConflictWithoutTrack_BecomesSessionScopeOverEveryTimelineTrack()
    {
        var graph = VerifyTestSupport.Graph();
        var conflict = VerifyTestSupport.FieldConflict(
            VerifyTestSupport.SessionId,
            "tempo",
            "Session:s",
            new AcousticScope([], 0.0, 0.0, RequiresAudibleCheck: true));
        var result = VerifyTestSupport.Result(graph, [conflict]);
        var timeline = VerifyTestSupport.Timeline(12.0);

        var built = VerificationScopeBuilder.Build(result, timeline, timeline, StemManifest.Empty, Config, VerifyTestSupport.ProjectPath);

        var only = Assert.Single(built.Scopes);
        Assert.Equal(VerificationScopeKind.Session, only.Kind);
        Assert.Equal([VerifyTestSupport.TrackA, VerifyTestSupport.TrackB], only.TrackIds);
        Assert.Equal(0.0, only.StartSeconds, 9);
        Assert.Equal(12.0, only.EndSeconds, 9);
        Assert.Equal("Drums, Bass", only.TrackLabel);
    }

    [Fact]
    public void Build_MissingTimeline_YieldsScopeUnresolvedAndNoScopes()
    {
        var graph = VerifyTestSupport.Graph();
        var conflict = VerifyTestSupport.FieldConflict(VerifyTestSupport.TrackA, "volume", "Session:s/Track:t1");
        var result = VerifyTestSupport.Result(graph, [conflict]);

        var built = VerificationScopeBuilder.Build(
            result,
            oursTimeline: null,
            mergedTimeline: null,
            StemManifest.Empty,
            Config,
            VerifyTestSupport.ProjectPath);

        Assert.Empty(built.Scopes);
        var finding = Assert.Single(built.Findings);
        Assert.Equal(VerificationFindingCodes.ScopeUnresolved, finding.Code);
    }

    [Fact]
    public void Build_ScopeCap_SkipsExtrasWithScopeLimitFinding()
    {
        var graph = VerifyTestSupport.Graph();
        var conflicts = new List<Conflict>();
        for (var index = 0; index < 3; index++)
        {
            conflicts.Add(VerifyTestSupport.FieldConflict(
                VerifyTestSupport.TrackA,
                "volume" + index,
                "Session:s/Track:t1",
                new AcousticScope([VerifyTestSupport.TrackA], 0.0, 4.0, RequiresAudibleCheck: true)));
        }

        var result = VerifyTestSupport.Result(graph, conflicts);
        var timeline = VerifyTestSupport.Timeline(16.0);
        var config = Config with { MaxScopes = 2 };

        var built = VerificationScopeBuilder.Build(result, timeline, timeline, StemManifest.Empty, config, VerifyTestSupport.ProjectPath);

        Assert.Equal(2, built.Scopes.Count);
        var finding = Assert.Single(built.Findings);
        Assert.Equal(VerificationFindingCodes.ScopeLimit, finding.Code);
        Assert.Contains("1 additional scope", finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Build_RegionStem_NamesTheWindowWhenTheConflictHasNoClipWindow()
    {
        using var directory = new TestDirectory();
        var store = new StemStore(directory.Root);
        VerifyTestSupport.AddStem(
            store,
            VerifyTestSupport.ProjectPath,
            ContentHash.OfString("rev"),
            VerifyTestSupport.TrackA.ToString(),
            VerifyTestSupport.Sine(-12.0, 3.0),
            scope: StemScope.Region,
            startSeconds: 2.0);
        var manifest = store.LoadManifest();
        var graph = VerifyTestSupport.Graph();
        var conflict = VerifyTestSupport.FieldConflict(
            VerifyTestSupport.TrackA,
            "volume",
            "Session:s/Track:t1",
            new AcousticScope([VerifyTestSupport.TrackA], 0.0, 0.0, RequiresAudibleCheck: true));
        var result = VerifyTestSupport.Result(graph, [conflict]);
        var timeline = VerifyTestSupport.Timeline(16.0);

        var built = VerificationScopeBuilder.Build(result, timeline, timeline, manifest, Config, VerifyTestSupport.ProjectPath);

        var only = Assert.Single(built.Scopes);
        Assert.Equal(1.0, only.StartSeconds, 9);
        Assert.Equal(6.0, only.EndSeconds, 9);
    }
}