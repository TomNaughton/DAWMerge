using ConflictResolutionEngine.Core.Config;
using ConflictResolutionEngine.Core.Merge;
using ConflictResolutionEngine.Core.Model;

namespace ConflictResolutionEngine.Tests.Core;

public sealed class PolicyResolverTests
{
    [Fact]
    public void GlobCompiler_SupportsDoubleStarWildcardKindAndField()
    {
        Assert.True(PolicyGlob.TryCompile("**/[Track]/[Device]#plugin.state", out var glob, out var error));
        Assert.Null(error);
        Assert.NotNull(glob);
        Assert.True(glob!.Matches(["Session", "Track", "Device"], "plugin.state"));
        Assert.False(glob.Matches(["Session", "Track"], "plugin.state"));
        Assert.False(glob.Matches(["Session", "Track", "Device"], "name"));

        Assert.True(PolicyGlob.TryCompile("tracks/*/devices/*#volume", out var wildcard, out _));
        Assert.True(wildcard!.Matches(["tracks", "a", "devices", "b"], "volume"));

        Assert.False(PolicyGlob.TryCompile("", out _, out var emptyError));
        Assert.NotNull(emptyError);
        Assert.False(PolicyGlob.TryCompile("[Nope]", out _, out var kindError));
        Assert.NotNull(kindError);
        Assert.False(PolicyGlob.TryCompile("a/#", out _, out var fieldError));
        Assert.NotNull(fieldError);
    }

    [Fact]
    public void PolicySet_OrdersByPriorityThenSpecificityThenDeclarationOrder()
    {
        var set = PolicySet.FromConfig(
        [
            new MergePolicyRuleConfig("**#volume", MergeStrategy.PreferTheirs, 0),
            new MergePolicyRuleConfig("[Track]#volume", MergeStrategy.PreferLarger, 0),
            new MergePolicyRuleConfig("**#volume", MergeStrategy.Ignore, 5),
        ]);

        Assert.Equal(3, set.Rules.Count);
        Assert.Equal(5, set.Rules[0].Priority);
        Assert.Equal(MergeStrategy.Ignore, set.Rules[0].Strategy);
        Assert.Equal(MergeStrategy.PreferLarger, set.Rules[1].Strategy);
        Assert.Equal(MergeStrategy.PreferTheirs, set.Rules[2].Strategy);

        var descriptor = new FieldDescriptor("volume", ValueUnit.LinearGain);
        Assert.Equal(MergeStrategy.Ignore, PolicyResolver.Resolve(set, ["Session", "Track"], "volume", descriptor).Strategy);
    }

    [Fact]
    public void Defaults_CosmeticPrefersOurs_OtherwiseThreeWay()
    {
        var cosmetic = new FieldDescriptor("name", Sensitivity: FieldSensitivity.Cosmetic);
        var cosmeticResolution = PolicyResolver.Resolve(PolicySet.Empty, ["Session", "Track"], "name", cosmetic);
        Assert.Equal(MergeStrategy.PreferOurs, cosmeticResolution.Strategy);
        Assert.Equal(PolicyResolver.CosmeticRuleId, cosmeticResolution.RuleId);

        var parametric = PolicyResolver.Resolve(PolicySet.Empty, ["Session", "Track"], "volume", new FieldDescriptor("volume"));
        Assert.Equal(MergeStrategy.ThreeWay, parametric.Strategy);
        Assert.Null(parametric.RuleId);
    }

    [Fact]
    public void FromConfig_RejectsInvalidPattern()
    {
        var exception = Assert.Throws<ArgumentException>(() => PolicySet.FromConfig(
        [
            new MergePolicyRuleConfig("[UnknownKind]**", MergeStrategy.PreferOurs),
        ]));
        Assert.Contains("UnknownKind", exception.Message);
    }
}
