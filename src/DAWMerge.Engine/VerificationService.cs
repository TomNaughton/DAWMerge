using DAWMerge.Audio.Analysis;
using DAWMerge.Audio.Render;
using DAWMerge.Audio.Report;
using DAWMerge.Audio.Stems;
using DAWMerge.Audio.Wav;
using DAWMerge.Core.Abstractions;
using DAWMerge.Core.Config;
using DAWMerge.Core.Conflicts;
using DAWMerge.Core.Merge;
using DAWMerge.Core.Model;
using DAWMerge.Core.State;
using DAWMerge.Formats;
using DAWMerge.Native.Text;
using DAWMerge.PluginState.Clap;

namespace DAWMerge.Engine;

/// <summary>Input of one verification run: the merge outcome, the four byte blobs and the config.</summary>
public sealed record VerifyRequest(
    StateId StateId,
    MergeState? State,
    MergeResult? Result,
    byte[] BaseBytes,
    byte[] OursBytes,
    byte[] TheirsBytes,
    byte[] MergedBytes,
    string ProjectPath,
    DawmergeConfig Config,
    StemManifest? Stems = null,
    VerificationTimelines? Timelines = null,
    bool SaveState = true,
    bool WriteReport = true,
    DateTimeOffset? NowUtc = null);

/// <summary>
/// The acoustic verification pillar. It builds verification scopes from the merge outcome, resolves
/// audio per side (stems first, then preview renders when the mode allows them, then opt-in CLAP
/// renders), runs the delta analyzer, checks the preview invariants, runs the post-bounce and
/// collateral checks, aggregates the verdict (<c>Verified</c>, <c>VerifiedWithWarnings</c>,
/// <c>Failed</c>, <c>PendingNoAudio</c>), writes snippets and the HTML report and stores the
/// summary on the merge state. As an <see cref="IVerificationHook"/> it also supplies the acoustic
/// pre-decisions (<see cref="AudioEquivalencePolicy"/>) to the merge orchestrator.
/// </summary>
public sealed class VerificationService : IVerificationHook
{
    public const string SourcePreview = "preview";
    public const string SourcePluginRender = "plugin-render";
    public const string SourceStemPrefix = "stem:";
    public const string DefaultRenderer = "unknown";
    public const string DefaultToolVersion = "0.1.0";

    /// <summary>Shortest stretch of a merged stem that is checked for collateral change.</summary>
    public const double MinCollateralSeconds = 0.05;

    private readonly AdapterRegistry _registry;
    private readonly IClapProbeClient? _probeClient;
    private readonly ClapPluginCatalog _pluginCatalog;
    private readonly string _toolVersion;
    private readonly Func<DateTimeOffset> _nowUtc;

    public VerificationService(
        string repositoryRoot,
        string stateDirectory,
        AdapterRegistry? registry = null,
        IClapProbeClient? probeClient = null,
        ClapPluginCatalog? pluginCatalog = null,
        string? toolVersion = null,
        Func<DateTimeOffset>? nowUtc = null)
    {
        if (string.IsNullOrWhiteSpace(repositoryRoot))
        {
            throw new ArgumentException("Repository root must not be empty.", nameof(repositoryRoot));
        }

        if (string.IsNullOrWhiteSpace(stateDirectory))
        {
            throw new ArgumentException("State directory must not be empty.", nameof(stateDirectory));
        }

        RepositoryRoot = Path.GetFullPath(repositoryRoot);
        StateDirectory = Path.GetFullPath(stateDirectory);
        Store = new StemStore(RepositoryRoot);
        StateStore = new MergeStateStore(StateDirectory);
        _registry = registry ?? AdapterRegistry.CreateDefault();
        _probeClient = probeClient;
        _pluginCatalog = pluginCatalog ?? ClapPluginCatalog.Default;
        _toolVersion = toolVersion ?? DefaultToolVersion;
        _nowUtc = nowUtc ?? (() => DateTimeOffset.UtcNow);
    }

    public string RepositoryRoot { get; }

    public string StateDirectory { get; }

    public StemStore Store { get; }

    public MergeStateStore StateStore { get; }

    /// <summary>
    /// Acoustic pre-decisions for the orchestrator: only conflicts whose base, ours and theirs
    /// audio all come from trusted sources (stems, or a CLAP render when the render probe is on —
    /// never a preview) and only when <see cref="AudioConfig.AutoResolveAudioEquivalent"/> is set.
    /// </summary>
    public IReadOnlyList<AcousticAutoResolution> DecideAcousticEquivalence(
        MergeRunRequest request,
        MergeResult mergeResult,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(mergeResult);
        if (!request.Config.Audio.AutoResolveAudioEquivalent)
        {
            return [];
        }

        cancellationToken.ThrowIfCancellationRequested();
        var context = BuildContext(request, mergeResult, manifest: null, cancellationToken);
        var build = VerificationScopeBuilder.Build(
            mergeResult,
            context.OursTimeline,
            context.OursTimeline,
            context.Manifest,
            request.Config.Audio,
            context.ProjectPath);
        if (build.Scopes.Count == 0)
        {
            return [];
        }

        var decisions = new List<AcousticAutoResolution>();
        var options = DeltaOptions(request.Config.Audio);
        foreach (var scope in build.Scopes)
        {
            if (scope.Kind != VerificationScopeKind.Conflict || scope.ConflictId is null)
            {
                continue;
            }

            var conflict = mergeResult.Conflicts
                .FirstOrDefault(candidate => string.Equals(candidate.Id, scope.ConflictId, StringComparison.Ordinal));
            if (conflict is null || conflict.IsResolved)
            {
                continue;
            }

            var scratch = new List<VerificationFinding>();
            var baseAudio = ResolveSideAudio(context, scope, conflict, AudioSide.Base, allowPreview: false, scratch, cancellationToken);
            var oursAudio = ResolveSideAudio(context, scope, conflict, AudioSide.Ours, allowPreview: false, scratch, cancellationToken);
            var theirsAudio = ResolveSideAudio(context, scope, conflict, AudioSide.Theirs, allowPreview: false, scratch, cancellationToken);
            var trusted = baseAudio is { Available: true, Trusted: true }
                && oursAudio is { Available: true, Trusted: true }
                && theirsAudio is { Available: true, Trusted: true };
            if (!trusted)
            {
                continue;
            }

            var evidence = new AcousticEquivalenceEvidence(
                Analyze(baseAudio.Buffer!, oursAudio.Buffer!, options),
                Analyze(baseAudio.Buffer!, theirsAudio.Buffer!, options),
                Analyze(oursAudio.Buffer!, theirsAudio.Buffer!, options),
                SourcesTrusted: true,
                [scope.ScopeId]);
            var decision = AudioEquivalencePolicy.Decide(conflict, evidence, request.Config.Audio);
            if (decision is not null)
            {
                decisions.Add(decision);
            }
        }

        return decisions;
    }

    /// <summary>Runs verification for an emitted merge and returns the summary (never <c>null</c>).</summary>
    public AcousticVerificationSummary? Verify(
        MergeRunRequest request,
        MergeResult mergeResult,
        byte[] mergedBytes,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(mergeResult);
        ArgumentNullException.ThrowIfNull(mergedBytes);
        var stateId = StateId.Compute(
            request.ProjectPath,
            ContentHash.Of(request.BaseBytes),
            ContentHash.Of(request.OursBytes),
            ContentHash.Of(request.TheirsBytes));
        return Verify(
            new VerifyRequest(
                stateId,
                State: null,
                mergeResult,
                request.BaseBytes,
                request.OursBytes,
                request.TheirsBytes,
                mergedBytes,
                request.ProjectPath,
                request.Config,
                Stems: null,
                SaveState: false,
                WriteReport: true,
                NowUtc: request.NowUtc),
            cancellationToken);
    }

    /// <summary>
    /// Runs the whole verification: scopes, audio sources, delta analyses, preview invariants,
    /// post-bounce and collateral checks, verdict, snippets, report and state persistence.
    /// </summary>
    public AcousticVerificationSummary Verify(VerifyRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(request.BaseBytes);
        ArgumentNullException.ThrowIfNull(request.OursBytes);
        ArgumentNullException.ThrowIfNull(request.TheirsBytes);
        ArgumentNullException.ThrowIfNull(request.MergedBytes);
        ArgumentNullException.ThrowIfNull(request.Config);
        ArgumentException.ThrowIfNullOrEmpty(request.ProjectPath);
        cancellationToken.ThrowIfCancellationRequested();

        var config = request.Config;
        var projectPath = NormalizeProjectPath(request.ProjectPath);
        var manifest = request.Stems ?? Store.LoadManifest();
        var mergedHash = ContentHash.Of(request.MergedBytes);
        var context = BuildContext(request, request.Result, manifest, cancellationToken);
        var build = VerificationScopeBuilder.Build(
            request.Result,
            context.OursTimeline,
            context.MergedTimeline,
            manifest,
            config.Audio,
            projectPath);
        var findings = new List<VerificationFinding>(build.Findings);
        var scopes = new List<ScopeVerificationResult>(build.Scopes.Count);
        foreach (var scope in build.Scopes)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var conflict = scope.ConflictId is null || request.Result is null
                ? null
                : request.Result.Conflicts.FirstOrDefault(
                    candidate => string.Equals(candidate.Id, scope.ConflictId, StringComparison.Ordinal));
            scopes.Add(VerifyScope(context, request, mergedHash, scope, conflict, findings, cancellationToken));
        }

        if (config.Audio.PreviewEnabled
            && config.Audio.EnablePreviewInvariants
            && request.Result is not null
            && context.OursTimeline is not null
            && context.MergedTimeline is not null)
        {
            findings.AddRange(PreviewInvariantChecker.Check(new PreviewInvariantRequest(
                request.Result,
                context.OursTimeline,
                context.MergedTimeline,
                context.TheirsTimeline,
                context.OursMedia,
                context.MergedMedia,
                config.Audio)));
        }

        CheckCollateral(context, manifest, mergedHash, scopes, findings, cancellationToken);
        var verdict = AggregateVerdict(scopes, findings);
        var notes = BuildNotes(verdict, findings, config);
        var summary = new AcousticVerificationSummary
        {
            Verdict = verdict,
            Scopes = scopes,
            Findings = findings,
            MaxDifferenceDb = MaxDifference(scopes),
            Notes = notes,
        };
        var verification = summary.ToSummary();
        var reportState = (request.State ?? BuildReportState(request, mergedHash)) with { Verification = verification };
        var stateId = request.StateId.Value is { Length: > 0 } value ? value : reportState.Id.Value;
        if (config.Audio.GenerateSnippets && stateId.Length > 0)
        {
            WriteSnippets(stateId, scopes, config.Audio);
        }

        summary = summary with { ReportPath = WriteReport(request, reportState, scopes, notes, config) };
        if (request.SaveState && request.State is not null)
        {
            StateStore.Save(request.State with { Verification = verification });
        }

        return summary;
    }

    private static readonly AudioSide[] RequiredSides = [AudioSide.Base, AudioSide.Ours, AudioSide.Theirs];

    private ScopeVerificationResult VerifyScope(
        VerificationContext context,
        VerifyRequest request,
        ContentHash mergedHash,
        VerificationScope scope,
        Conflict? conflict,
        List<VerificationFinding> findings,
        CancellationToken cancellationToken)
    {
        var config = request.Config;
        var options = DeltaOptions(config.Audio);
        var scopeCodes = new List<string>();
        var sides = new List<SideAudio>(4);
        foreach (var side in RequiredSides)
        {
            sides.Add(ResolveSideAudio(context, scope, conflict, side, config.Audio.PreviewEnabled, findings, cancellationToken));
        }

        var merged = ResolveMergedStem(context, scope, mergedHash, request.State?.FinalMergedHash);
        if (merged is null)
        {
            sides.Add(SideAudio.Missing(AudioSide.Merged));
            AddFinding(
                findings,
                scopeCodes,
                new VerificationFinding(
                    VerificationFindingCodes.MergedStemMissing,
                    $"No merged stem exists for scope '{scope.ScopeId}' ({scope.TrackLabel}); bounce the merged mix and add it with --revision merged.",
                    VerificationSeverity.Warning,
                    scope.ScopeId,
                    AudioSide.Merged.ToToken()));
        }
        else
        {
            sides.Add(merged);
        }

        var baseAudio = SideOf(sides, AudioSide.Base);
        var oursAudio = SideOf(sides, AudioSide.Ours);
        var theirsAudio = SideOf(sides, AudioSide.Theirs);
        var oursVsBase = AnalyzePair(baseAudio, oursAudio, options);
        var theirsVsBase = AnalyzePair(baseAudio, theirsAudio, options);
        var oursVsTheirs = AnalyzePair(oursAudio, theirsAudio, options);
        AddClassificationFindings(scope, oursVsBase, theirsVsBase, oursVsTheirs, findings, scopeCodes);

        DeltaAnalysis? mergedVsExpected = null;
        string? expectedSource = null;
        if (merged is { Available: true, Trusted: true })
        {
            expectedSource = ExpectedSide(scope, conflict, request.Result);
            var expectedAudio = expectedSource is null ? null : SideOf(sides, ParseSide(expectedSource));
            if (expectedAudio is { Available: true, Trusted: true })
            {
                mergedVsExpected = Analyze(expectedAudio.Buffer!, merged.Buffer!, options);
                RecordPostBounce(scope, expectedSource!, mergedVsExpected, findings, scopeCodes);
            }
            else
            {
                AddFinding(
                    findings,
                    scopeCodes,
                    new VerificationFinding(
                        VerificationFindingCodes.StemsMissing,
                        $"The chosen side '{expectedSource ?? "(none)"}' of scope '{scope.ScopeId}' has no stem to compare the merged stem against.",
                        VerificationSeverity.Warning,
                        scope.ScopeId,
                        AudioSide.Merged.ToToken()));
                expectedSource = null;
            }
        }

        var available = sides.Where(static side => side.Available).ToList();
        var primary = available.FirstOrDefault(static side => side.Trusted) ?? available.FirstOrDefault();
        var trusted = RequiredSides.All(side => SideOf(sides, side) is { Available: true, Trusted: true });
        return new ScopeVerificationResult
        {
            Scope = scope,
            Sides = sides,
            OursVsBase = oursVsBase,
            TheirsVsBase = theirsVsBase,
            OursVsTheirs = oursVsTheirs,
            MergedVsExpected = mergedVsExpected,
            ExpectedSource = expectedSource,
            Source = primary?.Source,
            Trusted = trusted,
            Classification = oursVsTheirs?.Classification
                ?? oursVsBase?.Classification
                ?? DeltaClassification.Incomparable,
            Findings = scopeCodes,
            Reasons = CollectReasons(oursVsBase, theirsVsBase, oursVsTheirs, mergedVsExpected),
        };
    }

    private static void RecordPostBounce(
        VerificationScope scope,
        string expectedSource,
        DeltaAnalysis mergedVsExpected,
        List<VerificationFinding> findings,
        List<string> scopeCodes)
    {
        if (mergedVsExpected.Classification is DeltaClassification.Audible or DeltaClassification.Major)
        {
            AddFinding(
                findings,
                scopeCodes,
                new VerificationFinding(
                    VerificationFindingCodes.MergedDiffersFromChosenSide,
                    $"Merged stem for scope '{scope.ScopeId}' differs from the chosen side '{expectedSource}' ({mergedVsExpected.Classification}).",
                    VerificationSeverity.Failure,
                    scope.ScopeId,
                    AudioSide.Merged.ToToken()));
        }
        else if (mergedVsExpected.Classification == DeltaClassification.Incomparable)
        {
            AddFinding(
                findings,
                scopeCodes,
                new VerificationFinding(
                    VerificationFindingCodes.MergedStemMissing,
                    $"Merged stem for scope '{scope.ScopeId}' could not be compared with the chosen side '{expectedSource}' (layout or length mismatch); post-bounce verification is inconclusive.",
                    VerificationSeverity.Warning,
                    scope.ScopeId,
                    AudioSide.Merged.ToToken()));
        }

        if (mergedVsExpected.Evidence.HasDropout)
        {
            AddFinding(
                findings,
                scopeCodes,
                new VerificationFinding(
                    VerificationFindingCodes.DropoutDetected,
                    $"Merged stem for scope '{scope.ScopeId}' drops signal the chosen side '{expectedSource}' has.",
                    VerificationSeverity.Failure,
                    scope.ScopeId,
                    AudioSide.Merged.ToToken()));
        }
    }

    private static void AddFinding(
        List<VerificationFinding> findings,
        List<string>? scopeCodes,
        VerificationFinding finding)
    {
        foreach (var existing in findings)
        {
            if (string.Equals(existing.Code, finding.Code, StringComparison.Ordinal)
                && string.Equals(existing.ScopeId, finding.ScopeId, StringComparison.Ordinal)
                && string.Equals(existing.Side, finding.Side, StringComparison.Ordinal))
            {
                return;
            }
        }

        findings.Add(finding);
        scopeCodes?.Add(finding.Code);
    }

    private static void AddClassificationFindings(
        VerificationScope scope,
        DeltaAnalysis? oursVsBase,
        DeltaAnalysis? theirsVsBase,
        DeltaAnalysis? oursVsTheirs,
        List<VerificationFinding> findings,
        List<string> scopeCodes)
    {
        var ours = oursVsBase?.Classification;
        var theirs = theirsVsBase?.Classification;
        if (ours is { } oursClassification && theirs is { } theirsClassification
            && oursClassification != DeltaClassification.Incomparable
            && theirsClassification != DeltaClassification.Incomparable)
        {
            if (AudioEquivalencePolicy.IsInaudible(oursClassification) && AudioEquivalencePolicy.IsInaudible(theirsClassification))
            {
                AddFinding(findings, scopeCodes, Finding(
                    VerificationFindingCodes.ConflictInaudible,
                    $"Both sides of scope '{scope.ScopeId}' are inaudible against base (ours {oursClassification}, theirs {theirsClassification}).",
                    VerificationSeverity.Warning,
                    scope.ScopeId));
            }
            else if (AudioEquivalencePolicy.IsAudible(oursClassification) && AudioEquivalencePolicy.IsAudible(theirsClassification))
            {
                AddFinding(findings, scopeCodes, Finding(
                    VerificationFindingCodes.ConflictAudible,
                    $"Both sides of scope '{scope.ScopeId}' are audible against base (ours {oursClassification}, theirs {theirsClassification}).",
                    VerificationSeverity.Info,
                    scope.ScopeId));
            }
            else if (AudioEquivalencePolicy.IsAudible(oursClassification) != AudioEquivalencePolicy.IsAudible(theirsClassification))
            {
                AddFinding(findings, scopeCodes, Finding(
                    VerificationFindingCodes.OneSidedAudible,
                    $"Only one side of scope '{scope.ScopeId}' is audible against base (ours {oursClassification}, theirs {theirsClassification}).",
                    VerificationSeverity.Info,
                    scope.ScopeId));
            }
        }

        if (IsPolarityInverted(oursVsBase) || IsPolarityInverted(theirsVsBase) || IsPolarityInverted(oursVsTheirs))
        {
            AddFinding(findings, scopeCodes, Finding(
                VerificationFindingCodes.PhaseInversion,
                $"Scope '{scope.ScopeId}' shows a polarity inversion between sides.",
                VerificationSeverity.Warning,
                scope.ScopeId));
        }

        if (oursVsBase?.Evidence.HasDropout == true)
        {
            AddFinding(findings, scopeCodes, Finding(
                VerificationFindingCodes.DropoutDetected,
                $"Our side of scope '{scope.ScopeId}' drops signal base has.",
                VerificationSeverity.Warning,
                scope.ScopeId,
                AudioSide.Ours.ToToken()));
        }

        if (theirsVsBase?.Evidence.HasDropout == true)
        {
            AddFinding(findings, scopeCodes, Finding(
                VerificationFindingCodes.DropoutDetected,
                $"Their side of scope '{scope.ScopeId}' drops signal base has.",
                VerificationSeverity.Warning,
                scope.ScopeId,
                AudioSide.Theirs.ToToken()));
        }

        if (oursVsTheirs?.Evidence.ClippingIntroduced == true
            || oursVsBase?.Evidence.ClippingIntroduced == true
            || theirsVsBase?.Evidence.ClippingIntroduced == true)
        {
            AddFinding(findings, scopeCodes, Finding(
                VerificationFindingCodes.ClippingIntroduced,
                $"Scope '{scope.ScopeId}' introduces clipping on one side.",
                VerificationSeverity.Warning,
                scope.ScopeId));
        }
    }

    private static VerificationFinding Finding(string code, string message, VerificationSeverity severity, string? scopeId, string? side = null)
    {
        return new VerificationFinding(code, message, severity, scopeId, side);
    }

    private static bool IsPolarityInverted(DeltaAnalysis? analysis)
    {
        return analysis is not null && analysis.Evidence.PolarityInverted;
    }

    /// <summary>
    /// Verdict aggregation: <c>Failed</c> on any failure finding, <c>PendingNoAudio</c> when no
    /// scope had any audio source, <c>VerifiedWithWarnings</c> while warnings exist or a conflict
    /// scope lacks trusted audio, and <c>Verified</c> only when every conflict scope had trusted
    /// audio with no failure and no warning.
    /// </summary>
    public static VerificationVerdict AggregateVerdict(
        IReadOnlyList<ScopeVerificationResult> scopes,
        IReadOnlyList<VerificationFinding> findings)
    {
        ArgumentNullException.ThrowIfNull(scopes);
        ArgumentNullException.ThrowIfNull(findings);
        if (findings.Any(static finding => finding.Severity == VerificationSeverity.Failure))
        {
            return VerificationVerdict.Failed;
        }

        var anyAudio = scopes.Any(static scope => scope.Sides.Any(static side => side.Available));
        if (!anyAudio)
        {
            return VerificationVerdict.PendingNoAudio;
        }

        if (findings.Any(static finding => finding.Severity == VerificationSeverity.Warning))
        {
            return VerificationVerdict.VerifiedWithWarnings;
        }

        var everyConflictTrusted = scopes
            .Where(static scope => scope.Scope.Kind != VerificationScopeKind.AutoResolved)
            .All(static scope => scope.Trusted);
        return everyConflictTrusted ? VerificationVerdict.Verified : VerificationVerdict.VerifiedWithWarnings;
    }

    private static double? MaxDifference(IReadOnlyList<ScopeVerificationResult> scopes)
    {
        double? max = null;
        foreach (var scope in scopes)
        {
            var residual = scope.OursVsTheirs?.NullTest.ResidualRmsDbfs;
            if (residual is { } value && double.IsFinite(value) && (max is null || value > max))
            {
                max = value;
            }
        }

        return max;
    }

    private static List<string> BuildNotes(
        VerificationVerdict verdict,
        IReadOnlyList<VerificationFinding> findings,
        DawmergeConfig config)
    {
        var notes = new List<string> { "audio mode: " + config.Audio.Mode };
        if (verdict == VerificationVerdict.PendingNoAudio)
        {
            notes.Add("No audio source (stem, preview render or CLAP render) was available for any scope.");
        }

        if (verdict == VerificationVerdict.VerifiedWithWarnings)
        {
            var codes = findings
                .Where(static finding => finding.Severity == VerificationSeverity.Warning)
                .Select(static finding => finding.Code)
                .Distinct(StringComparer.Ordinal);
            notes.Add("Warnings: " + string.Join(", ", codes) + ".");
        }

        return notes;
    }

    private static AcousticDeltaOptions DeltaOptions(AudioConfig audio)
    {
        return new AcousticDeltaOptions { Thresholds = DeltaThresholds.FromAudioConfig(audio) };
    }

    private static DeltaAnalysis Analyze(AudioBuffer reference, AudioBuffer candidate, AcousticDeltaOptions options)
    {
        return AcousticDeltaAnalyzer.Analyze(reference, candidate, options);
    }

    private static DeltaAnalysis? AnalyzePair(SideAudio? reference, SideAudio? candidate, AcousticDeltaOptions options)
    {
        if (reference is not { Available: true } || candidate is not { Available: true })
        {
            return null;
        }

        return Analyze(reference.Buffer!, candidate.Buffer!, options);
    }

    private static List<string> CollectReasons(params DeltaAnalysis?[] analyses)
    {
        var reasons = new List<string>();
        foreach (var analysis in analyses)
        {
            if (analysis is null)
            {
                continue;
            }

            foreach (var reason in analysis.Reasons)
            {
                if (!reasons.Contains(reason.Text, StringComparer.Ordinal))
                {
                    reasons.Add(reason.Text);
                }
            }
        }

        return reasons;
    }

    private static SideAudio? SideOf(IReadOnlyList<SideAudio> sides, AudioSide side)
    {
        foreach (var candidate in sides)
        {
            if (candidate.Side == side)
            {
                return candidate;
            }
        }

        return null;
    }

    private static AudioSide ParseSide(string token)
    {
        return AudioSides.TryParse(token, out var side)
            ? side
            : throw new ArgumentException($"Unknown audio side '{token}'.", nameof(token));
    }

    /// <summary>
    /// The side the merged render must match: the chosen option of a resolved conflict, the chosen
    /// source of an auto-resolution, or <c>ours</c> for an untouched or undecided region. A chosen
    /// merged blob or <c>both</c> has no single donor side and yields <c>null</c>.
    /// </summary>
    public static string? ExpectedSide(VerificationScope scope, Conflict? conflict, MergeResult? result)
    {
        ArgumentNullException.ThrowIfNull(scope);
        if (conflict is not null)
        {
            var option = conflict.Resolution?.OptionId;
            return option switch
            {
                MergeConflictFactory.OptionTheirs => AudioSide.Theirs.ToToken(),
                MergeConflictFactory.OptionBase => AudioSide.Base.ToToken(),
                MergeConflictFactory.OptionMergedBlob or MergeConflictFactory.OptionBoth => null,
                _ => AudioSide.Ours.ToToken(),
            };
        }

        if (scope.Kind == VerificationScopeKind.AutoResolved && result is not null)
        {
            foreach (var auto in result.AutoResolutions)
            {
                if (string.Equals(VerificationScopeBuilder.AutoResolutionScopeId(auto), scope.ScopeId, StringComparison.Ordinal))
                {
                    return string.Equals(auto.ChosenSource, "theirs", StringComparison.Ordinal)
                        ? AudioSide.Theirs.ToToken()
                        : AudioSide.Ours.ToToken();
                }
            }
        }

        return AudioSide.Ours.ToToken();
    }

    private string NormalizeProjectPath(string projectPath)
    {
        var normalized = StemLocator.Normalize(projectPath);
        if (!Path.IsPathRooted(normalized))
        {
            return normalized;
        }

        var relative = Path.GetRelativePath(RepositoryRoot, Path.GetFullPath(normalized));
        return relative.StartsWith("..", StringComparison.Ordinal) || Path.IsPathRooted(relative)
            ? normalized.Replace('\\', '/')
            : relative.Replace('\\', '/');
    }

    /// <summary>
    /// Resolves one side of one scope: a stem first (trusted), then a preview render when the audio
    /// mode allows previews and <paramref name="allowPreview"/> is set (never trusted), then an
    /// opt-in CLAP render (trusted, device-scoped). Nothing available yields a missing side — never
    /// a failure.
    /// </summary>
    private SideAudio ResolveSideAudio(
        VerificationContext context,
        VerificationScope scope,
        Conflict? conflict,
        AudioSide side,
        bool allowPreview,
        List<VerificationFinding> findings,
        CancellationToken cancellationToken)
    {
        var revision = side switch
        {
            AudioSide.Base => context.BaseHash,
            AudioSide.Ours => context.OursHash,
            AudioSide.Theirs => context.TheirsHash,
            _ => context.MergedHash ?? context.OursHash,
        };
        var stem = TryStemAudio(context, scope, side, revision, findings);
        if (stem is not null)
        {
            return stem;
        }

        if (allowPreview)
        {
            var timeline = context.TimelineOf(side);
            if (timeline is not null)
            {
                var preview = TryPreviewAudio(scope, side, timeline, context.MediaOf(side), context.Config.Audio, findings);
                if (preview is not null)
                {
                    return preview;
                }
            }
        }

        var rendered = TryPluginRenderAudio(context, scope, conflict, side, cancellationToken);
        if (rendered is not null)
        {
            return rendered;
        }

        return SideAudio.Missing(side);
    }

    /// <summary>The merged side only ever comes from a merged stem: revision = merged bytes hash or the state's final hash.</summary>
    private SideAudio? ResolveMergedStem(
        VerificationContext context,
        VerificationScope scope,
        ContentHash mergedHash,
        ContentHash? finalMergedHash)
    {
        var resolutions = new List<ContentHash> { mergedHash };
        if (finalMergedHash is { } final && final != mergedHash)
        {
            resolutions.Add(final);
        }

        foreach (var revision in resolutions)
        {
            var stem = TryStemAudio(context, scope, AudioSide.Merged, revision, findings: null);
            if (stem is not null)
            {
                return stem;
            }
        }

        return null;
    }

    private SideAudio? TryStemAudio(
        VerificationContext context,
        VerificationScope scope,
        AudioSide side,
        ContentHash revision,
        List<VerificationFinding>? findings)
    {
        var regions = new List<AudioBuffer>();
        string? renderer = null;
        var stale = false;
        foreach (var trackId in scope.TrackIds)
        {
            var trackKey = trackId.ToString();
            var entry = StemLocator.Find(context.Manifest, context.ProjectPath, revision, trackKey, StemScope.Track)
                ?? StemLocator.Find(context.Manifest, context.ProjectPath, revision, trackKey, StemScope.Region);
            if (entry is null)
            {
                if (StemLocator.FindAll(context.Manifest, context.ProjectPath, revision: null, trackKey: trackKey, scope: StemScope.Track).Count > 0)
                {
                    stale = true;
                }

                continue;
            }

            var region = ReadStemRegion(entry, scope);
            if (region is null)
            {
                stale = true;
                continue;
            }

            regions.Add(region);
            renderer ??= string.IsNullOrEmpty(entry.Renderer) ? DefaultRenderer : entry.Renderer;
        }

        if (regions.Count == 0 || regions.Count != scope.TrackIds.Count ||
            regions.Exists(region => region.Channels != regions[0].Channels ||
                region.SampleRate != regions[0].SampleRate || region.FrameCount != regions[0].FrameCount))
        {
            if (findings is not null && scope.TrackIds.Count > 0)
            {
                AddFinding(
                    findings,
                    null,
                    new VerificationFinding(
                        stale ? VerificationFindingCodes.StemsStale : VerificationFindingCodes.StemsMissing,
                        regions.Count != 0
                            ? $"Incomplete or incompatible {side.ToToken()} track stems for scope '{scope.ScopeId}'."
                            : stale
                            ? $"Stems for the {side.ToToken()} side of scope '{scope.ScopeId}' exist only for an older project revision."
                            : $"No stem exists for the {side.ToToken()} side of scope '{scope.ScopeId}'.",
                        VerificationSeverity.Warning,
                        scope.ScopeId,
                        side.ToToken()));
            }

            return null;
        }

        return new SideAudio(side, MixRegions(regions), Trusted: true, Source: SourceStemPrefix + renderer);
    }

    private AudioBuffer? ReadStemRegion(StemEntry entry, VerificationScope scope)
    {
        var bytes = Store.ReadBlob(entry);
        if (bytes is null)
        {
            return null;
        }

        try
        {
            using var stream = new MemoryStream(bytes, writable: false);
            var info = WavReader.ReadInfo(stream);
            var sampleRate = info.Format.SampleRate;
            var startFrame = (long)Math.Round((scope.StartSeconds - entry.StartSeconds) * sampleRate);
            var frames = (long)Math.Round((scope.EndSeconds - scope.StartSeconds) * sampleRate);
            if (frames <= 0)
            {
                frames = info.FrameCount;
            }

            if (startFrame < 0 || startFrame >= info.FrameCount)
            {
                return null;
            }

            stream.Position = 0;
            var region = WavReader.ReadRegion(stream, startFrame, frames);
            return region.FrameCount > 0 ? region : null;
        }
        catch (FormatException)
        {
            return null;
        }
    }

    private static AudioBuffer MixRegions(List<AudioBuffer> regions)
    {
        var first = regions[0];
        if (regions.Count == 1)
        {
            return first;
        }

        var frames = 0L;
        foreach (var region in regions)
        {
            if (region.SampleRate == first.SampleRate && region.Channels == first.Channels)
            {
                frames = Math.Max(frames, region.FrameCount);
            }
        }

        var samples = new float[frames * first.Channels];
        foreach (var region in regions)
        {
            if (region.SampleRate != first.SampleRate || region.Channels != first.Channels)
            {
                continue;
            }

            var count = region.FrameCount * first.Channels;
            for (long index = 0; index < count; index++)
            {
                samples[index] += region.Interleaved[index];
            }
        }

        return new AudioBuffer(first.SampleRate, first.Channels, samples, frames);
    }

    private static SideAudio? TryPreviewAudio(
        VerificationScope scope,
        AudioSide side,
        TimelineProjection timeline,
        IMediaResolver media,
        AudioConfig config,
        List<VerificationFinding> findings)
    {
        if (timeline.PreviewUnsupportedReason is { } unsupportedReason)
        {
            AddFinding(
                findings,
                null,
                new VerificationFinding(
                    VerificationFindingCodes.PreviewUnsupported,
                    $"Preview audio is unavailable for the {side.ToToken()} side of scope '{scope.ScopeId}': {unsupportedReason}.",
                    VerificationSeverity.Warning,
                    scope.ScopeId,
                    side.ToToken()));
            return null;
        }

        var result = PreviewRenderer.Render(
            timeline,
            media,
            new RenderOptions { SampleRate = config.SampleRate },
            CancellationToken.None);
        if (result.UnsupportedReason is { } reason)
        {
            AddFinding(
                findings,
                null,
                new VerificationFinding(
                    VerificationFindingCodes.PreviewUnsupported,
                    $"Preview audio is unavailable for the {side.ToToken()} side of scope '{scope.ScopeId}': {reason}.",
                    VerificationSeverity.Warning,
                    scope.ScopeId,
                    side.ToToken()));
            return null;
        }

        var buffer = SliceSeconds(result.Buffer, scope.StartSeconds, scope.EndSeconds);
        return buffer is null
            ? null
            : new SideAudio(side, buffer, Trusted: false, Source: SourcePreview);
    }

    private static AudioBuffer? SliceSeconds(AudioBuffer buffer, double startSeconds, double endSeconds)
    {
        var rate = buffer.SampleRate;
        var start = (long)Math.Round(Math.Max(0.0, startSeconds) * rate);
        var end = (long)Math.Round(Math.Max(startSeconds, endSeconds) * rate);
        start = Math.Clamp(start, 0, buffer.FrameCount);
        end = Math.Clamp(end, start, buffer.FrameCount);
        return end > start ? buffer.Slice(start, end - start) : null;
    }

    /// <summary>
    /// Opt-in CLAP render of one side's plugin state (device-scoped, trusted). Only plugin-state
    /// conflicts of allowlisted CLAP plugins with a resolvable binary and a state blob render; any
    /// other layout returns <c>null</c> so the caller falls back to stems, preview or pending.
    /// </summary>
    private SideAudio? TryPluginRenderAudio(
        VerificationContext context,
        VerificationScope scope,
        Conflict? conflict,
        AudioSide side,
        CancellationToken cancellationToken)
    {
        _ = scope;
        if (_probeClient is null || !context.Config.Audio.PluginRender || conflict is null || !IsPluginConflict(conflict))
        {
            return null;
        }

        var graph = context.GraphOf(side);
        if (graph is null)
        {
            return null;
        }

        var device = FindDevice(graph, conflict.Entity);
        if (device is null)
        {
            return null;
        }

        var identity = IdentityOf(device);
        if (identity is null || identity.Format != PluginFormat.Clap)
        {
            return null;
        }

        var blob = ReadPluginBlob(device, conflict.Field);
        if (blob is null)
        {
            return null;
        }

        var probeRequest = new PluginStateMergeRequest(
            device.Id,
            graph.DisplayPath(device.Id),
            identity,
            BaseBlob: null,
            OursBlob: null,
            TheirsBlob: null,
            NativeEncoding: "binary",
            ProbeAllowed: true,
            AllowResynthesis: false);
        var target = ClapProbePolicy.ResolveTarget(probeRequest, context.Config.PluginProbe, _pluginCatalog);
        if (target is null)
        {
            return null;
        }

        var seconds = context.Config.Audio.PluginRenderSeconds > 0
            ? context.Config.Audio.PluginRenderSeconds
            : TestStimulus.DefaultSeconds;
        var probe = new PluginRenderProbe(_probeClient);
        var render = probe.TryRenderBuffer(
            target,
            blob,
            TestStimulus.Effect,
            seconds,
            context.Config.Audio.SampleRate,
            cancellationToken);
        return render.Rendered
            ? new SideAudio(side, render.Buffer, Trusted: true, Source: SourcePluginRender)
            : null;
    }

    private static bool IsPluginConflict(Conflict conflict)
    {
        return conflict.Kind is ConflictKind.PluginOpaqueState or ConflictKind.PluginResidualState or ConflictKind.PluginNonParametric
            || conflict.PluginState is not null
            || (conflict.Field is not null && conflict.Field.Contains("state", StringComparison.OrdinalIgnoreCase));
    }

    private static ProjectEntity? FindDevice(ProjectGraph graph, EntityId entity)
    {
        var current = entity;
        for (var guard = 0; guard < 64 && !current.IsNone; guard++)
        {
            if (!graph.TryGetEntity(current, out var found) || found is null)
            {
                return null;
            }

            if (found.Kind == EntityKind.Device)
            {
                return found;
            }

            if (found.Parent is not { } parent || parent.IsNone)
            {
                return null;
            }

            current = parent;
        }

        return null;
    }

    private static PluginIdentity? IdentityOf(ProjectEntity device)
    {
        var formatText = ReadTextField(device, "plugin.format");
        if (string.IsNullOrEmpty(formatText))
        {
            return null;
        }

        var format = formatText.ToLowerInvariant() switch
        {
            "clap" => PluginFormat.Clap,
            "vst3" => PluginFormat.Vst3,
            "vst" or "vst2" => PluginFormat.Vst2,
            "au" or "aufx" => PluginFormat.Au,
            _ => PluginFormat.Unknown,
        };
        if (format == PluginFormat.Unknown)
        {
            return null;
        }

        return new PluginIdentity(format, ReadTextField(device, "plugin.id") ?? string.Empty, device.Name);
    }

    private static string? ReadTextField(ProjectEntity entity, string field)
    {
        return entity.Fields.TryGetValue(field, out var value) && value is TextFieldValue text ? text.Value : null;
    }

    private static byte[]? ReadPluginBlob(ProjectEntity device, string? field)
    {
        if (field is not null
            && device.Fields.TryGetValue(field, out var named)
            && named is BlobFieldValue namedBlob)
        {
            return FieldMerger.TryDecodeBlob(namedBlob);
        }

        foreach (var pair in device.Fields.OrderBy(static entry => entry.Key, StringComparer.Ordinal))
        {
            if (pair.Value is BlobFieldValue blob)
            {
                return FieldMerger.TryDecodeBlob(blob);
            }
        }

        return null;
    }

    /// <summary>
    /// Post-bounce collateral check: outside every scope window the merged stem of each track must
    /// match the ours stem within the inaudible band, otherwise the merge changed something no
    /// scope verified → <c>collateral-change</c> (failure).
    /// </summary>
    private void CheckCollateral(
        VerificationContext context,
        StemManifest manifest,
        ContentHash mergedHash,
        IReadOnlyList<ScopeVerificationResult> scopes,
        List<VerificationFinding> findings,
        CancellationToken cancellationToken)
    {
        var mergedRevisions = new List<ContentHash> { mergedHash };
        if (context.FinalMergedHash is { } final && final != mergedHash)
        {
            mergedRevisions.Add(final);
        }

        var trackIds = new List<EntityId>();
        foreach (var timeline in new[] { context.OursTimeline, context.MergedTimeline })
        {
            if (timeline is null)
            {
                continue;
            }

            foreach (var track in timeline.Tracks)
            {
                if (!trackIds.Contains(track.Id))
                {
                    trackIds.Add(track.Id);
                }
            }
        }

        var windows = new Dictionary<EntityId, List<(double Start, double End)>>();
        foreach (var scope in scopes)
        {
            foreach (var trackId in scope.Scope.TrackIds)
            {
                if (!windows.TryGetValue(trackId, out var list))
                {
                    list = [];
                    windows.Add(trackId, list);
                }

                list.Add((scope.Scope.StartSeconds, scope.Scope.EndSeconds));
            }
        }

        var options = DeltaOptions(context.Config.Audio);
        foreach (var trackId in trackIds)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var trackKey = trackId.ToString();
            var oursStem = StemLocator.Find(manifest, context.ProjectPath, context.OursHash, trackKey, StemScope.Track);
            if (oursStem is null)
            {
                continue;
            }

            StemEntry? mergedStem = null;
            foreach (var revision in mergedRevisions)
            {
                mergedStem = StemLocator.Find(manifest, context.ProjectPath, revision, trackKey, StemScope.Track);
                if (mergedStem is not null)
                {
                    break;
                }
            }

            if (mergedStem is null)
            {
                continue;
            }

            var oursBuffer = ReadFullStem(oursStem);
            var mergedBuffer = ReadFullStem(mergedStem);
            if (oursBuffer is null
                || mergedBuffer is null
                || oursBuffer.SampleRate != mergedBuffer.SampleRate
                || oursBuffer.Channels != mergedBuffer.Channels)
            {
                continue;
            }

            var duration = Math.Min(oursBuffer.DurationSeconds, mergedBuffer.DurationSeconds);
            var covered = windows.TryGetValue(trackId, out var trackWindows) ? trackWindows : [];
            foreach (var (start, end) in Uncovered(covered, duration))
            {
                if (end - start < MinCollateralSeconds)
                {
                    continue;
                }

                var oursSlice = SliceSeconds(oursBuffer, start, end);
                var mergedSlice = SliceSeconds(mergedBuffer, start, end);
                if (oursSlice is null || mergedSlice is null)
                {
                    continue;
                }

                var analysis = Analyze(oursSlice, mergedSlice, options);
                if (analysis.Classification is DeltaClassification.Audible or DeltaClassification.Major)
                {
                    AddFinding(
                        findings,
                        null,
                        new VerificationFinding(
                            VerificationFindingCodes.CollateralChange,
                            $"Merged stem for track '{trackKey}' differs from ours outside every verified scope window at "
                            + $"[{start:0.00}, {end:0.00}] s ({analysis.Classification}).",
                            VerificationSeverity.Failure,
                            ScopeId: null,
                            Side: trackKey));
                }
            }
        }
    }

    private AudioBuffer? ReadFullStem(StemEntry entry)
    {
        var bytes = Store.ReadBlob(entry);
        if (bytes is null)
        {
            return null;
        }

        try
        {
            using var stream = new MemoryStream(bytes, writable: false);
            return WavReader.ReadAll(stream);
        }
        catch (FormatException)
        {
            return null;
        }
    }

    /// <summary>The intervals of <c>[0, duration]</c> that no scope window covers.</summary>
    public static IReadOnlyList<(double Start, double End)> Uncovered(
        IReadOnlyList<(double Start, double End)> windows,
        double duration)
    {
        var gaps = new List<(double Start, double End)>();
        if (duration <= 0.0)
        {
            return gaps;
        }

        var clamped = windows
            .Select(window => (Start: Math.Max(0.0, window.Start), End: Math.Min(duration, window.End)))
            .Where(static window => window.End > window.Start)
            .OrderBy(static window => window.Start)
            .ThenBy(static window => window.End)
            .ToList();
        var cursor = 0.0;
        foreach (var window in clamped)
        {
            if (window.Start > cursor)
            {
                gaps.Add((cursor, window.Start));
            }

            cursor = Math.Max(cursor, window.End);
        }

        if (cursor < duration)
        {
            gaps.Add((cursor, duration));
        }

        return gaps;
    }

    private void WriteSnippets(string stateId, IReadOnlyList<ScopeVerificationResult> scopes, AudioConfig config)
    {
        var directory = Path.Combine(StateDirectory, stateId, "snippets");
        var written = 0;
        foreach (var scope in scopes)
        {
            if (written >= config.MaxSnippets)
            {
                break;
            }

            var sides = new Dictionary<SnippetSide, AudioBuffer>();
            foreach (var side in scope.Sides)
            {
                if (side is { Available: true } && side.Side != AudioSide.Merged)
                {
                    sides[SnippetSideFor(side.Side)] = side.Buffer!;
                }
            }

            if (scope.Side(AudioSide.Merged) is { Available: true } merged)
            {
                sides[SnippetSide.Merged] = merged.Buffer!;
            }

            if (sides.Count == 0)
            {
                continue;
            }

            // Stems and previews have already been sliced to this scope. Its first frame is local time zero.
            var built = SnippetBuilder.Build(
                new SnippetScope(scope.Scope.ScopeId, 0, scope.Scope.EndSeconds - scope.Scope.StartSeconds),
                sides,
                new SnippetBuildOptions
                {
                    Directory = directory,
                    StateId = stateId,
                    PadSeconds = 0.0,
                    MaxSnippets = Math.Max(0, config.MaxSnippets - written),
                    Dither = true,
                    IncludeDelta = true,
                });
            written += built.Snippets.Count;
            if (SnippetWritten is not null)
            {
                foreach (var snippet in built.Snippets)
                {
                    SnippetWritten(snippet);
                }
            }
        }
    }

    public Action<SnippetFile>? SnippetWritten { get; init; }

    private static SnippetSide SnippetSideFor(AudioSide side)
    {
        return side switch
        {
            AudioSide.Base => SnippetSide.Base,
            AudioSide.Ours => SnippetSide.Ours,
            AudioSide.Theirs => SnippetSide.Theirs,
            _ => SnippetSide.Merged,
        };
    }

    private string? WriteReport(
        VerifyRequest request,
        MergeState reportState,
        IReadOnlyList<ScopeVerificationResult> scopes,
        IReadOnlyList<string> notes,
        DawmergeConfig config)
    {
        if (!request.WriteReport)
        {
            return null;
        }

        var service = new ReportService(RepositoryRoot, StateDirectory, config.Report, config.Audio, _toolVersion, _nowUtc);
        var reportScopes = scopes.Select(ToReportScope).ToList();
        return service.WriteReport(reportState, reportScopes, notes);
    }

    /// <summary>Projects one scope result onto the report model (metrics, classification, findings).</summary>
    public static AcousticScopeResult ToReportScope(ScopeVerificationResult scope)
    {
        ArgumentNullException.ThrowIfNull(scope);
        var sides = new List<AcousticSideMetrics>(scope.Sides.Count);
        foreach (var side in scope.Sides)
        {
            var analysis = AnalysisFor(scope, side.Side);
            double? loudness = side.Buffer is null ? null : LoudnessMeter.Measure(side.Buffer).IntegratedLufs;
            sides.Add(new AcousticSideMetrics
            {
                Side = side.Side.ToToken(),
                Source = side.Source,
                Available = side.Available,
                ResidualRmsDbfs = analysis is null || !double.IsFinite(analysis.NullTest.ResidualRmsDbfs)
                    ? null
                    : analysis.NullTest.ResidualRmsDbfs,
                LoudnessLufs = loudness is { } lufs && double.IsFinite(lufs) ? lufs : null,
                TruePeakDbtp = side.Buffer is null ? null : TruePeakMeter.Measure(side.Buffer).TruePeakDbtp,
                Classification = analysis?.Classification,
            });
        }

        return new AcousticScopeResult
        {
            ScopeId = scope.Scope.ScopeId,
            ConflictId = scope.Scope.ConflictId,
            Track = scope.Scope.TrackLabel,
            Window = new AcousticWindow(scope.Scope.StartSeconds, scope.Scope.EndSeconds),
            Sides = sides,
            Classification = scope.Classification,
            Reasons = scope.Reasons,
            Findings = scope.Findings,
            Spectrum = scope.OursVsTheirs?.Spectrum,
        };
    }

    private static DeltaAnalysis? AnalysisFor(ScopeVerificationResult scope, AudioSide side)
    {
        return side switch
        {
            AudioSide.Ours => scope.OursVsBase,
            AudioSide.Theirs => scope.TheirsVsBase,
            AudioSide.Merged => scope.MergedVsExpected,
            _ => null,
        };
    }

    private MergeState BuildReportState(VerifyRequest request, ContentHash mergedHash)
    {
        var result = request.Result;
        var conflicts = new List<ConflictStateRecord>();
        var autos = new List<AutoResolutionRecord>();
        var stats = new MergeStateStats();
        if (result is not null)
        {
            foreach (var conflict in result.Conflicts)
            {
                conflicts.Add(new ConflictStateRecord(
                    conflict.Id,
                    conflict.Kind.ToString(),
                    conflict.Entity,
                    conflict.Field,
                    conflict.Resolution?.OptionId,
                    conflict.Resolution?.Action.ToString()));
            }

            foreach (var auto in result.AutoResolutions)
            {
                autos.Add(new AutoResolutionRecord(auto.RuleId, auto.Entity, auto.Field, auto.ChosenSource, auto.Detail)
                {
                    Origin = auto.Origin,
                    EvidenceRefs = auto.EvidenceRefs,
                });
            }

            stats = new MergeStateStats(
                result.Stats.AddedEntities,
                result.Stats.RemovedEntities,
                result.Stats.ModifiedEntities,
                result.Stats.MovedEntities,
                result.Stats.FieldsMerged,
                result.Stats.ConflictCount,
                result.Stats.AutoResolutionCount);
        }

        var stateId = request.StateId.Value is { Length: > 0 }
            ? request.StateId
            : StateId.Compute(
                request.ProjectPath,
                ContentHash.Of(request.BaseBytes),
                ContentHash.Of(request.OursBytes),
                ContentHash.Of(request.TheirsBytes));
        return new MergeState
        {
            Id = stateId,
            ProjectPath = request.ProjectPath,
            FormatId = result?.Ours.FormatId ?? string.Empty,
            ToolVersion = _toolVersion,
            CreatedAtUtc = request.NowUtc ?? _nowUtc(),
            Sides = new SideFingerprints(
                ContentHash.Of(request.BaseBytes),
                ContentHash.Of(request.OursBytes),
                ContentHash.Of(request.TheirsBytes)),
            Status = result?.Status ?? MergeStateStatus.Clean,
            Conflicts = conflicts,
            AutoResolutions = autos,
            Stats = stats,
            FinalMergedHash = mergedHash,
        };
    }

    private VerificationContext BuildContext(
        VerifyRequest request,
        MergeResult? result,
        StemManifest manifest,
        CancellationToken cancellationToken)
    {
        return CreateContext(
            request.ProjectPath,
            request.BaseBytes,
            request.OursBytes,
            request.TheirsBytes,
            request.MergedBytes,
            result,
            request.Config,
            manifest,
            request.State?.FinalMergedHash,
            request.Timelines,
            cancellationToken);
    }

    private VerificationContext BuildContext(
        MergeRunRequest request,
        MergeResult result,
        StemManifest? manifest,
        CancellationToken cancellationToken)
    {
        return CreateContext(
            request.ProjectPath,
            request.BaseBytes,
            request.OursBytes,
            request.TheirsBytes,
            mergedBytes: null,
            result,
            request.Config,
            manifest ?? Store.LoadManifest(),
            finalMergedHash: null,
            timelines: null,
            cancellationToken);
    }

    private VerificationContext CreateContext(
        string projectPath,
        byte[] baseBytes,
        byte[] oursBytes,
        byte[] theirsBytes,
        byte[]? mergedBytes,
        MergeResult? result,
        DawmergeConfig config,
        StemManifest manifest,
        ContentHash? finalMergedHash,
        VerificationTimelines? timelines,
        CancellationToken cancellationToken)
    {
        var normalized = NormalizeProjectPath(projectPath);
        var fileName = Path.GetFileName(normalized);
        var adapter = _registry.Resolve(oursBytes, fileName);
        var baseGraph = result?.Base ?? Lift(adapter, baseBytes, fileName, cancellationToken);
        var oursGraph = result?.Ours ?? Lift(adapter, oursBytes, fileName, cancellationToken);
        var theirsGraph = result?.Theirs ?? Lift(adapter, theirsBytes, fileName, cancellationToken);
        var mergedGraph = result?.Merged
            ?? (mergedBytes is null ? null : Lift(adapter, mergedBytes, fileName, cancellationToken));
        return new VerificationContext(
            normalized,
            baseBytes,
            oursBytes,
            theirsBytes,
            mergedBytes,
            baseGraph,
            oursGraph,
            theirsGraph,
            mergedGraph,
            timelines?.Base ?? Timeline(adapter, baseGraph, cancellationToken),
            timelines?.Ours ?? Timeline(adapter, oursGraph, cancellationToken),
            timelines?.Theirs ?? Timeline(adapter, theirsGraph, cancellationToken),
            timelines?.Merged ?? Timeline(adapter, mergedGraph, cancellationToken),
            BuildMediaResolver(baseBytes, fileName),
            BuildMediaResolver(oursBytes, fileName),
            BuildMediaResolver(theirsBytes, fileName),
            BuildMediaResolver(mergedBytes ?? oursBytes, fileName),
            ContentHash.Of(baseBytes),
            ContentHash.Of(oursBytes),
            ContentHash.Of(theirsBytes),
            mergedBytes is null ? null : ContentHash.Of(mergedBytes),
            finalMergedHash,
            manifest,
            config);
    }

    private static ProjectGraph? Lift(IProjectAdapter? adapter, byte[] bytes, string fileName, CancellationToken cancellationToken)
    {
        if (adapter is null)
        {
            return null;
        }

        try
        {
            return adapter.Lift(adapter.Codec.Decode(bytes, fileName), LiftOptions.Default, cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return null;
        }
    }

    private static TimelineProjection? Timeline(IProjectAdapter? adapter, ProjectGraph? graph, CancellationToken cancellationToken)
    {
        if (adapter is null || graph is null)
        {
            return null;
        }

        try
        {
            return adapter.ProjectTimeline(graph, cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return null;
        }
    }

    private CompositeMediaResolver BuildMediaResolver(byte[] sideBytes, string fileName)
    {
        var resolvers = new List<IMediaResolver>();
        var adapter = _registry.Resolve(sideBytes, fileName);
        if (adapter is not null)
        {
            try
            {
                if (adapter.Codec.Decode(sideBytes, fileName) is ZipProjectDocument zip)
                {
                    resolvers.Add(new ZipMediaResolver(zip));
                }
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                // Media inside an unreadable archive falls back to files next to the project.
            }
        }

        resolvers.Add(new FileMediaResolver(RepositoryRoot, RepositoryRoot));
        return new CompositeMediaResolver(resolvers);
    }

    private sealed record VerificationContext(
        string ProjectPath,
        byte[] BaseBytes,
        byte[] OursBytes,
        byte[] TheirsBytes,
        byte[]? MergedBytes,
        ProjectGraph? BaseGraph,
        ProjectGraph? OursGraph,
        ProjectGraph? TheirsGraph,
        ProjectGraph? MergedGraph,
        TimelineProjection? BaseTimeline,
        TimelineProjection? OursTimeline,
        TimelineProjection? TheirsTimeline,
        TimelineProjection? MergedTimeline,
        IMediaResolver BaseMedia,
        IMediaResolver OursMedia,
        IMediaResolver TheirsMedia,
        IMediaResolver MergedMedia,
        ContentHash BaseHash,
        ContentHash OursHash,
        ContentHash TheirsHash,
        ContentHash? MergedHash,
        ContentHash? FinalMergedHash,
        StemManifest Manifest,
        DawmergeConfig Config)
    {
        public ProjectGraph? GraphOf(AudioSide side)
        {
            return side switch
            {
                AudioSide.Base => BaseGraph,
                AudioSide.Ours => OursGraph,
                AudioSide.Theirs => TheirsGraph,
                _ => MergedGraph,
            };
        }

        public TimelineProjection? TimelineOf(AudioSide side)
        {
            return side switch
            {
                AudioSide.Base => BaseTimeline,
                AudioSide.Ours => OursTimeline,
                AudioSide.Theirs => TheirsTimeline,
                _ => MergedTimeline,
            };
        }

        public IMediaResolver MediaOf(AudioSide side)
        {
            return side switch
            {
                AudioSide.Base => BaseMedia,
                AudioSide.Ours => OursMedia,
                AudioSide.Theirs => TheirsMedia,
                _ => MergedMedia,
            };
        }
    }

    /// <summary>Tries each media resolver in order and returns the first non-<c>null</c> answer.</summary>
    private sealed class CompositeMediaResolver : IMediaResolver
    {
        private readonly IReadOnlyList<IMediaResolver> _resolvers;

        public CompositeMediaResolver(IReadOnlyList<IMediaResolver> resolvers)
        {
            _resolvers = resolvers;
        }

        public ResolvedMedia? Resolve(string source)
        {
            foreach (var resolver in _resolvers)
            {
                var resolved = resolver.Resolve(source);
                if (resolved is not null)
                {
                    return resolved;
                }
            }

            return null;
        }
    }
}
