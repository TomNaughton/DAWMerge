using System.Globalization;
using System.Text.Json.Nodes;
using ConflictResolutionEngine.Audio.Stems;
using ConflictResolutionEngine.Cli.Output;
using ConflictResolutionEngine.Core.Config;
using ConflictResolutionEngine.Core.Model;
using ConflictResolutionEngine.Core.State;
using ConflictResolutionEngine.Engine;
using ConflictResolutionEngine.Vcs.Git;

namespace ConflictResolutionEngine.Cli.Commands;

/// <summary>
/// <c>dawmerge audio &lt;add-stem|list-stems|render-plan|gc&gt;</c>: stores rendered stems in the
/// content-addressed stem store, lists them, prints the markdown render plan and garbage-collects
/// unreferenced blobs.
/// </summary>
public static class AudioCommand
{
    public static CommandSpec Spec { get; } = new(
        "audio",
        "Store and manage rendered stems (add-stem, list-stems, render-plan, gc).",
        "usage: dawmerge audio <add-stem|list-stems|render-plan|gc> [options]",
        [
            new OptionSpec("--project", TakesValue: true, Help: "project file path (repo-relative or absolute)"),
            new OptionSpec("--file", TakesValue: true, Help: "WAV file to store as a stem"),
            new OptionSpec("--scope", TakesValue: true, Help: "stem scope: track, bus, master or region"),
            new OptionSpec("--track", TakesValue: true, Help: "track name or track key"),
            new OptionSpec("--revision", TakesValue: true, Help: "project revision: <sha256>, HEAD or merged"),
            new OptionSpec("--state", TakesValue: true, Help: "merge state id"),
            new OptionSpec("--renderer", TakesValue: true, Help: "name of the renderer that produced the WAV"),
            new OptionSpec("--start", TakesValue: true, Help: "stem start time in seconds"),
            new OptionSpec("--duration", TakesValue: true, Help: "stem duration in seconds"),
            new OptionSpec("--allow-mismatch", TakesValue: false, Help: "accept a WAV layout that differs from existing stems"),
            new OptionSpec("--dry-run", TakesValue: false, Help: "gc: list unreferenced blobs without deleting them"),
            new OptionSpec("--out", TakesValue: true, Help: "render-plan: write the markdown plan to this file"),
        ],
        HandleAsync);

    private static Task<int> HandleAsync(CommandContext context, CancellationToken cancellationToken)
    {
        _ = cancellationToken;
        var positionals = context.Args.Positionals;
        if (positionals.Count != 1)
        {
            throw new CliUsageException("Expected one audio action: add-stem, list-stems, render-plan or gc.");
        }

        return Task.FromResult(positionals[0] switch
        {
            "add-stem" => AddStem(context),
            "list-stems" => ListStems(context),
            "render-plan" => RenderPlan(context),
            "gc" => Gc(context),
            _ => throw new CliUsageException(
                $"Unknown audio action '{positionals[0]}'. Expected add-stem, list-stems, render-plan or gc."),
        });
    }

    private static int AddStem(CommandContext context)
    {
        var args = context.Args;
        var project = args.RequireValue("--project");
        var file = args.RequireValue("--file");
        var scopeText = args.RequireValue("--scope");
        var track = args.RequireValue("--track");
        if (!StemScopes.TryParse(scopeText, out var scope))
        {
            throw new CliUsageException($"Invalid --scope '{scopeText}'. Expected track, bus, master or region.");
        }

        var start = AudioCliSupport.ParseOptionalSeconds(args.Value("--start"), "--start");
        var duration = AudioCliSupport.ParseOptionalSeconds(args.Value("--duration"), "--duration");
        var service = AudioCliSupport.CreateStemsService(context);
        try
        {
            var result = service.AddStem(new AddStemRequest(
                project,
                file,
                scope,
                track,
                args.Value("--revision"),
                args.Value("--state"),
                args.Value("--renderer"),
                start,
                duration,
                args.Has("--allow-mismatch")));
            foreach (var warning in result.Warnings)
            {
                context.Stderr.WriteLine("warning: " + warning);
            }

            var entry = result.Entry;
            if (context.Json)
            {
                JsonOutput.WriteEnvelope(context.Stdout, AudioCliSupport.StemNode(entry), ExitCodes.Success, result.Warnings);
            }
            else
            {
                context.CreateTextOutput().WriteKeyValues(
                [
                    new KeyValuePair<string, string>("id", entry.Id),
                    new KeyValuePair<string, string>("project", entry.ProjectPath),
                    new KeyValuePair<string, string>("revision", entry.ProjectRevision.ToString()),
                    new KeyValuePair<string, string>("track", entry.TrackName + " [" + entry.TrackKey + "]"),
                    new KeyValuePair<string, string>("scope", entry.Scope.ToToken()),
                    new KeyValuePair<string, string>("start", entry.StartSeconds.ToString("0.###", CultureInfo.InvariantCulture)),
                    new KeyValuePair<string, string>("duration", entry.DurationSeconds.ToString("0.###", CultureInfo.InvariantCulture)),
                    new KeyValuePair<string, string>("format", entry.Format.ToString()),
                    new KeyValuePair<string, string>("blob", entry.BlobFile),
                    new KeyValuePair<string, string>("renderer", entry.Renderer),
                ]);
            }

            return ExitCodes.Success;
        }
        catch (Exception exception) when (AudioCliSupport.IsDomainException(exception))
        {
            return context.Fail(ExitCodes.ConflictsOrFailed, "stem-add-failed", exception.Message);
        }
    }

    private static int ListStems(CommandContext context)
    {
        var service = AudioCliSupport.CreateStemsService(context);
        try
        {
            var entries = service.ListStems(context.Args.Value("--project"));
            if (context.Json)
            {
                var array = new JsonArray();
                foreach (var entry in entries)
                {
                    array.Add(AudioCliSupport.StemNode(entry));
                }

                JsonOutput.WriteEnvelope(context.Stdout, new JsonObject { ["entries"] = array }, ExitCodes.Success);
            }
            else
            {
                var output = context.CreateTextOutput();
                output.WriteKeyValues(
                [
                    new KeyValuePair<string, string>("stems", entries.Count.ToString(CultureInfo.InvariantCulture)),
                ]);
                if (entries.Count > 0)
                {
                    var rows = new List<IReadOnlyList<string>>(entries.Count);
                    foreach (var entry in entries)
                    {
                        rows.Add(
                        [
                            entry.Id,
                            entry.ProjectPath,
                            entry.TrackName + " [" + entry.TrackKey + "]",
                            entry.Scope.ToToken(),
                            entry.ProjectRevision.ShortHex,
                            entry.Format.ToString(),
                            entry.BlobFile,
                        ]);
                    }

                    output.WriteTable(["ID", "PROJECT", "TRACK", "SCOPE", "REVISION", "FORMAT", "BLOB"], rows);
                }
            }

            return ExitCodes.Success;
        }
        catch (Exception exception) when (AudioCliSupport.IsDomainException(exception))
        {
            return context.Fail(ExitCodes.ConflictsOrFailed, "stems-list-failed", exception.Message);
        }
    }

    private static int RenderPlan(CommandContext context)
    {
        var args = context.Args;
        var project = args.RequireValue("--project");
        var outPath = args.Value("--out");
        var service = AudioCliSupport.CreateStemsService(context);
        try
        {
            if (outPath is not null)
            {
                var path = service.WriteRenderPlan(project, args.Value("--state"), outPath);
                if (context.Json)
                {
                    JsonOutput.WriteEnvelope(context.Stdout, new JsonObject { ["path"] = path }, ExitCodes.Success);
                }
                else
                {
                    context.Stdout.WriteLine(path);
                }

                return ExitCodes.Success;
            }

            var markdown = service.BuildRenderPlan(project, args.Value("--state"));
            if (context.Json)
            {
                JsonOutput.WriteEnvelope(context.Stdout, new JsonObject { ["markdown"] = markdown }, ExitCodes.Success);
            }
            else
            {
                context.Stdout.Write(markdown);
            }

            return ExitCodes.Success;
        }
        catch (Exception exception) when (AudioCliSupport.IsDomainException(exception))
        {
            return context.Fail(ExitCodes.ConflictsOrFailed, "render-plan-failed", exception.Message);
        }
    }

    private static int Gc(CommandContext context)
    {
        var dryRun = context.Args.Has("--dry-run");
        var service = AudioCliSupport.CreateStemsService(context);
        try
        {
            var result = service.Gc(dryRun);
            if (context.Json)
            {
                var deleted = new JsonArray();
                foreach (var blob in result.DeletedBlobs)
                {
                    deleted.Add(blob);
                }

                var missing = new JsonArray();
                foreach (var blob in result.MissingBlobs)
                {
                    missing.Add(blob);
                }

                var data = new JsonObject
                {
                    ["dryRun"] = result.DryRun,
                    ["deletedBlobs"] = deleted,
                    ["missingBlobs"] = missing,
                    ["freedBytes"] = result.FreedBytes,
                };
                JsonOutput.WriteEnvelope(context.Stdout, data, ExitCodes.Success);
            }
            else
            {
                var output = context.CreateTextOutput();
                output.WriteKeyValues(
                [
                    new KeyValuePair<string, string>("mode", result.DryRun ? "dry-run" : "delete"),
                    new KeyValuePair<string, string>("deleted", result.DeletedBlobs.Count.ToString(CultureInfo.InvariantCulture)),
                    new KeyValuePair<string, string>("missing", result.MissingBlobs.Count.ToString(CultureInfo.InvariantCulture)),
                    new KeyValuePair<string, string>("freed-bytes", result.FreedBytes.ToString(CultureInfo.InvariantCulture)),
                ]);
                foreach (var blob in result.DeletedBlobs)
                {
                    output.WriteLine((result.DryRun ? "would-delete " : "deleted ") + blob);
                }

                foreach (var blob in result.MissingBlobs)
                {
                    output.WriteLine("missing " + blob);
                }
            }

            return ExitCodes.Success;
        }
        catch (Exception exception) when (AudioCliSupport.IsDomainException(exception))
        {
            return context.Fail(ExitCodes.ConflictsOrFailed, "stem-gc-failed", exception.Message);
        }
    }
}

/// <summary>
/// Shared plumbing of the audio/report verbs: config and state directory resolution, the stem
/// service wired with a Git <c>HEAD</c> revision resolver, JSON shaping and domain-error tests.
/// </summary>
internal static class AudioCliSupport
{
    public static DawmergeConfig LoadConfig(CommandContext context)
    {
        try
        {
            return ConfigLoader.Load(context.RepoRoot, [], ConfigLoader.ProcessEnvironment()).Config;
        }
        catch (ConfigException exception)
        {
            throw new CliUsageException(exception.Message);
        }
    }

    public static string ResolveStateDirectory(CommandContext context)
    {
        string? configStateDirectory;
        try
        {
            configStateDirectory = ConfigLoader
                .Load(context.RepoRoot, [], ConfigLoader.ProcessEnvironment())
                .StateDirectory;
        }
        catch (ConfigException exception)
        {
            throw new CliUsageException(exception.Message);
        }

        return StateLocationResolver.Resolve(
            context.RepoRoot,
            context.Globals.StateDirectory ?? configStateDirectory,
            GitProcess.TryGetAbsoluteGitDir);
    }

    public static StemsService CreateStemsService(CommandContext context)
    {
        var stateDirectory = ResolveStateDirectory(context);
        var repoRoot = context.RepoRoot;
        return new StemsService(
            repoRoot,
            stateDirectory,
            registry: null,
            revisionResolver: (relativePath, revision) =>
            {
                var bytes = GitProcess.TryReadFileAtRevision(repoRoot, revision, relativePath);
                return bytes is null ? null : ContentHash.Of(bytes);
            });
    }

    public static JsonObject StemNode(StemEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        return new JsonObject
        {
            ["id"] = entry.Id,
            ["projectPath"] = entry.ProjectPath,
            ["projectRevision"] = entry.ProjectRevision.ToString(),
            ["trackKey"] = entry.TrackKey,
            ["trackName"] = entry.TrackName,
            ["scope"] = entry.Scope.ToToken(),
            ["startSeconds"] = entry.StartSeconds,
            ["durationSeconds"] = entry.DurationSeconds,
            ["format"] = entry.Format.ToString(),
            ["blobFile"] = entry.BlobFile,
            ["blobHash"] = entry.BlobHash.ToString(),
            ["renderer"] = entry.Renderer,
            ["toolVersion"] = entry.ToolVersion,
            ["renderedAtUtc"] = entry.RenderedAtUtc.ToString("O", CultureInfo.InvariantCulture),
            ["stateId"] = entry.StateId,
        };
    }

    public static MergeState ResolveState(string? stateIdText, string stateDirectory)
    {
        var store = new MergeStateStore(stateDirectory);
        if (!string.IsNullOrWhiteSpace(stateIdText))
        {
            if (!StateId.TryParse(stateIdText, out var stateId))
            {
                throw new InvalidOperationException($"Invalid merge state id '{stateIdText}'.");
            }

            return store.Load(stateId);
        }

        var states = store.List();
        if (states.Count == 0)
        {
            throw new InvalidOperationException($"No merge state found under '{stateDirectory}'.");
        }

        return states[0];
    }

    public static double? ParseOptionalSeconds(string? text, string option)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
            || double.IsNaN(value)
            || double.IsInfinity(value))
        {
            throw new CliUsageException($"Option '{option}' expects a number of seconds but found '{text}'.");
        }

        return value;
    }

    public static bool IsDomainException(Exception exception)
    {
        return exception is InvalidOperationException
            or ArgumentException
            or IOException
            or UnauthorizedAccessException
            or FormatException
            or NotSupportedException;
    }
}
