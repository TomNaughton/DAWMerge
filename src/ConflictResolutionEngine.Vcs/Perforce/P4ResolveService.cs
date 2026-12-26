using ConflictResolutionEngine.Core.Config;
using ConflictResolutionEngine.Core.Model;
using ConflictResolutionEngine.Core.State;
using ConflictResolutionEngine.Engine;
using ConflictResolutionEngine.Formats;
using ConflictResolutionEngine.Native.Io;

namespace ConflictResolutionEngine.Vcs.Perforce;

/// <summary>
/// Perforce resolve flow over the single merge code path: for every path scheduled for resolve it
/// fetches yours (workspace), theirs (<c>p4 print</c>) and base (<c>p4 resolve -o</c> + <c>p4 have</c>),
/// runs <see cref="MergeOrchestrator.Run"/> in driver mode with <c>Vcs = "p4"</c>, writes the merged
/// project atomically and accepts clean files with <c>p4 resolve -ay</c>. Conflicted files keep the
/// Perforce resolve open and a state for <c>dawmerge resolve --apply --p4-accept</c>.
/// </summary>
public sealed class P4ResolveService
{
    private readonly PerforceClient _client;
    private readonly AdapterRegistry _registry;
    private readonly MergeOrchestrator? _orchestrator;

    public P4ResolveService(
        PerforceClient client,
        AdapterRegistry? registry = null,
        MergeOrchestrator? orchestrator = null)
    {
        _client = client ?? throw new ArgumentNullException(nameof(client));
        _registry = registry ?? AdapterRegistry.CreateDefault();
        _orchestrator = orchestrator;
    }

    /// <summary>Runs the resolve flow for the request patterns (or every pending resolve).</summary>
    public async Task<P4ResolveReport> ResolveAsync(P4ResolveRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var targets = await CollectTargetsAsync(request, cancellationToken).ConfigureAwait(false);
        var results = new List<P4ResolveFileResult>(targets.Count);
        foreach (var target in targets)
        {
            var result = await ResolveFileAsync(target.ClientFile, target.Preview, request, cancellationToken)
                .ConfigureAwait(false);
            results.Add(result);
        }

        return new P4ResolveReport(results, request.DryRun);
    }

    /// <summary>Lists the paths Perforce currently reports as needing a resolve.</summary>
    public Task<IReadOnlyList<P4ResolvePreview>> StatusAsync(CancellationToken cancellationToken)
    {
        return _client.ResolvePreviewAllAsync(cancellationToken);
    }

    private async Task<List<(string ClientFile, P4ResolvePreview? Preview)>> CollectTargetsAsync(
        P4ResolveRequest request,
        CancellationToken cancellationToken)
    {
        var targets = new List<(string ClientFile, P4ResolvePreview? Preview)>();
        if (request.FilePatterns.Count == 0)
        {
            foreach (var preview in await _client.ResolvePreviewAllAsync(cancellationToken).ConfigureAwait(false))
            {
                targets.Add((preview.ClientFile, preview));
            }

            return targets;
        }

        foreach (var pattern in request.FilePatterns)
        {
            if (string.IsNullOrWhiteSpace(pattern))
            {
                continue;
            }

            if (pattern.StartsWith("//", StringComparison.Ordinal))
            {
                var where = await _client.WhereAsync(pattern, cancellationToken).ConfigureAwait(false);
                if (!where.Found || string.IsNullOrEmpty(where.ClientFile))
                {
                    targets.Add((pattern, null));
                    continue;
                }

                var full = Path.GetFullPath(where.ClientFile);
                var preview = await _client.ResolvePreviewAsync(full, cancellationToken).ConfigureAwait(false);
                targets.Add((full, preview));
                continue;
            }

            var clientFile = Path.GetFullPath(pattern);
            var pending = await _client.ResolvePreviewAsync(clientFile, cancellationToken).ConfigureAwait(false);
            targets.Add((clientFile, pending));
        }

        return targets;
    }

    private async Task<P4ResolveFileResult> ResolveFileAsync(
        string clientFile,
        P4ResolvePreview? preview,
        P4ResolveRequest request,
        CancellationToken cancellationToken)
    {
        var depotPath = preview?.DepotFile;
        if (clientFile.StartsWith("//", StringComparison.Ordinal))
        {
            var where = await _client.WhereAsync(clientFile, cancellationToken).ConfigureAwait(false);
            if (!where.Found || string.IsNullOrEmpty(where.ClientFile))
            {
                return Failed(clientFile, depotPath, "workspace file not found for depot path " + clientFile);
            }

            clientFile = Path.GetFullPath(where.ClientFile);
            depotPath ??= where.DepotFile;
        }

        if (!File.Exists(clientFile))
        {
            return Failed(clientFile, depotPath, "workspace file not found: " + clientFile);
        }

        byte[] oursBytes;
        try
        {
            oursBytes = File.ReadAllBytes(clientFile);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return Failed(clientFile, depotPath, exception.Message);
        }

        var fileName = Path.GetFileName(clientFile);
        var adapter = _registry.Resolve(oursBytes, fileName);
        if (adapter is null)
        {
            return new P4ResolveFileResult(
                clientFile,
                depotPath,
                P4ResolveOutcome.Unsupported,
                null,
                null,
                0,
                null,
                null,
                $"no adapter can handle '{fileName}'");
        }

        if (string.IsNullOrEmpty(depotPath))
        {
            var where = await _client.WhereAsync(clientFile, cancellationToken).ConfigureAwait(false);
            depotPath = where.DepotFile;
        }

        preview ??= string.IsNullOrEmpty(depotPath)
            ? null
            : new P4ResolvePreview(clientFile, depotPath, depotPath, null, "resolve");
        if (preview is null)
        {
            return Failed(clientFile, null, "could not determine the depot path for " + clientFile);
        }

        var theirs = await _client.GetTheirsAsync(preview, clientFile, cancellationToken).ConfigureAwait(false);
        if (!theirs.Succeeded)
        {
            return Failed(clientFile, depotPath, DescribeFailure("theirs", theirs.StdErr));
        }

        var baseResult = await _client.GetBaseAsync(clientFile, preview, cancellationToken).ConfigureAwait(false);
        if (!baseResult.Succeeded)
        {
            return Failed(clientFile, depotPath, DescribeFailure("base", baseResult.StdErr));
        }

        var clientRoot = await _client.ClientRootAsync(cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(clientRoot))
        {
            clientRoot = Path.GetDirectoryName(clientFile) ?? Directory.GetCurrentDirectory();
        }

        var stateDirectory = Path.Combine(clientRoot, ".dawmerge", "state");
        var orchestrator = BuildOrchestrator(clientRoot, stateDirectory, request.Config, request.DryRun);
        var runRequest = new MergeRunRequest(
            clientFile,
            baseResult.Bytes,
            oursBytes,
            theirs.Bytes,
            request.Config,
            Decisions: null,
            Mode: MergeRunMode.Driver,
            StateDirectory: request.DryRun ? null : stateDirectory,
            Vcs: VcsKinds.Perforce,
            VcsFile: depotPath,
            AllowPluginProbe: request.Config.Driver.AllowPluginProbe,
            RunVerification: request.Config.Driver.RunVerification,
            Actor: request.Actor);
        var result = orchestrator.Run(runRequest, cancellationToken);
        return await ApplyResultAsync(result, clientFile, depotPath, stateDirectory, request, cancellationToken)
            .ConfigureAwait(false);
    }

    private async Task<P4ResolveFileResult> ApplyResultAsync(
        MergeRunResult result,
        string clientFile,
        string? depotPath,
        string stateDirectory,
        P4ResolveRequest request,
        CancellationToken cancellationToken)
    {
        var stateId = result.State?.Id;
        var verdict = result.State?.Verification?.Verdict;
        var mergedHash = ContentHash.Of(result.MergedBytes);
        switch (result.ExitKind)
        {
            case MergeExitKind.Clean:
                if (!request.DryRun)
                {
                    if (!TryWrite(clientFile, result.MergedBytes, out var cleanWriteError))
                    {
                        return Failed(clientFile, depotPath, cleanWriteError);
                    }

                    var accept = await _client.ResolveAcceptYoursAsync(clientFile, cancellationToken)
                        .ConfigureAwait(false);
                    if (!accept.Succeeded)
                    {
                        return Failed(clientFile, depotPath, DescribeFailure("resolve -ay", accept.StdErr));
                    }

                    MarkApplied(stateDirectory, result);
                }

                return new P4ResolveFileResult(
                    clientFile,
                    depotPath,
                    P4ResolveOutcome.Merged,
                    stateId,
                    mergedHash,
                    0,
                    verdict,
                    null,
                    null);

            case MergeExitKind.Conflicted:
                if (!request.DryRun && !TryWrite(clientFile, result.MergedBytes, out var conflictWriteError))
                {
                    return Failed(clientFile, depotPath, conflictWriteError);
                }

                var conflicts = result.Result?.Conflicts.Count ?? 0;
                var next = stateId is { } id
                    ? $"dawmerge resolve --state {id.Value} --list"
                    : null;
                return new P4ResolveFileResult(
                    clientFile,
                    depotPath,
                    P4ResolveOutcome.Conflicted,
                    stateId,
                    mergedHash,
                    conflicts,
                    verdict,
                    next,
                    $"{conflicts} conflict(s)");

            default:
                return new P4ResolveFileResult(
                    clientFile,
                    depotPath,
                    P4ResolveOutcome.Failed,
                    stateId,
                    null,
                    0,
                    verdict,
                    null,
                    $"{result.ErrorCode ?? result.ExitKind.ToString()}: {result.ErrorMessage ?? result.ExitKind.ToString()}");
        }
    }

    private MergeOrchestrator BuildOrchestrator(
        string clientRoot,
        string stateDirectory,
        DawmergeConfig config,
        bool dryRun)
    {
        if (_orchestrator is not null)
        {
            return _orchestrator;
        }

        var hook = !dryRun && config.Driver.RunVerification
            ? new VerificationService(clientRoot, stateDirectory)
            : null;
        return MergeOrchestrator.CreateDefault(PluginStateMergeService.CreateWithProbe(config.PluginProbe), hook);
    }

    private static void MarkApplied(string stateDirectory, MergeRunResult result)
    {
        if (result.State is null)
        {
            return;
        }

        var store = new MergeStateStore(stateDirectory);
        if (!store.TryLoad(result.State.Id, out var stored) || stored is null)
        {
            return;
        }

        store.Save(stored with
        {
            Applied = true,
            FinalMergedHash = ContentHash.Of(result.MergedBytes),
        });
    }

    private static bool TryWrite(string path, byte[] bytes, out string error)
    {
        try
        {
            AtomicFile.WriteAllBytes(path, bytes);
            error = string.Empty;
            return true;
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or ArgumentException
            or NotSupportedException)
        {
            error = exception.Message;
            return false;
        }
    }

    private static string DescribeFailure(string operation, string stderr)
    {
        var detail = stderr.Trim();
        return detail.Length == 0
            ? $"p4 {operation} failed"
            : $"p4 {operation} failed: {detail}";
    }

    private static P4ResolveFileResult Failed(string clientFile, string? depotPath, string message)
    {
        return new P4ResolveFileResult(
            clientFile,
            depotPath,
            P4ResolveOutcome.Failed,
            null,
            null,
            0,
            null,
            null,
            message);
    }
}
