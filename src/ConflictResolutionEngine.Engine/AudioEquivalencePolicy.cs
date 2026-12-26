using ConflictResolutionEngine.Audio.Analysis;
using ConflictResolutionEngine.Core.Config;
using ConflictResolutionEngine.Core.Conflicts;
using ConflictResolutionEngine.Core.Merge;

namespace ConflictResolutionEngine.Engine;

/// <summary>The audio evidence the equivalence policy weighs for one conflict.</summary>
public sealed record AcousticEquivalenceEvidence(
    DeltaAnalysis? OursVsBase,
    DeltaAnalysis? TheirsVsBase,
    DeltaAnalysis? OursVsTheirs,
    bool SourcesTrusted,
    IReadOnlyList<string> EvidenceRefs);

/// <summary>Rule ids the audio-equivalence policy records on its auto-resolutions.</summary>
public static class AudioEquivalenceRules
{
    /// <summary>Both sides are inaudible against base: our side wins.</summary>
    public const string Equivalent = "audio.equivalent";

    /// <summary>Exactly one side is inaudible against base: the audible side wins.</summary>
    public const string InaudibleOtherSide = "audio.inaudible-other-side";

    /// <summary>Ours and theirs render bit-identically: our side wins.</summary>
    public const string IdenticalRender = "audio.identical-render";
}

/// <summary>
/// Pre-decision auto-resolutions backed by acoustic evidence. Nothing fires unless the explicit
/// <see cref="AudioConfig.AutoResolveAudioEquivalent"/> flag is on, every audio source is trusted
/// (a stem or a CLAP render, never a preview) and the conflict is acoustic-sensitive — structural
/// conflicts (<c>DeleteModify</c>, <c>AddAdd</c>, <c>Reorder</c>, <c>OpaqueChange</c>,
/// <c>ReferenceIntegrity</c>, <c>ParentChange</c>, …) are never auto-resolved from audio.
/// </summary>
public static class AudioEquivalencePolicy
{
    /// <summary>Classifications that count as "no audible change" against the reference.</summary>
    public static bool IsInaudible(DeltaClassification classification)
    {
        return classification is DeltaClassification.BitIdentical or DeltaClassification.InaudiblyDifferent;
    }

    /// <summary>True when the classification names a change a listener can hear.</summary>
    public static bool IsAudible(DeltaClassification classification)
    {
        return classification is DeltaClassification.Audible or DeltaClassification.Major;
    }

    /// <summary>
    /// True for conflicts whose resolution depends on audio: plugin-state conflicts and
    /// <see cref="ConflictKind.FieldValue"/> conflicts on audible fields. Every other kind is
    /// structural or opaque and is never auto-resolved from audio evidence.
    /// </summary>
    public static bool IsAcousticSensitive(Conflict conflict)
    {
        ArgumentNullException.ThrowIfNull(conflict);
        switch (conflict.Kind)
        {
            case ConflictKind.PluginOpaqueState:
            case ConflictKind.PluginResidualState:
            case ConflictKind.PluginNonParametric:
                return true;
            case ConflictKind.FieldValue:
                return MergeConflictFactory.IsAudibleField(conflict.Field)
                    || conflict.AcousticScope?.RequiresAudibleCheck == true;
            default:
                return false;
        }
    }

    /// <summary>
    /// Applies the policy to one conflict. Returns the pre-decision or <c>null</c>:
    /// (1) both sides inaudible against base → resolve <c>ours</c>, rule <c>audio.equivalent</c>;
    /// (2) exactly one side inaudible against base → take the audible side, rule
    /// <c>audio.inaudible-other-side</c>; (3) ours vs theirs bit-identical → resolve <c>ours</c>,
    /// rule <c>audio.identical-render</c>.
    /// </summary>
    public static AcousticAutoResolution? Decide(
        Conflict conflict,
        AcousticEquivalenceEvidence evidence,
        AudioConfig config)
    {
        ArgumentNullException.ThrowIfNull(conflict);
        ArgumentNullException.ThrowIfNull(evidence);
        ArgumentNullException.ThrowIfNull(config);
        if (!config.AutoResolveAudioEquivalent || !evidence.SourcesTrusted || !IsAcousticSensitive(conflict))
        {
            return null;
        }

        var ours = evidence.OursVsBase?.Classification;
        var theirs = evidence.TheirsVsBase?.Classification;
        if (ours is { } oursClassification && theirs is { } theirsClassification)
        {
            if (IsInaudible(oursClassification) && IsInaudible(theirsClassification))
            {
                return Resolution(
                    conflict,
                    MergeConflictFactory.OptionOurs,
                    AudioEquivalenceRules.Equivalent,
                    evidence,
                    $"Both sides are inaudible against base (ours {oursClassification}, theirs {theirsClassification}).");
            }

            if (IsInaudible(oursClassification) && IsAudible(theirsClassification))
            {
                return Resolution(
                    conflict,
                    MergeConflictFactory.OptionTheirs,
                    AudioEquivalenceRules.InaudibleOtherSide,
                    evidence,
                    $"Our side is inaudible against base ({oursClassification}) while theirs is audible ({theirsClassification}); their side wins.");
            }

            if (IsInaudible(theirsClassification) && IsAudible(oursClassification))
            {
                return Resolution(
                    conflict,
                    MergeConflictFactory.OptionOurs,
                    AudioEquivalenceRules.InaudibleOtherSide,
                    evidence,
                    $"Their side is inaudible against base ({theirsClassification}) while ours is audible ({oursClassification}); our side wins.");
            }
        }

        if (evidence.OursVsTheirs?.Classification == DeltaClassification.BitIdentical)
        {
            return Resolution(
                conflict,
                MergeConflictFactory.OptionOurs,
                AudioEquivalenceRules.IdenticalRender,
                evidence,
                "Ours and theirs render bit-identically.");
        }

        return null;
    }

    private static AcousticAutoResolution Resolution(
        Conflict conflict,
        string optionId,
        string ruleId,
        AcousticEquivalenceEvidence evidence,
        string detail)
    {
        return new AcousticAutoResolution(
            conflict.Id,
            optionId,
            ruleId,
            optionId,
            detail,
            evidence.EvidenceRefs,
            conflict.Entity,
            conflict.Field);
    }
}