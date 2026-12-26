using ConflictResolutionEngine.Core.Abstractions;
using ConflictResolutionEngine.Core.Config;
using ConflictResolutionEngine.Core.Model;
using ConflictResolutionEngine.Core.State;
using ConflictResolutionEngine.Engine;
using ConflictResolutionEngine.Formats;
using ConflictResolutionEngine.Tests.Core;

namespace ConflictResolutionEngine.Tests.Merge;

public sealed class MergeSelfCheckTests
{
    [Fact]
    public void MatchingBytes_PassWithZeroMismatches()
    {
        var fixture = new AlsMergeFixture();
        var lifted = fixture.Lift(fixture.Base);

        var report = MergeSelfCheck.Verify(lifted, fixture.Base, fixture.Adapter, CancellationToken.None);

        Assert.True(report.IsOk);
        Assert.False(report.DecodeFailed);
        Assert.Empty(report.Mismatches);
    }

    [Fact]
    public void FieldMismatch_IsReportedWithEntityPathAndValues()
    {
        var fixture = new AlsMergeFixture();
        var lifted = fixture.Lift(fixture.Base);
        var track = lifted.Entity(fixture.TrackA);
        var fields = new Dictionary<string, FieldValue>(track.Fields, StringComparer.Ordinal)
        {
            ["name"] = new TextFieldValue("Expected"),
        };
        var expected = lifted.WithEntity(track with { Name = "Expected", Fields = fields });

        var report = MergeSelfCheck.Verify(expected, fixture.Base, fixture.Adapter, CancellationToken.None);

        Assert.False(report.IsOk);
        Assert.False(report.DecodeFailed);
        var mismatch = Assert.Single(report.Mismatches, item => item.Field == "name");
        Assert.Equal(fixture.TrackA, mismatch.Entity);
        Assert.Equal("\"Expected\"", mismatch.Expected);
        Assert.Equal("\"Drums\"", mismatch.Actual);
        Assert.Contains("expected \"Expected\", got \"Drums\"", mismatch.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void UndecodableBytes_FailWithDecodeFailed()
    {
        var fixture = new AlsMergeFixture();
        var lifted = fixture.Lift(fixture.Base);

        var report = MergeSelfCheck.Verify(lifted, [0x00, 0x01, 0x02, 0x03], fixture.Adapter, CancellationToken.None);

        Assert.False(report.IsOk);
        Assert.True(report.DecodeFailed);
        var mismatch = Assert.Single(report.Mismatches);
        Assert.Equal("decode/lift failed", mismatch.Actual);
        Assert.Contains("could not be decoded", mismatch.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Orchestrator_WhenPatchedBytesFailSelfCheck_KeepsOursAndReportsFailure()
    {
        var fixture = new AlsMergeFixture();
        var ours = fixture.EditTrackName(fixture.Base, fixture.TrackC, "Keys Ours");
        var theirs = fixture.EditTrackVolume(fixture.Base, fixture.TrackA, 0.25);
        var adapter = new NoOpPatchAdapter(fixture.Adapter);
        var orchestrator = new MergeOrchestrator(new AdapterRegistry([adapter]));
        var request = new MergeRunRequest(
            fixture.FileName,
            fixture.Base,
            ours,
            theirs,
            DawmergeConfig.Default,
            NowUtc: new DateTimeOffset(2025, 1, 2, 3, 4, 5, TimeSpan.Zero));

        var result = orchestrator.Run(request, CancellationToken.None);

        Assert.Equal(MergeExitKind.SelfCheckFailed, result.ExitKind);
        Assert.Equal("self-check-failed", result.ErrorCode);
        Assert.False(result.SelfCheckPassed);
        Assert.Equal(ours, result.MergedBytes);
        Assert.NotEmpty(result.Warnings);
        Assert.NotNull(result.Result);
        Assert.Equal(MergeStateStatus.Failed, result.State?.Status ?? MergeStateStatus.Failed);
    }

    private sealed class NoOpPatchAdapter : IProjectAdapter
    {
        private readonly IProjectAdapter _inner;

        public NoOpPatchAdapter(IProjectAdapter inner)
        {
            _inner = inner;
        }

        public string FormatId => _inner.FormatId;

        public string DisplayName => _inner.DisplayName;

        public IFormatCodec Codec => _inner.Codec;

        public ProjectGraph Lift(NativeDocument document, LiftOptions options, CancellationToken cancellationToken)
        {
            return _inner.Lift(document, options, cancellationToken);
        }

        public NativePatchResult Apply(NativeDocument ours, NativePatchContext context, CancellationToken cancellationToken)
        {
            _ = context;
            cancellationToken.ThrowIfCancellationRequested();
            return new NativePatchResult(ours, []);
        }

        public TimelineProjection? ProjectTimeline(ProjectGraph graph, CancellationToken cancellationToken)
        {
            return _inner.ProjectTimeline(graph, cancellationToken);
        }

        public IEntityIdAllocator CreateIdAllocator(ProjectGraph targetGraph)
        {
            return _inner.CreateIdAllocator(targetGraph);
        }
    }
}