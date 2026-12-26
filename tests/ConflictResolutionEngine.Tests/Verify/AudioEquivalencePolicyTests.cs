using ConflictResolutionEngine.Audio.Analysis;
using ConflictResolutionEngine.Core.Config;
using ConflictResolutionEngine.Core.Conflicts;
using ConflictResolutionEngine.Core.Merge;
using ConflictResolutionEngine.Core.Model;
using ConflictResolutionEngine.Engine;

namespace ConflictResolutionEngine.Tests.Verify;

public sealed class AudioEquivalencePolicyTests
{
    private static readonly AudioConfig OptIn = new() { AutoResolveAudioEquivalent = true };

    private static DeltaAnalysis Classified(DeltaClassification classification)
    {
        return new DeltaAnalysis { Classification = classification };
    }

    private static Conflict Conflict(
        ConflictKind kind = ConflictKind.FieldValue,
        string? field = "volume",
        EntityId? entity = null,
        AcousticScope? scope = null)
    {
        return MergeConflictFactory.CreateFieldConflict(
            entity ?? VerifyTestSupport.TrackA,
            "Session:s/Track:t1",
            field ?? "volume",
            new NumberFieldValue(0.5, ValueUnit.LinearGain, "0.5"),
            new NumberFieldValue(0.75, ValueUnit.LinearGain, "0.75"),
            new NumberFieldValue(0.25, ValueUnit.LinearGain, "0.25"),
            kind,
            scope);
    }

    private static AcousticEquivalenceEvidence Evidence(
        DeltaClassification? oursVsBase,
        DeltaClassification? theirsVsBase,
        DeltaClassification? oursVsTheirs = null,
        bool trusted = true,
        params string[] refs)
    {
        return new AcousticEquivalenceEvidence(
            oursVsBase is { } ours ? Classified(ours) : null,
            theirsVsBase is { } theirs ? Classified(theirs) : null,
            oursVsTheirs is { } cross ? Classified(cross) : null,
            trusted,
            refs.Length == 0 ? ["scope-1"] : refs);
    }

    [Fact]
    public void BothSidesInaudible_ResolvesOursWithEquivalentRule_AndKeepsEvidenceRefs()
    {
        var decision = AudioEquivalencePolicy.Decide(
            Conflict(),
            Evidence(DeltaClassification.InaudiblyDifferent, DeltaClassification.BitIdentical, trusted: true, refs: ["scope-a", "scope-b"]),
            OptIn);

        Assert.NotNull(decision);
        Assert.Equal(MergeConflictFactory.OptionOurs, decision!.OptionId);
        Assert.Equal(MergeConflictFactory.OptionOurs, decision.ChosenSource);
        Assert.Equal(AudioEquivalenceRules.Equivalent, decision.RuleId);
        Assert.Equal(["scope-a", "scope-b"], decision.EvidenceRefs);
    }

    [Fact]
    public void OneSideInaudible_TakesTheAudibleSide()
    {
        var theirsWins = AudioEquivalencePolicy.Decide(
            Conflict(),
            Evidence(DeltaClassification.InaudiblyDifferent, DeltaClassification.Audible),
            OptIn);
        var oursWins = AudioEquivalencePolicy.Decide(
            Conflict(),
            Evidence(DeltaClassification.Major, DeltaClassification.InaudiblyDifferent),
            OptIn);

        Assert.NotNull(theirsWins);
        Assert.Equal(MergeConflictFactory.OptionTheirs, theirsWins!.OptionId);
        Assert.Equal(AudioEquivalenceRules.InaudibleOtherSide, theirsWins.RuleId);
        Assert.NotNull(oursWins);
        Assert.Equal(MergeConflictFactory.OptionOurs, oursWins!.OptionId);
        Assert.Equal(AudioEquivalenceRules.InaudibleOtherSide, oursWins.RuleId);
    }

    [Fact]
    public void BitIdenticalOursVsTheirs_ResolvesOursWithIdenticalRenderRule()
    {
        var decision = AudioEquivalencePolicy.Decide(
            Conflict(),
            Evidence(DeltaClassification.Subtle, DeltaClassification.Subtle, DeltaClassification.BitIdentical),
            OptIn);

        Assert.NotNull(decision);
        Assert.Equal(MergeConflictFactory.OptionOurs, decision!.OptionId);
        Assert.Equal(AudioEquivalenceRules.IdenticalRender, decision.RuleId);
    }

    [Theory]
    [InlineData(DeltaClassification.Audible, DeltaClassification.Audible)]
    [InlineData(DeltaClassification.Subtle, DeltaClassification.Subtle)]
    [InlineData(DeltaClassification.Subtle, DeltaClassification.InaudiblyDifferent)]
    [InlineData(DeltaClassification.Incomparable, DeltaClassification.InaudiblyDifferent)]
    public void AmbiguousOrAudiblePairings_AreNeverAutoResolved(DeltaClassification ours, DeltaClassification theirs)
    {
        var decision = AudioEquivalencePolicy.Decide(Conflict(), Evidence(ours, theirs), OptIn);

        Assert.Null(decision);
    }

    [Fact]
    public void FlagOff_NeverResolves()
    {
        var decision = AudioEquivalencePolicy.Decide(
            Conflict(),
            Evidence(DeltaClassification.InaudiblyDifferent, DeltaClassification.InaudiblyDifferent),
            AudioConfig.Default);

        Assert.Null(decision);
    }

    [Fact]
    public void PreviewOnlyEvidence_IsNeverTrusted()
    {
        var untrusted = AudioEquivalencePolicy.Decide(
            Conflict(),
            Evidence(DeltaClassification.InaudiblyDifferent, DeltaClassification.InaudiblyDifferent, trusted: false),
            OptIn);

        Assert.Null(untrusted);
    }

    [Theory]
    [InlineData(ConflictKind.DeleteModify)]
    [InlineData(ConflictKind.AddAdd)]
    [InlineData(ConflictKind.Reorder)]
    [InlineData(ConflictKind.MoveMove)]
    [InlineData(ConflictKind.OpaqueChange)]
    [InlineData(ConflictKind.ReferenceIntegrity)]
    [InlineData(ConflictKind.ParentChange)]
    [InlineData(ConflictKind.UnsupportedEntity)]
    [InlineData(ConflictKind.AcousticVerification)]
    public void StructuralKinds_AreNeverAutoResolved_AndNeverAcousticSensitive(ConflictKind kind)
    {
        var conflict = Conflict(kind);

        Assert.False(AudioEquivalencePolicy.IsAcousticSensitive(conflict));
        Assert.Null(AudioEquivalencePolicy.Decide(
            conflict,
            Evidence(DeltaClassification.BitIdentical, DeltaClassification.BitIdentical, DeltaClassification.BitIdentical),
            OptIn));
    }

    [Theory]
    [InlineData(ConflictKind.PluginOpaqueState)]
    [InlineData(ConflictKind.PluginResidualState)]
    [InlineData(ConflictKind.PluginNonParametric)]
    public void PluginKinds_AreAcousticSensitive_AndResolveOnTrustedEvidence(ConflictKind kind)
    {
        var conflict = Conflict(kind, field: "state");

        Assert.True(AudioEquivalencePolicy.IsAcousticSensitive(conflict));
        var decision = AudioEquivalencePolicy.Decide(
            conflict,
            Evidence(DeltaClassification.InaudiblyDifferent, DeltaClassification.InaudiblyDifferent),
            OptIn);
        Assert.NotNull(decision);
        Assert.Equal(conflict.Id, decision!.ConflictId);
        Assert.Equal(conflict.Entity, decision.Entity);
        Assert.Equal("state", decision.Field);
    }

    [Fact]
    public void FieldValueOnNonAudibleField_IsOnlySensitiveWhenTheScopeRequiresAnAudibleCheck()
    {
        var cosmetic = Conflict(field: "name");
        var withScope = Conflict(
            field: "name",
            scope: new AcousticScope([VerifyTestSupport.TrackA], 0.0, 4.0, RequiresAudibleCheck: true));

        Assert.False(AudioEquivalencePolicy.IsAcousticSensitive(cosmetic));
        Assert.True(AudioEquivalencePolicy.IsAcousticSensitive(withScope));
        Assert.True(AudioEquivalencePolicy.IsAcousticSensitive(Conflict(field: "note.velocity")));
        Assert.True(AudioEquivalencePolicy.IsAcousticSensitive(Conflict(field: "mixer.gain")));
        Assert.True(AudioEquivalencePolicy.IsAcousticSensitive(Conflict(field: "state")));
    }
}