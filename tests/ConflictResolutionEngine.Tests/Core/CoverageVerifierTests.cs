using ConflictResolutionEngine.Core.Merge;
using ConflictResolutionEngine.Core.Model;

namespace ConflictResolutionEngine.Tests.Core;

public sealed class CoverageVerifierTests
{
    private static readonly EntityId TrackId = new(EntityKind.Track, "track:1");

    [Fact]
    public void NoGap_WhenFieldsDifferFromBase()
    {
        var baseEntity = Entity(volume: 0.5, digest: "base");
        var ours = Entity(volume: 0.75, digest: "ours");
        var theirs = Entity(volume: 0.5, digest: "base");

        var result = CoverageVerifier.Check(baseEntity, ours, theirs);

        Assert.False(result.HasAnyGap);
        Assert.False(result.IsOpaque);
    }

    [Fact]
    public void GapDetectedPerSide_WhenFieldsEqualBaseButNativeDigestDiffers()
    {
        var baseEntity = Entity(volume: 0.5, digest: "base");
        var ours = Entity(volume: 0.5, digest: "ours-native");
        var theirs = Entity(volume: 0.5, digest: "theirs-native");

        var result = CoverageVerifier.Check(baseEntity, ours, theirs);

        Assert.True(result.HasGap(DonorSide.Ours));
        Assert.True(result.HasGap(DonorSide.Theirs));
        Assert.Equal(ContentHash.OfString("ours-native"), result.GapFor(DonorSide.Ours)!.SideDigest);
        Assert.Equal(ContentHash.OfString("theirs-native"), result.GapFor(DonorSide.Theirs)!.SideDigest);
        Assert.Equal(2, result.Gaps.Count);
    }

    [Fact]
    public void OpaqueEntity_UsesDigestRegardlessOfFields()
    {
        var baseEntity = Entity(volume: 0.5, digest: "base", opaque: true);
        var ours = Entity(volume: 0.9, digest: "ours", opaque: true);
        var theirs = Entity(volume: 0.5, digest: "base", opaque: true);

        var result = CoverageVerifier.Check(baseEntity, ours, theirs);

        Assert.True(result.IsOpaque);
        Assert.True(result.HasGap(DonorSide.Ours));
        Assert.False(result.HasGap(DonorSide.Theirs));
    }

    private static ProjectEntity Entity(double volume, string digest, bool opaque = false)
    {
        var fields = new Dictionary<string, FieldValue>(StringComparer.Ordinal)
        {
            ["volume"] = new NumberFieldValue(volume, ValueUnit.LinearGain, volume.ToString(System.Globalization.CultureInfo.InvariantCulture)),
        };
        return new ProjectEntity(
            TrackId,
            EntityKind.Track,
            null,
            "Track",
            [],
            fields,
            null,
            ContentHash.OfString(digest),
            opaque);
    }
}
