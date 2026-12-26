using System.Diagnostics;
using System.Text.Json.Nodes;
using ConflictResolutionEngine.Audio.Render;
using ConflictResolutionEngine.Cli.Output;
using ConflictResolutionEngine.Core.State;
using ConflictResolutionEngine.Native.Io;

namespace ConflictResolutionEngine.Cli.Commands;

/// <summary>
/// <c>dawmerge hear [--state &lt;id&gt;] &lt;conflictId|scopeId&gt; --side &lt;base|ours|theirs|merged|delta&gt; [--out &lt;wav&gt;]</c>:
/// plays (or writes) one snippet from <c>&lt;stateDir&gt;/&lt;id&gt;/snippets</c>. Without
/// <c>--out</c> the snippet is copied to a temp file and opened with the OS default handler; this
/// file is on the process-launch allowlist only for that call.
/// </summary>
public static class HearCommand
{
    public static CommandSpec Spec { get; } = new(
        "hear",
        "Play a conflict or scope snippet with the OS audio handler.",
        "usage: dawmerge hear [--state <id>] <conflictId|scopeId> --side <base|ours|theirs|merged|delta> [--out <wav>]",
        [
            new OptionSpec("--state", TakesValue: true, Help: "merge state id (default: latest)"),
            new OptionSpec("--side", TakesValue: true, Required: true, Help: "snippet side: base, ours, theirs, merged or delta"),
            new OptionSpec("--out", TakesValue: true, Help: "write the snippet WAV to this path instead of playing it"),
        ],
        HandleAsync);

    private static Task<int> HandleAsync(CommandContext context, CancellationToken cancellationToken)
    {
        _ = cancellationToken;
        var positionals = context.Args.Positionals;
        if (positionals.Count != 1)
        {
            throw new CliUsageException("Expected one <conflictId|scopeId> argument.");
        }

        var target = positionals[0];
        var sideText = context.Args.Value("--side");
        if (!SnippetSides.TryParse(sideText, out var side))
        {
            throw new CliUsageException(
                $"Invalid --side '{sideText}'. Expected base, ours, theirs, merged or delta.");
        }

        var stateDirectory = AudioCliSupport.ResolveStateDirectory(context);
        MergeState state;
        try
        {
            state = AudioCliSupport.ResolveState(context.Args.Value("--state"), stateDirectory);
        }
        catch (Exception exception) when (AudioCliSupport.IsDomainException(exception))
        {
            return Task.FromResult(context.Fail(ExitCodes.ConflictsOrFailed, "state-not-found", exception.Message));
        }

        var snippetsDirectory = Path.Combine(stateDirectory, state.Id.Value, "snippets");
        var matches = MatchSnippets(snippetsDirectory, target, side);
        if (matches.Count == 0)
        {
            var message = MissingMessage(snippetsDirectory, target, side, state.Id);
            return Task.FromResult(context.Fail(ExitCodes.ConflictsOrFailed, "snippet-missing", message));
        }

        if (matches.Count > 1)
        {
            var names = string.Join(", ", matches.Select(static file => Path.GetFileName(file)));
            var message = $"Snippet '{target}' is ambiguous for side '{side.ToToken()}'. Candidates: {names}.";
            return Task.FromResult(context.Fail(ExitCodes.ConflictsOrFailed, "snippet-ambiguous", message));
        }

        var file = matches[0];
        var bytes = File.ReadAllBytes(file);
        var outPath = context.Args.Value("--out");
        try
        {
            string path;
            var opened = false;
            if (outPath is not null)
            {
                path = Path.GetFullPath(outPath);
                var directory = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(directory))
                {
                    Directory.CreateDirectory(directory);
                }

                AtomicFile.WriteAllBytes(path, bytes);
            }
            else
            {
                path = Path.Combine(Path.GetTempPath(), "dawmerge-hear", state.Id.Value, Path.GetFileName(file));
                var directory = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(directory))
                {
                    Directory.CreateDirectory(directory);
                }

                AtomicFile.WriteAllBytes(path, bytes);
                OpenWithOsHandler(path);
                opened = true;
            }

            if (context.Json)
            {
                var data = new JsonObject
                {
                    ["stateId"] = state.Id.Value,
                    ["target"] = target,
                    ["side"] = side.ToToken(),
                    ["snippet"] = Path.GetFileName(file),
                    ["path"] = path,
                    ["opened"] = opened,
                };
                JsonOutput.WriteEnvelope(context.Stdout, data, ExitCodes.Success);
            }
            else
            {
                context.Stdout.WriteLine((opened ? "playing " : "wrote ") + path);
            }

            return Task.FromResult(ExitCodes.Success);
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or InvalidOperationException
            or System.ComponentModel.Win32Exception)
        {
            return Task.FromResult(context.Fail(ExitCodes.ConflictsOrFailed, "hear-failed", exception.Message));
        }
    }

    private static void OpenWithOsHandler(string path)
    {
        Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
    }

    /// <summary>
    /// Snippet files for one side whose scope part matches <paramref name="target"/>: exact scope
    /// id first, then prefix matches, then substring matches — the first tier with hits wins.
    /// </summary>
    private static List<string> MatchSnippets(string snippetsDirectory, string target, SnippetSide side)
    {
        var exact = new List<string>();
        var prefix = new List<string>();
        var contains = new List<string>();
        if (!Directory.Exists(snippetsDirectory))
        {
            return exact;
        }

        var suffix = "-" + side.ToToken() + ".wav";
        var files = Directory.GetFiles(snippetsDirectory, "*" + suffix);
        Array.Sort(files, StringComparer.Ordinal);
        foreach (var file in files)
        {
            var name = Path.GetFileName(file);
            if (!name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase) || name.Length <= suffix.Length)
            {
                continue;
            }

            var scopePart = name[..^suffix.Length];
            if (string.Equals(scopePart, target, StringComparison.Ordinal))
            {
                exact.Add(file);
            }
            else if (scopePart.StartsWith(target, StringComparison.Ordinal))
            {
                prefix.Add(file);
            }
            else if (scopePart.Contains(target, StringComparison.Ordinal))
            {
                contains.Add(file);
            }
        }

        return exact.Count > 0 ? exact : prefix.Count > 0 ? prefix : contains;
    }

    private static string MissingMessage(string snippetsDirectory, string target, SnippetSide side, StateId stateId)
    {
        if (side == SnippetSide.Merged)
        {
            return $"No merged snippet for '{target}' in state '{stateId}'. Bounce the merged mix and add it with "
                + $"`dawmerge audio add-stem --project <path> --track <key> --scope track --revision merged --state {stateId} --file <wav>`.";
        }

        var available = new List<string>();
        if (Directory.Exists(snippetsDirectory))
        {
            foreach (var file in Directory.GetFiles(snippetsDirectory, "*.wav"))
            {
                available.Add(Path.GetFileName(file));
            }

            available.Sort(StringComparer.Ordinal);
        }

        if (available.Count == 0)
        {
            return $"No snippets found for state '{stateId}'. Generate them with `dawmerge verify --state {stateId}` or `dawmerge report --state {stateId}`.";
        }

        return $"No '{side.ToToken()}' snippet matches '{target}' in state '{stateId}'. Available: {string.Join(", ", available)}.";
    }
}
