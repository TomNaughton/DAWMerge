using ConflictResolutionEngine.Core.Abstractions;
using ConflictResolutionEngine.Core.Config;
using ConflictResolutionEngine.Core.Model;
using ConflictResolutionEngine.PluginState.Clap;
using ConflictResolutionEngine.PluginState.Diff;
using ConflictResolutionEngine.PluginState.Text;

namespace ConflictResolutionEngine.PluginState.Merge;

/// <summary>
/// The CLAP probe bridge used by <see cref="PluginStateMerger"/> when a probe is allowed and a
/// CLAP identity or binding resolves to an allowlisted plugin binary: inspects base/ours/theirs in
/// three fresh plugin sessions, three-way merges the plugin's own parameters (tolerance
/// <c>max(1e-9, 1e-7 * max(|a|, |b|))</c>), keeps one side's non-parameter (residual) state when
/// only one side changed it, applies the merged edits to the donor blob through the plugin and
/// verifies that the saved state reloads to the merged parameter map before claiming
/// <c>MergedByProbe</c>. Anything the plugin cannot verify becomes an explicit issue, never a
/// crash and never a silent guess.
/// </summary>
public sealed class PluginProbeResynthesizer : IPluginStateProbe
{
    /// <summary>Evidence/issue code recording that residual state from a non-donor side was dropped.</summary>
    public const string ResidualDiscarded = "residual.discarded";

    private readonly IClapProbeClient _client;
    private readonly PluginProbeConfig _config;
    private readonly ClapPluginCatalog _catalog;

    public PluginProbeResynthesizer(
        IClapProbeClient client,
        PluginProbeConfig config,
        ClapPluginCatalog? catalog = null)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(config);
        _client = client;
        _config = config;
        _catalog = catalog ?? ClapPluginCatalog.Default;
    }

    /// <summary>Evidence method name written by every probe outcome (<c>clap.probe</c>).</summary>
    public static string Method => ClapProbeIntrospector.Method;

    public PluginStateMergeResult? TryMerge(PluginStateMergeRequest request, CancellationToken cancellationToken)
    {
        return Resynthesize(request, cancellationToken);
    }

    /// <summary>
    /// Runs inspect → parameter merge → residual rules → resynthesize → reload verification.
    /// Returns <c>null</c> when the probe is not applicable (not allowed, no CLAP identity/binding
    /// or missing blobs) so <see cref="PluginStateMerger"/> continues to its opaque fallback.
    /// </summary>
    public PluginStateMergeResult? Resynthesize(PluginStateMergeRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();
        if (!request.ProbeAllowed)
        {
            return null;
        }

        var baseBlob = request.BaseBlob;
        var oursBlob = request.OursBlob;
        var theirsBlob = request.TheirsBlob;
        if (baseBlob is null || oursBlob is null || theirsBlob is null)
        {
            return null;
        }

        var target = ClapProbePolicy.ResolveTarget(request, _config, _catalog);
        if (target is null)
        {
            return null;
        }

        // 1. Inspect base, ours and theirs in three fresh plugin sessions.
        var baseInspect = ClapProbeIntrospector.Inspect(_client, target, baseBlob, cancellationToken);
        if (!baseInspect.Ok)
        {
            return Uninspectable("base", baseInspect);
        }

        var oursInspect = ClapProbeIntrospector.Inspect(_client, target, oursBlob, cancellationToken);
        if (!oursInspect.Ok)
        {
            return Uninspectable("ours", oursInspect);
        }

        var theirsInspect = ClapProbeIntrospector.Inspect(_client, target, theirsBlob, cancellationToken);
        if (!theirsInspect.Ok)
        {
            return Uninspectable("theirs", theirsInspect);
        }

        var baseSnapshot = Snapshot(baseInspect.Parameters, baseBlob);
        var oursSnapshot = Snapshot(oursInspect.Parameters, oursBlob);
        var theirsSnapshot = Snapshot(theirsInspect.Parameters, theirsBlob);
        var oursDeltas = PluginStateDiffer.DiffSnapshots(baseSnapshot, oursSnapshot);
        var theirsDeltas = PluginStateDiffer.DiffSnapshots(baseSnapshot, theirsSnapshot);
        var baseToOurs = PluginStateDiffer.SummarizeParameters(Method, oursDeltas);
        var baseToTheirs = PluginStateDiffer.SummarizeParameters(Method, theirsDeltas);

        // 2. Three-way merge parameters by id; auto-merged values become ParameterDecisions.
        var parameterMerge = PluginCodecEditMerger.Merge(baseSnapshot, oursSnapshot, theirsSnapshot);
        if (parameterMerge.HasConflicts)
        {
            var conflictEvidence = new PluginStateMergeEvidence(Method, baseToOurs, baseToTheirs);
            return new PluginStateMergeResult(
                PluginStateMergeOutcome.Conflict,
                null,
                Method,
                conflictEvidence,
                [new PluginStateMergeIssue(
                    PluginStateMerger.ParameterConflict,
                    $"Both sides changed parameter(s) differently: {string.Join(", ", parameterMerge.ConflictingParameterIds)}.",
                    parameterMerge.ConflictingParameterIds)],
                parameterMerge.Decisions);
        }

        // 3. Residual per side: parameters equal base while the blob bytes differ.
        var oursResidual = oursDeltas.Count == 0 && !PluginStateBytes.Equal(baseBlob, oursBlob);
        var theirsResidual = theirsDeltas.Count == 0 && !PluginStateBytes.Equal(baseBlob, theirsBlob);
        if (oursResidual && theirsResidual)
        {
            var residualEvidence = new PluginStateMergeEvidence(
                Method,
                baseToOurs,
                baseToTheirs,
                ResidualChanged: true,
                Notes: ["both sides changed non-parameter plugin state differently"]);
            return new PluginStateMergeResult(
                PluginStateMergeOutcome.Conflict,
                null,
                Method,
                residualEvidence,
                [new PluginStateMergeIssue(
                    PluginStateMerger.ResidualWouldBeLost,
                    "Both sides changed non-parameter (residual) plugin state differently; parameter resynthesis cannot keep both.")],
                parameterMerge.Decisions);
        }

        var donor = oursResidual ? DonorSide.Ours : theirsResidual ? DonorSide.Theirs : (DonorSide?)null;
        var merged = parameterMerge.MergedParameters;
        var mergedMatchesOurs = ParameterSnapshotComparer.Matches(oursSnapshot, merged);
        var mergedMatchesTheirs = ParameterSnapshotComparer.Matches(theirsSnapshot, merged);

        // Parameters equal on both sides with different bytes: explicit non-parametric conflict.
        if (mergedMatchesOurs && mergedMatchesTheirs && !PluginStateBytes.Equal(oursBlob, theirsBlob))
        {
            var nonParametricEvidence = new PluginStateMergeEvidence(
                Method,
                baseToOurs,
                baseToTheirs,
                ResidualChanged: true,
                Notes: ["parameters are equal on both sides but the blob bytes differ"]);
            return new PluginStateMergeResult(
                PluginStateMergeOutcome.Conflict,
                null,
                Method,
                nonParametricEvidence,
                [new PluginStateMergeIssue(
                    PluginStateMerger.NonParametricChange,
                    "Both sides expose the same parameters but different non-parameter plugin state.")],
                parameterMerge.Decisions);
        }

        // Shortcut: merged parameters equal one side's parameters (no edits needed) and no residual
        // on the other side forces a donor: that side's blob is returned directly, no round trip.
        var shortcut = ShortcutSide(donor, mergedMatchesOurs, mergedMatchesTheirs);
        if (shortcut is not null)
        {
            var shortcutBlob = shortcut == DonorSide.Ours ? oursBlob : theirsBlob;
            var sideName = shortcut == DonorSide.Ours ? "ours" : "theirs";
            var shortcutEvidence = new PluginStateMergeEvidence(
                Method,
                baseToOurs,
                baseToTheirs,
                ReloadVerified: true,
                ResidualChanged: donor is not null,
                NonParameterDonor: shortcut,
                MergedHash: ContentHash.Of(shortcutBlob),
                Notes: [$"merged parameters equal {sideName} parameters; {sideName} blob used directly"]);
            return new PluginStateMergeResult(
                PluginStateMergeOutcome.MergedByProbe,
                shortcutBlob,
                Method,
                shortcutEvidence,
                [],
                parameterMerge.Decisions);
        }

        // 4. Apply the merged parameters to the donor blob through the plugin.
        if (parameterMerge.Edits.Count > 0 && !request.AllowResynthesis)
        {
            return ResynthesisDisabled(donor, baseToOurs, baseToTheirs, parameterMerge);
        }

        var donorBlob = donor == DonorSide.Ours ? oursBlob : donor == DonorSide.Theirs ? theirsBlob : baseBlob;
        var edits = new List<ClapProbeParameterEdit>(parameterMerge.Edits.Count);
        foreach (var edit in parameterMerge.Edits)
        {
            var value = edit.Normalized;
            if (value is null)
            {
                return ResynthesisFailed(
                    ClapProbeProtocol.ApplyFailed,
                    $"Parameter '{edit.Id}' has no numeric value.",
                    donor,
                    baseToOurs,
                    baseToTheirs,
                    parameterMerge);
            }

            edits.Add(new ClapProbeParameterEdit(edit.Id, value.Value));
        }

        ClapProbeResponse response;
        try
        {
            response = _client.Invoke(
                new ClapProbeRequest(
                    target.PluginPath,
                    target.AllowedRoot,
                    target.PluginId,
                    target.TimeoutMs,
                    [ClapProbeOperation.Resynthesize(donorBlob, edits)]),
                cancellationToken);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return ResynthesisFailed(
                ClapProbeProtocol.PluginCrashed,
                exception.Message,
                donor,
                baseToOurs,
                baseToTheirs,
                parameterMerge);
        }

        if (!response.Ok)
        {
            var error = response.Error
                ?? new ClapProbeError(ClapProbeProtocol.PluginCrashed, "The CLAP probe failed without an error message.");
            return ResynthesisFailed(error.Code, error.Message, donor, baseToOurs, baseToTheirs, parameterMerge);
        }

        var result = response.Results.Count == 1 ? response.Results[0] : null;
        if (result is null
            || !string.Equals(result.Op, ClapProbeProtocol.OpResynthesize, StringComparison.Ordinal)
            || result.ReloadParams is null
            || result.OutputState is null)
        {
            return ResynthesisFailed(
                ClapProbeProtocol.ApplyFailed,
                "The CLAP probe returned an invalid resynthesize response.",
                donor,
                baseToOurs,
                baseToTheirs,
                parameterMerge);
        }

        // 5. Verify reloadParams equals the merged map within the documented tolerance.
        var reloadParameters = new List<PluginParameterValue>(result.ReloadParams.Count);
        foreach (var parameter in result.ReloadParams)
        {
            reloadParameters.Add(ToParameterValue(parameter));
        }

        if (!ParametersMatchById(reloadParameters, merged, out var mismatched))
        {
            return ReloadMismatch(donor, baseToOurs, baseToTheirs, parameterMerge, mismatched);
        }

        // 6. Evidence: method clap.probe, donor, decisions, reload flag. MergedByProbe only with ReloadVerified.
        var successNotes = donor is null
            ? null
            : new List<string> { $"kept {(donor == DonorSide.Ours ? "ours" : "theirs")} non-parameter (residual) plugin state" };
        var successEvidence = new PluginStateMergeEvidence(
            Method,
            baseToOurs,
            baseToTheirs,
            ReloadVerified: true,
            ResidualChanged: donor is not null,
            NonParameterDonor: donor,
            MergedHash: ContentHash.Of(result.OutputState),
            Notes: successNotes);
        return new PluginStateMergeResult(
            PluginStateMergeOutcome.MergedByProbe,
            result.OutputState,
            Method,
            successEvidence,
            [],
            parameterMerge.Decisions);
    }

    private static DonorSide? ShortcutSide(DonorSide? donor, bool mergedMatchesOurs, bool mergedMatchesTheirs)
    {
        return donor switch
        {
            DonorSide.Ours => mergedMatchesOurs ? DonorSide.Ours : null,
            DonorSide.Theirs => mergedMatchesTheirs ? DonorSide.Theirs : null,
            _ => mergedMatchesOurs && !mergedMatchesTheirs
                ? DonorSide.Ours
                : mergedMatchesTheirs && !mergedMatchesOurs ? DonorSide.Theirs : (DonorSide?)null,
        };
    }

    private static ParameterSnapshot Snapshot(IReadOnlyList<PluginParameterValue> parameters, byte[] blob)
    {
        return new ParameterSnapshot(Method, parameters, IsComplete: true, ContentHash.Of(blob));
    }

    private static PluginParameterValue ToParameterValue(ClapProbeParameter parameter)
    {
        return new PluginParameterValue(
            parameter.Id,
            string.IsNullOrEmpty(parameter.Module) ? null : parameter.Module,
            string.IsNullOrEmpty(parameter.Name) ? null : parameter.Name,
            parameter.Value,
            parameter.Value,
            parameter.Display,
            ClapProbeIntrospector.ParseFlags(parameter.Flags));
    }

    private static bool ParametersMatchById(
        List<PluginParameterValue> actual,
        IReadOnlyList<PluginParameterValue> expected,
        out List<string> mismatched)
    {
        mismatched = [];
        var actualById = new Dictionary<string, PluginParameterValue>(actual.Count, StringComparer.Ordinal);
        foreach (var value in actual)
        {
            actualById[value.Id] = value;
        }

        if (actualById.Count != expected.Count)
        {
            mismatched.Add("parameter set");
        }

        foreach (var expectedValue in expected)
        {
            if (!actualById.TryGetValue(expectedValue.Id, out var actualValue))
            {
                mismatched.Add(expectedValue.Id);
                continue;
            }

            if (!ParameterSnapshotComparer.ValuesEquivalent(actualValue, expectedValue))
            {
                mismatched.Add(expectedValue.Id);
            }
        }

        return mismatched.Count == 0;
    }

    private static PluginStateMergeResult Uninspectable(string side, ClapInspectResult inspect)
    {
        var code = inspect.ErrorCode ?? ClapProbeProtocol.PluginCrashed;
        var message = inspect.ErrorMessage ?? "unknown probe failure";
        var evidence = new PluginStateMergeEvidence(
            Method,
            Notes: [$"CLAP probe could not inspect {side} state ({code}): {message}"]);
        return new PluginStateMergeResult(
            PluginStateMergeOutcome.Conflict,
            null,
            Method,
            evidence,
            [new PluginStateMergeIssue(
                PluginStateMerger.OpaqueUninspectable,
                $"CLAP probe could not inspect the {side} state ({code}): {message}")],
            []);
    }

    private static PluginStateMergeResult ResynthesisDisabled(
        DonorSide? donor,
        ParameterDeltaSummary baseToOurs,
        ParameterDeltaSummary baseToTheirs,
        ParameterMergeResult parameterMerge)
    {
        var evidence = new PluginStateMergeEvidence(
            Method,
            baseToOurs,
            baseToTheirs,
            ResidualChanged: donor is not null,
            NonParameterDonor: donor,
            Notes: ["merged parameters need plugin resynthesis but pluginProbe.allowResynthesis is disabled"]);
        if (donor is not null)
        {
            return new PluginStateMergeResult(
                PluginStateMergeOutcome.Conflict,
                null,
                Method,
                evidence,
                [new PluginStateMergeIssue(
                    PluginStateMerger.ResidualWouldBeLost,
                    "Merged parameters need resynthesis to keep the residual non-parameter state, but pluginProbe.allowResynthesis is disabled.")],
                parameterMerge.Decisions);
        }

        return new PluginStateMergeResult(
            PluginStateMergeOutcome.Conflict,
            null,
            Method,
            evidence,
            [new PluginStateMergeIssue(
                PluginStateMerger.OpaqueUninspectable,
                "Merged parameters need plugin resynthesis, but pluginProbe.allowResynthesis is disabled.")],
            parameterMerge.Decisions);
    }

    private static PluginStateMergeResult ResynthesisFailed(
        string errorCode,
        string message,
        DonorSide? donor,
        ParameterDeltaSummary baseToOurs,
        ParameterDeltaSummary baseToTheirs,
        ParameterMergeResult parameterMerge)
    {
        var evidence = new PluginStateMergeEvidence(
            Method,
            baseToOurs,
            baseToTheirs,
            ReloadVerified: false,
            ResidualChanged: donor is not null,
            NonParameterDonor: donor,
            Notes: [$"CLAP probe resynthesis failed ({errorCode}): {message}"]);
        if (string.Equals(errorCode, ClapProbeProtocol.LoadFailed, StringComparison.Ordinal))
        {
            return new PluginStateMergeResult(
                PluginStateMergeOutcome.Conflict,
                null,
                Method,
                evidence,
                [new PluginStateMergeIssue(
                    PluginStateMerger.OpaqueUninspectable,
                    $"The CLAP probe could not load the state for resynthesis ({errorCode}): {message}")],
                parameterMerge.Decisions);
        }

        var issues = new List<PluginStateMergeIssue>
        {
            new(
                ClapProbeProtocol.ApplyFailed,
                $"The CLAP probe could not resynthesize the merged state ({errorCode}): {message}"),
        };
        if (donor is not null)
        {
            issues.Add(new PluginStateMergeIssue(
                PluginStateMerger.ResidualWouldBeLost,
                "Resynthesized state was not produced; the residual non-parameter state cannot be preserved."));
        }

        return new PluginStateMergeResult(
            PluginStateMergeOutcome.Conflict,
            null,
            Method,
            evidence,
            issues,
            parameterMerge.Decisions);
    }

    private static PluginStateMergeResult ReloadMismatch(
        DonorSide? donor,
        ParameterDeltaSummary baseToOurs,
        ParameterDeltaSummary baseToTheirs,
        ParameterMergeResult parameterMerge,
        IReadOnlyList<string> mismatched)
    {
        var ids = string.Join(", ", mismatched);
        var issues = new List<PluginStateMergeIssue>
        {
            new(
                ClapProbeProtocol.ApplyFailed,
                $"The resynthesized plugin state did not reload to the merged parameters: {ids}."),
        };
        if (donor is not null)
        {
            issues.Add(new PluginStateMergeIssue(
                PluginStateMerger.ResidualWouldBeLost,
                "The residual non-parameter state cannot be preserved because resynthesis did not verify."));
        }

        var evidence = new PluginStateMergeEvidence(
            Method,
            baseToOurs,
            baseToTheirs,
            ReloadVerified: false,
            ResidualChanged: donor is not null,
            NonParameterDonor: donor,
            Notes: ["resynthesized state reloaded with parameters that differ from the merged map: " + ids]);
        return new PluginStateMergeResult(
            PluginStateMergeOutcome.Conflict,
            null,
            Method,
            evidence,
            issues,
            parameterMerge.Decisions);
    }
}
