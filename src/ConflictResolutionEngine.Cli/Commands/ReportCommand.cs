using System.Diagnostics;
using System.Text.Json.Nodes;
using ConflictResolutionEngine.Cli.Output;
using ConflictResolutionEngine.Core.State;
using ConflictResolutionEngine.Engine;

namespace ConflictResolutionEngine.Cli.Commands;

/// <summary>
/// <c>dawmerge report [--state &lt;id&gt;] [--open]</c>: regenerates the single-file offline HTML
/// report for a merge state, prints its path and optionally opens it with the OS default handler.
/// This file is on the process-launch allowlist only for that open call.
/// </summary>
public static class ReportCommand
{
    public static CommandSpec Spec { get; } = new(
        "report",
        "Build the offline HTML report for a merge state and print its path.",
        "usage: dawmerge report [--state <id>] [--latest] [--open]",
        [
            new OptionSpec("--state", TakesValue: true, Help: "merge state id (default: latest)"),
            new OptionSpec("--latest", TakesValue: false, Help: "select the most recent merge state"),
            new OptionSpec("--open", TakesValue: false, Help: "open the report with the OS default handler"),
        ],
        HandleAsync);

    private static Task<int> HandleAsync(CommandContext context, CancellationToken cancellationToken)
    {
        _ = cancellationToken;
        var stateDirectory = AudioCliSupport.ResolveStateDirectory(context);
        var config = AudioCliSupport.LoadConfig(context);
        MergeState state;
        try
        {
            state = AudioCliSupport.ResolveState(context.Args.Value("--state"), stateDirectory);
        }
        catch (Exception exception) when (AudioCliSupport.IsDomainException(exception))
        {
            return Task.FromResult(context.Fail(ExitCodes.ConflictsOrFailed, "state-not-found", exception.Message));
        }

        var service = new ReportService(context.RepoRoot, stateDirectory, config.Report, config.Audio);
        try
        {
            var path = service.WriteReport(state);
            var opened = false;
            if (context.Args.Has("--open"))
            {
                OpenWithOsHandler(path);
                opened = true;
            }

            if (context.Json)
            {
                var data = new JsonObject
                {
                    ["stateId"] = state.Id.Value,
                    ["reportPath"] = path,
                    ["verdict"] = state.Verification?.Verdict.ToString(),
                    ["opened"] = opened,
                };
                JsonOutput.WriteEnvelope(context.Stdout, data, ExitCodes.Success);
            }
            else
            {
                context.Stdout.WriteLine(path);
            }

            return Task.FromResult(ExitCodes.Success);
        }
        catch (Exception exception) when (AudioCliSupport.IsDomainException(exception)
            || exception is System.ComponentModel.Win32Exception)
        {
            return Task.FromResult(context.Fail(ExitCodes.ConflictsOrFailed, "report-failed", exception.Message));
        }
    }

    private static void OpenWithOsHandler(string path)
    {
        Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
    }
}
