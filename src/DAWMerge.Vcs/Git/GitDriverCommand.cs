using DAWMerge.Core.Config;
using DAWMerge.Core.Model;
using DAWMerge.Core.State;
using DAWMerge.Engine;
using DAWMerge.Native.Io;

namespace DAWMerge.Vcs.Git;

/// <summary>
/// Git merge driver algorithm: byte fast paths first, then <see cref="MergeOrchestrator.Run"/> in
/// <see cref="MergeRunMode.Driver"/> mode with state under the git directory. The driver writes only
/// <c>%A</c> and the state directory, never runs <c>git add</c>, and returns 0 (clean or auto
/// resolved) or 1 (conflicted, unsupported, corrupt, self-check failed).
/// </summary>
public sealed class GitDriverCommand
{
    private readonly MergeOrchestrator? _orchestrator;
    private readonly Func<string, string?> _gitDirResolver;

    public GitDriverCommand(
        MergeOrchestrator? orchestrator = null,
        Func<string, string?>? gitDirResolver = null)
    {
        _orchestrator = orchestrator;
        _gitDirResolver = gitDirResolver ?? GitProcess.TryGetAbsoluteGitDir;
    }

    public int Run(string repoRoot, GitDriverArgs args, TextWriter stderr, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(repoRoot);
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(stderr);

        byte[] baseBytes;
        byte[] oursBytes;
        byte[] theirsBytes;
        try
        {
            baseBytes = File.ReadAllBytes(args.BasePath);
            oursBytes = File.ReadAllBytes(args.OursPath);
            theirsBytes = File.ReadAllBytes(args.TheirsPath);
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or ArgumentException
            or NotSupportedException)
        {
            stderr.WriteLine($"dawmerge: {args.RepoRelativePath}: {exception.Message}");
            return 1;
        }

        var usePointers = LargeFiles.IsPointer(oursBytes);
        if (usePointers || LargeFiles.IsPointer(baseBytes) || LargeFiles.IsPointer(theirsBytes))
        {
            try
            {
                baseBytes = LargeFiles.Materialize(repoRoot, baseBytes, cancellationToken);
                oursBytes = LargeFiles.Materialize(repoRoot, oursBytes, cancellationToken);
                theirsBytes = LargeFiles.Materialize(repoRoot, theirsBytes, cancellationToken);
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or ArgumentException)
            {
                stderr.WriteLine($"dawmerge: {args.RepoRelativePath}: {ex.Message}");
                return 1;
            }
        }

        bool WriteOutput(byte[] merged)
        {
            try
            {
                var output = usePointers ? LargeFiles.Store(repoRoot, args.RepoRelativePath, merged, cancellationToken) : merged;
                return TryWriteOurs(args, output, stderr);
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or ArgumentException)
            {
                stderr.WriteLine($"dawmerge: {args.RepoRelativePath}: {ex.Message}");
                return false;
            }
        }

        var decision = FastPathDecider.Decide(baseBytes, oursBytes, theirsBytes);
        if (decision is FastPathDecision.Identical or FastPathDecision.TakeOurs)
        {
            return 0;
        }

        if (decision == FastPathDecision.TakeTheirs)
        {
            return WriteOutput(theirsBytes) ? 0 : 1;
        }

        DawmergeConfig config;
        IReadOnlyList<string> configWarnings;
        try
        {
            var loaded = ConfigLoader.Load(repoRoot, [], ConfigLoader.ProcessEnvironment());
            config = loaded.Config;
            configWarnings = loaded.Warnings;
        }
        catch (ConfigException exception)
        {
            stderr.WriteLine($"dawmerge: {args.RepoRelativePath}: {exception.Message}");
            return 1;
        }

        foreach (var warning in configWarnings)
        {
            stderr.WriteLine("warning: " + warning);
        }

        var stateDirectory = StateLocationResolver.Resolve(
            repoRoot,
            explicitDirectory: null,
            gitDirResolver: _gitDirResolver);
        var request = new MergeRunRequest(
            args.RepoRelativePath,
            baseBytes,
            oursBytes,
            theirsBytes,
            config,
            Decisions: null,
            Mode: MergeRunMode.Driver,
            StateDirectory: stateDirectory,
            Vcs: VcsKinds.Git,
            VcsFile: args.RepoRelativePath,
            AllowPluginProbe: config.Driver.AllowPluginProbe,
            RunVerification: config.Driver.RunVerification,
            Actor: "git-driver");

        var orchestrator = _orchestrator ?? CreateOrchestrator(repoRoot, stateDirectory, config);
        var result = orchestrator.Run(request, cancellationToken);
        foreach (var warning in result.Warnings)
        {
            stderr.WriteLine("warning: " + warning);
        }

        WriteReportIfRequested(repoRoot, stateDirectory, config, result, verificationRan: config.Driver.RunVerification);
        switch (result.ExitKind)
        {
            case MergeExitKind.Unsupported:
                stderr.WriteLine(
                    $"dawmerge: {args.RepoRelativePath}: binary format not supported; "
                    + $"use 'git checkout --ours|--theirs -- {args.RepoRelativePath}' or commit a DAWproject mirror");
                return 1;

            case MergeExitKind.Corrupt:
            case MergeExitKind.SelfCheckFailed:
                stderr.WriteLine(
                    $"dawmerge: {args.RepoRelativePath}: {result.ErrorCode}: {result.ErrorMessage}");
                return 1;

            case MergeExitKind.Conflicted:
                if (!WriteOutput(result.MergedBytes))
                {
                    return 1;
                }

                var stateId = result.State?.Id.Value ?? "(unknown)";
                var conflictCount = result.Result?.Conflicts.Count ?? 0;
                stderr.WriteLine(
                    $"dawmerge: {args.RepoRelativePath}: {conflictCount} conflict(s). State {stateId}. "
                    + $"Next: dawmerge resolve --state {stateId} --list");
                return 1;

            case MergeExitKind.Clean:
                if (!WriteOutput(result.MergedBytes))
                {
                    return 1;
                }

                MarkApplied(stateDirectory, result);
                var status = result.State?.Status.ToString() ?? "Clean";
                var autoCount = result.Result?.AutoResolutions.Count ?? 0;
                stderr.WriteLine(
                    $"dawmerge: {args.RepoRelativePath}: merged ({status}, {autoCount} auto-resolution(s), "
                    + $"{ContentHash.Of(result.MergedBytes).ShortHex})");
                return 0;

            default:
                stderr.WriteLine($"dawmerge: {args.RepoRelativePath}: {result.ExitKind}");
                return 1;
        }
    }

    /// <summary>
    /// The merge orchestrator for a driver run: the plugin-state hook from the configuration plus,
    /// when <see cref="DriverConfig.RunVerification"/> is on, the acoustic verification service as
    /// the <see cref="IVerificationHook"/> (acoustic pre-decisions and the post-merge verdict).
    /// </summary>
    private static MergeOrchestrator CreateOrchestrator(string repoRoot, string stateDirectory, DawmergeConfig config)
    {
        var hook = config.Driver.RunVerification
            ? new VerificationService(repoRoot, stateDirectory)
            : null;
        return MergeOrchestrator.CreateDefault(PluginStateMergeService.CreateWithProbe(config.PluginProbe), hook);
    }

    /// <summary>
    /// Writes the offline HTML report for a saved state when <see cref="DriverConfig.WriteReport"/>
    /// is on. Verification already wrote a report with the acoustic section, so this only runs when
    /// verification did not.
    /// </summary>
    private static void WriteReportIfRequested(
        string repoRoot,
        string stateDirectory,
        DawmergeConfig config,
        MergeRunResult result,
        bool verificationRan)
    {
        if (!config.Driver.WriteReport || verificationRan || result.State is null)
        {
            return;
        }

        try
        {
            new ReportService(repoRoot, stateDirectory, config.Report, config.Audio).WriteReport(result.State);
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or InvalidOperationException
            or ArgumentException
            or NotSupportedException)
        {
            // A report is a convenience; its failure never changes the merge outcome.
        }
    }

    private static bool TryWriteOurs(GitDriverArgs args, byte[] bytes, TextWriter stderr)
    {
        try
        {
            var fullPath = Path.GetFullPath(args.OursPath);
            var directory = Path.GetDirectoryName(fullPath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            AtomicFile.WriteAllBytes(fullPath, bytes);
            return true;
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or ArgumentException
            or NotSupportedException)
        {
            stderr.WriteLine($"dawmerge: {args.RepoRelativePath}: {exception.Message}");
            return false;
        }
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
}
