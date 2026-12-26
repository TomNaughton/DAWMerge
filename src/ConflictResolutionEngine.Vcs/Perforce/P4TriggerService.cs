using ConflictResolutionEngine.Core.Abstractions;
using ConflictResolutionEngine.Core.Merge;
using ConflictResolutionEngine.Core.Model;
using ConflictResolutionEngine.Formats;

namespace ConflictResolutionEngine.Vcs.Perforce;

/// <summary>Options of <c>dawmerge p4 trigger change-content</c>.</summary>
public sealed record P4TriggerOptions(
    IReadOnlyList<string>? IncludeGlobs = null,
    string? StemsDirectory = null);

/// <summary>Validation result of one file in a submitted change.</summary>
public sealed record P4TriggerFileResult(
    string DepotPath,
    string Action,
    bool Ok,
    string? Code,
    string? Message,
    int? PreviousHeadBytes = null);

/// <summary>Report of one trigger run: file results plus the exact lines printed for Perforce.</summary>
public sealed record P4TriggerReport(
    string Change,
    IReadOnlyList<P4TriggerFileResult> Files,
    IReadOnlyList<string> OutputLines,
    string? TopLevelError = null)
{
    public int ExitCode => TopLevelError is not null || Files.Any(static file => !file.Ok) ? 1 : 0;
}

/// <summary>
/// Perforce <c>change-content</c> trigger: validates every project file of a submitted change by
/// printing the pending revision, decoding and lifting it through the registered adapter and
/// checking parse success, structural integrity (unique ids, parent symmetry, references) and the
/// plugin state blob cap. A non-zero exit rejects the submit.
/// </summary>
public sealed class P4TriggerService
{
    private readonly PerforceClient _client;
    private readonly AdapterRegistry _registry;
    private readonly long _maxStateBytes;

    public P4TriggerService(
        PerforceClient client,
        AdapterRegistry? registry = null,
        long maxStateBytes = long.MaxValue)
    {
        _client = client ?? throw new ArgumentNullException(nameof(client));
        _registry = registry ?? AdapterRegistry.CreateDefault();
        _maxStateBytes = maxStateBytes;
    }

    public async Task<P4TriggerReport> RunChangeContentAsync(
        string change,
        P4TriggerOptions? options,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(change);
        options ??= new P4TriggerOptions();
        var lines = new List<string>();
        var describe = await _client.DescribeAsync(change, cancellationToken).ConfigureAwait(false);
        if (!describe.Succeeded)
        {
            var detail = string.IsNullOrWhiteSpace(describe.StdErr)
                ? $"p4 describe -s {change} failed"
                : describe.StdErr.Trim();
            lines.Add("DAWMERGE: internal error: " + detail);
            return new P4TriggerReport(change, [], lines, detail);
        }

        var results = new List<P4TriggerFileResult>();
        foreach (var file in describe.Files)
        {
            if (!IsProjectFile(file.DepotFile) || !MatchesInclude(file.DepotFile, options.IncludeGlobs))
            {
                continue;
            }

            var result = await CheckFileAsync(file, change, cancellationToken).ConfigureAwait(false);
            results.Add(result);
            lines.Add(result.Ok
                ? $"DAWMERGE: {result.DepotPath}: OK"
                : $"DAWMERGE: {result.DepotPath}: FAILED: {result.Code} {result.Message}");
        }

        return new P4TriggerReport(change, results, lines);
    }

    private async Task<P4TriggerFileResult> CheckFileAsync(
        P4DescribeFile file,
        string change,
        CancellationToken cancellationToken)
    {
        var spec = file.DepotFile + "@=" + change;
        var print = await _client.PrintAsync(spec, cancellationToken).ConfigureAwait(false);
        if (!print.Succeeded)
        {
            var detail = string.IsNullOrWhiteSpace(print.StdErr)
                ? $"p4 print -q {spec} failed"
                : print.StdErr.Trim();
            return new P4TriggerFileResult(file.DepotFile, file.Action, false, "print-failed", detail);
        }

        var fileName = Path.GetFileName(file.DepotFile);
        var adapter = _registry.Resolve(print.Bytes, fileName);
        if (adapter is null)
        {
            return new P4TriggerFileResult(
                file.DepotFile,
                file.Action,
                false,
                "parse-failed",
                "content does not match the adapter for this extension");
        }

        ProjectGraph graph;
        try
        {
            var document = adapter.Codec.Decode(print.Bytes, fileName);
            graph = adapter.Lift(document, LiftOptions.Default, cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return new P4TriggerFileResult(file.DepotFile, file.Action, false, "parse-failed", exception.Message);
        }

        var problem = CheckGraph(graph);
        if (problem is not null)
        {
            return new P4TriggerFileResult(file.DepotFile, file.Action, false, "integrity-failed", problem);
        }

        var head = await _client.PrintAsync(file.DepotFile + "#head", cancellationToken).ConfigureAwait(false);
        var previousBytes = head.Succeeded ? head.Bytes.Length : (int?)null;
        return new P4TriggerFileResult(file.DepotFile, file.Action, true, null, null, previousBytes);
    }

    private string? CheckGraph(ProjectGraph graph)
    {
        var report = ReferenceIntegrityChecker.Check(graph.Entities, graph.ExternalReferences, graph.RootId);
        if (!report.IsClean)
        {
            var violation = report.Violations[0];
            return violation.Code + ": " + violation.Message;
        }

        if (_maxStateBytes <= 0)
        {
            return null;
        }

        foreach (var (_, fieldName, value) in graph.EnumerateFields())
        {
            if (value is BlobFieldValue blob && blob.Length > _maxStateBytes)
            {
                return $"blob '{fieldName}' is {blob.Length} bytes, above the {_maxStateBytes}-byte cap";
            }
        }

        return null;
    }

    private bool IsProjectFile(string depotPath)
    {
        var extension = Path.GetExtension(depotPath);
        if (string.IsNullOrEmpty(extension))
        {
            return false;
        }

        foreach (var adapter in _registry.Adapters)
        {
            foreach (var candidate in adapter.Codec.Extensions)
            {
                if (string.Equals(candidate, extension, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static bool MatchesInclude(string depotPath, IReadOnlyList<string>? globs)
    {
        if (globs is null || globs.Count == 0)
        {
            return true;
        }

        var fileName = Path.GetFileName(depotPath);
        foreach (var glob in globs)
        {
            if (WildcardMatch(glob, depotPath) || WildcardMatch(glob, fileName))
            {
                return true;
            }
        }

        return false;
    }

    private static bool WildcardMatch(string pattern, string value)
    {
        var patternIndex = 0;
        var valueIndex = 0;
        var starIndex = -1;
        var starValueIndex = 0;
        while (valueIndex < value.Length)
        {
            if (patternIndex < pattern.Length
                && (pattern[patternIndex] == '?'
                    || char.ToUpperInvariant(pattern[patternIndex]) == char.ToUpperInvariant(value[valueIndex])))
            {
                patternIndex++;
                valueIndex++;
            }
            else if (patternIndex < pattern.Length && pattern[patternIndex] == '*')
            {
                starIndex = patternIndex++;
                starValueIndex = valueIndex;
            }
            else if (starIndex >= 0)
            {
                patternIndex = starIndex + 1;
                valueIndex = ++starValueIndex;
            }
            else
            {
                return false;
            }
        }

        while (patternIndex < pattern.Length && pattern[patternIndex] == '*')
        {
            patternIndex++;
        }

        return patternIndex == pattern.Length;
    }
}
