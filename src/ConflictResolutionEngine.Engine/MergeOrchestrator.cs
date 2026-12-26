using ConflictResolutionEngine.Core.Abstractions;
using ConflictResolutionEngine.Core.Conflicts;
using ConflictResolutionEngine.Core.Merge;
using ConflictResolutionEngine.Core.Model;
using ConflictResolutionEngine.Core.State;
using ConflictResolutionEngine.Formats;

namespace ConflictResolutionEngine.Engine;

/// <summary>
/// The single merge code path used by the CLI, the Git merge driver, <c>dawmerge p4 resolve</c>
/// and <c>dawmerge resolve --apply</c>: fast paths, decode+lift, three-way merge, native patching,
/// encode, self-check, optional verification and merge-state persistence.
/// </summary>
public sealed class MergeOrchestrator
{
    private readonly AdapterRegistry _registry;
    private readonly IPluginStateMergeHook? _pluginHook;
    private readonly IVerificationHook? _verificationHook;
    private readonly string _toolVersion;

    public MergeOrchestrator(
        AdapterRegistry? registry = null,
        IPluginStateMergeHook? pluginHook = null,
        IVerificationHook? verificationHook = null,
        string? toolVersion = null)
    {
        _registry = registry ?? AdapterRegistry.CreateDefault();
        _pluginHook = pluginHook ?? PluginStateMergeService.Default;
        _verificationHook = verificationHook;
        _toolVersion = toolVersion ?? "0.1.0";
    }

    public static MergeOrchestrator CreateDefault(
        IPluginStateMergeHook? pluginHook = null,
        IVerificationHook? verificationHook = null)
    {
        return new MergeOrchestrator(null, pluginHook, verificationHook);
    }

    public MergeRunResult Run(MergeRunRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(request.BaseBytes);
        ArgumentNullException.ThrowIfNull(request.OursBytes);
        ArgumentNullException.ThrowIfNull(request.TheirsBytes);
        ArgumentNullException.ThrowIfNull(request.Config);
        cancellationToken.ThrowIfCancellationRequested();

        var fileName = Path.GetFileName(request.ProjectPath);
        var baseHash = ContentHash.Of(request.BaseBytes);
        var oursHash = ContentHash.Of(request.OursBytes);
        var theirsHash = ContentHash.Of(request.TheirsBytes);

        var decision = FastPathDecider.Decide(request.BaseBytes, request.OursBytes, request.TheirsBytes);
        if (decision != FastPathDecision.None)
        {
            var merged = decision == FastPathDecision.TakeTheirs ? request.TheirsBytes : request.OursBytes;
            var formatId = ResolveFormatIdByExtension(fileName);
            var cleanState = BuildState(
                request,
                formatId,
                baseHash,
                oursHash,
                theirsHash,
                ContentHash.Of(merged),
                MergeStateStatus.Clean,
                [],
                [],
                null,
                null,
                [],
                null);
            return new MergeRunResult(merged, null, cleanState, [], SelfCheckPassed: true, MergeExitKind.Clean);
        }

        var adapter = _registry.Resolve(request.OursBytes, fileName);
        if (adapter is null)
        {
            const string code = "unsupported-format";
            var message = $"No adapter can handle '{fileName}'.";
            var failedState = BuildState(
                request,
                string.Empty,
                baseHash,
                oursHash,
                theirsHash,
                oursHash,
                MergeStateStatus.Failed,
                [],
                [],
                null,
                null,
                [],
                (code, message));
            return new MergeRunResult(
                request.OursBytes,
                null,
                failedState,
                [],
                SelfCheckPassed: false,
                MergeExitKind.Unsupported,
                code,
                message);
        }

        return RunAdapter(request, adapter, fileName, baseHash, oursHash, theirsHash, cancellationToken);
    }

    private MergeRunResult RunAdapter(
        MergeRunRequest request,
        IProjectAdapter adapter,
        string fileName,
        ContentHash baseHash,
        ContentHash oursHash,
        ContentHash theirsHash,
        CancellationToken cancellationToken)
    {
        NativeDocument? baseDoc = null;
        NativeDocument? theirsDoc = null;
        ProjectGraph? baseGraph = null;
        ProjectGraph? theirsGraph = null;
        NativeDocument oursDoc;
        ProjectGraph oursGraph;
        try
        {
            oursDoc = adapter.Codec.Decode(request.OursBytes, fileName);
            oursGraph = adapter.Lift(oursDoc, LiftOptions.Default, cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return Corrupt(request, adapter.FormatId, "ours", exception, baseHash, oursHash, theirsHash);
        }

        Exception? baseError = null;
        Exception? theirsError = null;
        var baseTask = Task.Run(
            () =>
            {
                try
                {
                    baseDoc = adapter.Codec.Decode(request.BaseBytes, fileName);
                    baseGraph = adapter.Lift(baseDoc, LiftOptions.Default, cancellationToken);
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    baseError = exception;
                }
            },
            cancellationToken);
        var theirsTask = Task.Run(
            () =>
            {
                try
                {
                    theirsDoc = adapter.Codec.Decode(request.TheirsBytes, fileName);
                    theirsGraph = adapter.Lift(theirsDoc, LiftOptions.Default, cancellationToken);
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    theirsError = exception;
                }
            },
            cancellationToken);
        Task.WaitAll([baseTask, theirsTask], cancellationToken);
        if (baseError is not null)
        {
            return Corrupt(request, adapter.FormatId, "base", baseError, baseHash, oursHash, theirsHash);
        }

        if (theirsError is not null)
        {
            return Corrupt(request, adapter.FormatId, "theirs", theirsError, baseHash, oursHash, theirsHash);
        }

        var options = new MergeOptions
        {
            Policies = PolicySet.FromConfig(request.Config.MergePolicy.Rules),
            PluginStateHook = _pluginHook,
            IdAllocator = adapter.CreateIdAllocator(oursGraph),
            AllowSequenceMerge = request.Config.MergePolicy.AllowSequenceMerge,
            Decisions = request.Decisions ?? [],
            ProbeAllowed = request.AllowPluginProbe,
            AllowResynthesis = request.Config.PluginProbe.AllowResynthesis,
        };
        var mergeResult = ThreeWayMergeEngine.Merge(baseGraph!, oursGraph, theirsGraph!, options);
        if (request.RunVerification && _verificationHook is not null)
        {
            mergeResult = ApplyAcousticPreDecisions(
                request,
                adapter,
                baseGraph!,
                oursGraph,
                theirsGraph!,
                mergeResult,
                options,
                cancellationToken);
        }

        var context = new NativePatchContext(
            baseGraph!,
            oursGraph,
            theirsGraph!,
            mergeResult.Merged,
            mergeResult.Operations,
            BuildIdRemap(mergeResult.Operations, mergeResult.Merged),
            PatchOptions.Default,
            baseDoc,
            theirsDoc);
        var patchResult = adapter.Apply(oursDoc, context, cancellationToken);

        return CompleteRun(request, adapter, oursDoc, patchResult, mergeResult, baseHash, oursHash, theirsHash, cancellationToken);
    }

    private MergeRunResult CompleteRun(
        MergeRunRequest request,
        IProjectAdapter adapter,
        NativeDocument oursDoc,
        NativePatchResult patchResult,
        MergeResult mergeResult,
        ContentHash baseHash,
        ContentHash oursHash,
        ContentHash theirsHash,
        CancellationToken cancellationToken)
    {
        var warnings = new List<string>();
        var blocking = new List<Conflict>();
        foreach (var issue in patchResult.Issues)
        {
            if (!issue.IsError)
            {
                warnings.Add($"{issue.Code}: {issue.Message}");
                continue;
            }

            var entity = issue.Entity ?? mergeResult.Merged.RootId;
            var key = mergeResult.Merged.TryGetEntity(entity, out _)
                ? mergeResult.Merged.PathOf(entity).KeyString()
                : entity.ToString();
            blocking.Add(MergeConflictFactory.CreateEntityConflict(
                entity,
                key,
                ConflictKind.UnsupportedEntity,
                $"{issue.Code}: {issue.Message}",
                fieldName: issue.Code));
        }

        if (blocking.Count > 0)
        {
            mergeResult = AppendConflicts(mergeResult, blocking);
        }

        var mergedBytes = ReferenceEquals(patchResult.Document, oursDoc)
            ? request.OursBytes
            : adapter.Codec.Encode(patchResult.Document);

        var selfCheckPassed = false;
        if (blocking.Count == 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var report = MergeSelfCheck.Verify(mergeResult.Merged, mergedBytes, adapter, cancellationToken);
            if (!report.IsOk)
            {
                return SelfCheckFailed(request, adapter.FormatId, report, mergeResult, baseHash, oursHash, theirsHash);
            }

            selfCheckPassed = true;
        }

        VerificationSummary? verification = null;
        var finalMergedBytes = mergedBytes;
        if (request.RunVerification && _verificationHook is not null && blocking.Count == 0)
        {
            var acoustic = _verificationHook.Verify(request, mergeResult, mergedBytes, cancellationToken);
            if (acoustic is not null)
            {
                verification = acoustic.ToSummary();
                if (acoustic.Verdict == VerificationVerdict.Failed)
                {
                    var applied = ApplyVerificationFailure(
                        request,
                        mergeResult,
                        mergedBytes,
                        acoustic,
                        verification,
                        warnings);
                    mergeResult = applied.Result;
                    finalMergedBytes = applied.MergedBytes;
                    verification = applied.Summary;
                }
            }
        }

        var exitKind = mergeResult.Status == MergeStateStatus.Conflicted
            ? MergeExitKind.Conflicted
            : MergeExitKind.Clean;
        var finalState = BuildState(
            request,
            adapter.FormatId,
            baseHash,
            oursHash,
            theirsHash,
            ContentHash.Of(finalMergedBytes),
            mergeResult.Status,
            mergeResult.Conflicts,
            mergeResult.AutoResolutions,
            mergeResult.Stats,
            verification,
            warnings,
            null);
        return new MergeRunResult(finalMergedBytes, mergeResult, finalState, warnings, selfCheckPassed, exitKind);
    }

    private const string AcousticActor = "audio-equivalence";

    /// <summary>
    /// Applies acoustic equivalence pre-decisions before the merge is patched and emitted: the
    /// decisions re-run through the merge engine, then become
    /// <see cref="AutoResolutionOrigin.AcousticEquivalence"/> auto-resolutions carrying the scope
    /// ids as evidence, so the conflicts leave the emitted state.
    /// </summary>
    private MergeResult ApplyAcousticPreDecisions(
        MergeRunRequest request,
        IProjectAdapter adapter,
        ProjectGraph baseGraph,
        ProjectGraph oursGraph,
        ProjectGraph theirsGraph,
        MergeResult mergeResult,
        MergeOptions options,
        CancellationToken cancellationToken)
    {
        if (mergeResult.Conflicts.Count == 0 || _verificationHook is null)
        {
            return mergeResult;
        }

        var decisions = _verificationHook.DecideAcousticEquivalence(request, mergeResult, cancellationToken);
        if (decisions is null || decisions.Count == 0)
        {
            return mergeResult;
        }

        var acknowledged = new HashSet<string>(StringComparer.Ordinal);
        foreach (var decision in decisions)
        {
            if (mergeResult.Conflicts.Any(conflict => string.Equals(conflict.Id, decision.ConflictId, StringComparison.Ordinal)))
            {
                acknowledged.Add(decision.ConflictId);
            }
        }

        if (acknowledged.Count == 0)
        {
            return mergeResult;
        }

        var timestamp = request.NowUtc ?? DateTimeOffset.UtcNow;
        var combined = new List<DecisionRecord>(options.Decisions);
        foreach (var decision in decisions)
        {
            if (acknowledged.Contains(decision.ConflictId))
            {
                combined.Add(new DecisionRecord(
                    decision.ConflictId,
                    decision.OptionId,
                    AcousticActor,
                    timestamp,
                    DecisionSource.Auto));
            }
        }

        var rerun = ThreeWayMergeEngine.Merge(
            baseGraph,
            oursGraph,
            theirsGraph,
            options with
            {
                Decisions = combined,
                IdAllocator = adapter.CreateIdAllocator(oursGraph),
            });
        return ConvertAcousticResolutions(rerun, decisions);
    }

    private static MergeResult ConvertAcousticResolutions(MergeResult rerun, IReadOnlyList<AcousticAutoResolution> decisions)
    {
        var byConflict = new Dictionary<string, AcousticAutoResolution>(StringComparer.Ordinal);
        foreach (var decision in decisions)
        {
            byConflict[decision.ConflictId] = decision;
        }

        var conflicts = new List<Conflict>(rerun.Conflicts.Count);
        var autos = new List<AutoResolution>(rerun.AutoResolutions.Count + decisions.Count);
        autos.AddRange(rerun.AutoResolutions);
        foreach (var conflict in rerun.Conflicts)
        {
            if (!byConflict.TryGetValue(conflict.Id, out var decision) || !conflict.IsResolved)
            {
                conflicts.Add(conflict);
                continue;
            }

            autos.Add(new AutoResolution(
                decision.RuleId,
                conflict.Entity,
                conflict.Field,
                decision.ChosenSource,
                decision.Detail)
            {
                Origin = AutoResolutionOrigin.AcousticEquivalence,
                EvidenceRefs = decision.EvidenceRefs,
            });
        }

        var conflictsByKind = new Dictionary<ConflictKind, int>();
        foreach (var conflict in conflicts)
        {
            conflictsByKind.TryGetValue(conflict.Kind, out var count);
            conflictsByKind[conflict.Kind] = count + 1;
        }

        var autoByRule = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var auto in autos)
        {
            autoByRule.TryGetValue(auto.RuleId, out var count);
            autoByRule[auto.RuleId] = count + 1;
        }

        var stats = rerun.Stats with
        {
            ConflictCount = conflicts.Count,
            AutoResolutionCount = autos.Count,
            ConflictsByKind = conflictsByKind,
            AutoResolutionsByRule = autoByRule,
        };
        var status = conflicts.Any(static conflict => !conflict.IsResolved)
            ? MergeStateStatus.Conflicted
            : conflicts.Count > 0 || autos.Count > 0
                ? MergeStateStatus.AutoResolved
                : MergeStateStatus.Clean;
        return rerun with
        {
            Conflicts = conflicts,
            AutoResolutions = autos,
            Stats = stats,
            Status = status,
        };
    }

    /// <summary>
    /// Turns a failed verification into a blocking <see cref="ConflictKind.AcousticVerification"/>
    /// conflict (options <c>accept-merged</c>, <c>ours</c>, <c>theirs</c>) unless a decision for it
    /// exists: <c>accept-merged</c> keeps the merged bytes and downgrades the summary to
    /// <c>VerifiedWithWarnings</c>, <c>ours</c>/<c>theirs</c> emit that side wholesale.
    /// </summary>
    private static (MergeResult Result, byte[] MergedBytes, VerificationSummary Summary) ApplyVerificationFailure(
        MergeRunRequest request,
        MergeResult mergeResult,
        byte[] mergedBytes,
        AcousticVerificationSummary acoustic,
        VerificationSummary summary,
        List<string> warnings)
    {
        var conflict = BuildAcousticConflict(mergeResult, acoustic);
        var decision = FindDecision(request.Decisions, conflict.Id);
        var option = decision is null ? null : conflict.FindOption(decision.OptionId);
        if (decision is null || option is null)
        {
            warnings.Add("verification failed: " + (summary.Notes ?? summary.Verdict.ToString()));
            return (AppendConflicts(mergeResult, [conflict]), mergedBytes, summary);
        }

        var resolved = conflict.Resolve(new ConflictResolution(option.Id, option.Action, decision.Actor, decision.TimestampUtc));
        if (option.Action == ResolutionAction.AcceptMerged)
        {
            warnings.Add("verification failed but was accepted: " + option.Id);
            var notes = (summary.Notes is { Length: > 0 } ? summary.Notes + " " : string.Empty)
                + $"The acoustic verification failure was accepted by decision '{option.Id}'.";
            return (AppendConflicts(mergeResult, [resolved]), mergedBytes, summary with
            {
                Verdict = VerificationVerdict.VerifiedWithWarnings,
                Notes = notes,
            });
        }

        if (option.Action == ResolutionAction.TakeTheirs)
        {
            warnings.Add("verification failed: emitting theirs wholesale");
            return (AppendConflicts(mergeResult, [resolved]), request.TheirsBytes, summary);
        }

        warnings.Add("verification failed: emitting ours wholesale");
        return (AppendConflicts(mergeResult, [resolved]), request.OursBytes, summary);
    }

    private static Conflict BuildAcousticConflict(MergeResult mergeResult, AcousticVerificationSummary acoustic)
    {
        var failures = acoustic.Findings
            .Where(static finding => finding.Severity == VerificationSeverity.Failure)
            .ToList();
        var explanation = failures.Count == 0
            ? "Acoustic verification failed."
            : string.Join("; ", failures.Take(3).Select(static finding => finding.Code + ": " + finding.Message));
        return MergeConflictFactory.CreateEntityConflict(
            mergeResult.Merged.RootId,
            MergeConflictFactory.AcousticVerificationKey,
            ConflictKind.AcousticVerification,
            explanation);
    }

    private static DecisionRecord? FindDecision(IReadOnlyList<DecisionRecord>? decisions, string conflictId)
    {
        if (decisions is null)
        {
            return null;
        }

        DecisionRecord? latest = null;
        foreach (var decision in decisions)
        {
            if (string.Equals(decision.ConflictId, conflictId, StringComparison.Ordinal))
            {
                latest = decision;
            }
        }

        return latest;
    }

    private static MergeResult AppendConflicts(MergeResult result, List<Conflict> blocking)
    {
        var conflicts = new List<Conflict>(result.Conflicts.Count + blocking.Count);
        conflicts.AddRange(result.Conflicts);
        conflicts.AddRange(blocking);
        var byKind = new Dictionary<ConflictKind, int>(result.Stats.ConflictsByKind);
        foreach (var conflict in blocking)
        {
            byKind.TryGetValue(conflict.Kind, out var count);
            byKind[conflict.Kind] = count + 1;
        }

        var stats = result.Stats with
        {
            ConflictCount = conflicts.Count,
            ConflictsByKind = byKind,
        };
        var status = conflicts.Any(static conflict => !conflict.IsResolved)
            ? MergeStateStatus.Conflicted
            : conflicts.Count > 0 || result.AutoResolutions.Count > 0
                ? MergeStateStatus.AutoResolved
                : MergeStateStatus.Clean;
        return result with
        {
            Conflicts = conflicts,
            Stats = stats,
            Status = status,
        };
    }

    private MergeRunResult Corrupt(
        MergeRunRequest request,
        string formatId,
        string side,
        Exception exception,
        ContentHash baseHash,
        ContentHash oursHash,
        ContentHash theirsHash)
    {
        var code = "corrupt-" + side;
        var message = $"Failed to decode/lift the {side} input: {exception.Message}";
        var state = BuildState(
            request,
            formatId,
            baseHash,
            oursHash,
            theirsHash,
            oursHash,
            MergeStateStatus.Failed,
            [],
            [],
            null,
            null,
            [],
            (code, message));
        return new MergeRunResult(
            request.OursBytes,
            null,
            state,
            [],
            SelfCheckPassed: false,
            MergeExitKind.Corrupt,
            code,
            message);
    }

    private MergeRunResult SelfCheckFailed(
        MergeRunRequest request,
        string formatId,
        SelfCheckReport report,
        MergeResult mergeResult,
        ContentHash baseHash,
        ContentHash oursHash,
        ContentHash theirsHash)
    {
        const string code = "self-check-failed";
        var warnings = report.Mismatches.Select(static mismatch => mismatch.Message).Take(20).ToList();
        var message = string.Join("; ", warnings.Take(5));
        var state = BuildState(
            request,
            formatId,
            baseHash,
            oursHash,
            theirsHash,
            oursHash,
            MergeStateStatus.Failed,
            mergeResult.Conflicts,
            mergeResult.AutoResolutions,
            mergeResult.Stats,
            null,
            warnings,
            (code, message));
        return new MergeRunResult(
            request.OursBytes,
            mergeResult,
            state,
            warnings,
            SelfCheckPassed: false,
            MergeExitKind.SelfCheckFailed,
            code,
            message);
    }

    private MergeState? BuildState(
        MergeRunRequest request,
        string formatId,
        ContentHash baseHash,
        ContentHash oursHash,
        ContentHash theirsHash,
        ContentHash mergedHash,
        MergeStateStatus status,
        IReadOnlyList<Conflict> conflicts,
        IReadOnlyList<AutoResolution> autoResolutions,
        MergeStats? stats,
        VerificationSummary? verification,
        IReadOnlyList<string> warnings,
        (string Code, string Message)? error)
    {
        if (request.StateDirectory is null)
        {
            return null;
        }

        var id = StateId.Compute(request.ProjectPath, baseHash, oursHash, theirsHash);
        var conflictRecords = new List<ConflictStateRecord>(conflicts.Count);
        foreach (var conflict in conflicts)
        {
            conflictRecords.Add(new ConflictStateRecord(
                conflict.Id,
                conflict.Kind.ToString(),
                conflict.Entity,
                conflict.Field,
                conflict.Resolution?.OptionId,
                conflict.Resolution?.Action.ToString()));
        }

        var autoRecords = new List<AutoResolutionRecord>(autoResolutions.Count);
        foreach (var auto in autoResolutions)
        {
            autoRecords.Add(new AutoResolutionRecord(auto.RuleId, auto.Entity, auto.Field, auto.ChosenSource, auto.Detail)
            {
                Origin = auto.Origin,
                EvidenceRefs = auto.EvidenceRefs,
            });
        }

        var stateStats = new MergeStateStats(
            stats?.AddedEntities ?? 0,
            stats?.RemovedEntities ?? 0,
            stats?.ModifiedEntities ?? 0,
            stats?.MovedEntities ?? 0,
            stats?.FieldsMerged ?? 0,
            stats?.ConflictCount ?? conflicts.Count,
            stats?.AutoResolutionCount ?? autoResolutions.Count);
        var state = new MergeState
        {
            Id = id,
            ProjectPath = request.ProjectPath,
            FormatId = formatId,
            ToolVersion = _toolVersion,
            CreatedAtUtc = request.NowUtc ?? DateTimeOffset.UtcNow,
            Sides = new SideFingerprints(baseHash, oursHash, theirsHash),
            Status = status,
            Conflicts = conflictRecords,
            AutoResolutions = autoRecords,
            Decisions = request.Decisions ?? [],
            Stats = stateStats,
            Verification = verification,
            FinalMergedHash = mergedHash,
            Applied = request.Mode == MergeRunMode.Apply,
            Vcs = request.Vcs,
            VcsFile = request.VcsFile,
            ErrorCode = error?.Code,
            ErrorMessage = error?.Message,
            Warnings = warnings,
        };
        var store = new MergeStateStore(request.StateDirectory);
        store.Save(state);
        store.SaveInputs(id, request.BaseBytes, request.OursBytes, request.TheirsBytes);
        return state;
    }

    private string ResolveFormatIdByExtension(string fileName)
    {
        var extension = Path.GetExtension(fileName);
        if (string.IsNullOrEmpty(extension))
        {
            return string.Empty;
        }

        foreach (var adapter in _registry.Adapters)
        {
            foreach (var candidate in adapter.Codec.Extensions)
            {
                if (string.Equals(candidate, extension, StringComparison.OrdinalIgnoreCase))
                {
                    return adapter.FormatId;
                }
            }
        }

        return string.Empty;
    }

    private static Dictionary<EntityId, EntityId> BuildIdRemap(
        IReadOnlyList<MergeOperation> operations,
        ProjectGraph mergedGraph)
    {
        var remap = new Dictionary<EntityId, EntityId>();
        foreach (var operation in operations)
        {
            if (operation is not AddEntityOperation add)
            {
                continue;
            }

            remap.TryAdd(add.Snapshot.Entity.Id, add.Entity);
            if (mergedGraph.TryGetEntity(add.Entity, out var mergedRoot) && mergedRoot is not null)
            {
                AddSnapshotRemap(add.Snapshot, mergedRoot, mergedGraph, remap);
            }
        }

        return remap;
    }

    private static void AddSnapshotRemap(
        EntitySnapshot snapshot,
        ProjectEntity merged,
        ProjectGraph mergedGraph,
        Dictionary<EntityId, EntityId> remap)
    {
        for (var index = 0; index < snapshot.Children.Count && index < merged.Children.Count; index++)
        {
            var childSnapshot = snapshot.Children[index];
            var childMergedId = merged.Children[index];
            remap.TryAdd(childSnapshot.Entity.Id, childMergedId);
            if (mergedGraph.TryGetEntity(childMergedId, out var childMerged) && childMerged is not null)
            {
                AddSnapshotRemap(childSnapshot, childMerged, mergedGraph, remap);
            }
        }
    }
}