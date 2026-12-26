using ConflictResolutionEngine.Audio.Report;
using ConflictResolutionEngine.Audio.Render;
using ConflictResolutionEngine.Core.Config;
using ConflictResolutionEngine.Core.Conflicts;
using ConflictResolutionEngine.Core.Merge;
using ConflictResolutionEngine.Core.State;

namespace ConflictResolutionEngine.Engine;

/// <summary>
/// Builds and writes the single-file HTML report for a merge state at
/// <c>&lt;stateDir&gt;/&lt;id&gt;/report.html</c>: conflicts come from the state, acoustic scopes
/// from the verification pillar (or none), verdict from the state's verification summary and
/// snippets from <c>&lt;stateDir&gt;/&lt;id&gt;/snippets</c>.
/// </summary>
public sealed class ReportService
{
    public const string ReportFileName = "report.html";
    public const string SnippetsDirectoryName = "snippets";
    public const string DefaultToolVersion = "0.1.0";

    public const string PanApproximationNote =
        "Preview mixes use a linear balance pan approximation (left = 1 − max(0, pan), right = 1 + min(0, pan)); preview renders are approximate and never count as trusted audio evidence.";

    public const string SyntheticNote =
        "Snippets rendered without supplied stems come from the deterministic preview renderer and the synthetic tone synth; they are approximations, not DAW bounces.";

    public const string NoScopesNote =
        "No acoustic verification results are recorded for this state.";

    private readonly ReportConfig _reportConfig;
    private readonly string _toolVersion;
    private readonly Func<DateTimeOffset> _nowUtc;

    public ReportService(
        string repositoryRoot,
        string stateDirectory,
        ReportConfig? reportConfig = null,
        AudioConfig? audioConfig = null,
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
        AudioConfig = audioConfig ?? AudioConfig.Default;
        _reportConfig = reportConfig ?? ReportConfig.Default;
        _toolVersion = toolVersion ?? DefaultToolVersion;
        _nowUtc = nowUtc ?? (() => DateTimeOffset.UtcNow);
    }

    public string RepositoryRoot { get; }

    public string StateDirectory { get; }

    public AudioConfig AudioConfig { get; }

    public string ReportPath(StateId id)
    {
        return Path.Combine(StateDirectory, id.Value, ReportFileName);
    }

    public string SnippetsDirectory(StateId id)
    {
        return Path.Combine(StateDirectory, id.Value, SnippetsDirectoryName);
    }

    /// <summary>
    /// Snippet files stored for a state, sorted by file name. Names follow
    /// <c>&lt;scopeId&gt;-&lt;side&gt;.wav</c>; files that do not parse are ignored.
    /// </summary>
    public IReadOnlyList<ReportSnippet> LoadSnippets(StateId id)
    {
        var directory = SnippetsDirectory(id);
        if (!Directory.Exists(directory))
        {
            return [];
        }

        var files = Directory.GetFiles(directory, "*.wav");
        Array.Sort(files, StringComparer.Ordinal);
        var snippets = new List<ReportSnippet>(files.Length);
        foreach (var file in files)
        {
            var name = Path.GetFileName(file);
            var stem = Path.GetFileNameWithoutExtension(name);
            var separator = stem.LastIndexOf('-');
            if (separator <= 0 || separator == stem.Length - 1)
            {
                continue;
            }

            var sideToken = stem[(separator + 1)..];
            if (!SnippetSides.TryParse(sideToken, out _))
            {
                continue;
            }

            snippets.Add(new ReportSnippet(stem[..separator], sideToken.ToLowerInvariant(), name, File.ReadAllBytes(file)));
        }

        return snippets;
    }

    /// <summary>
    /// Regenerates the report for <paramref name="state"/> and returns its path. Pass
    /// <paramref name="scopes"/> when acoustic verification results exist and
    /// <paramref name="notes"/> for additional free-form notes.
    /// </summary>
    public string WriteReport(
        MergeState state,
        IReadOnlyList<AcousticScopeResult>? scopes = null,
        IReadOnlyList<string>? notes = null,
        HtmlReportOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (string.IsNullOrEmpty(state.Id.Value))
        {
            throw new ArgumentException("Merge state id is required.", nameof(state));
        }

        var includeAudio = _reportConfig.IncludeAudio;
        var snippets = includeAudio ? LoadSnippets(state.Id) : [];
        var effectiveOptions = options ?? new HtmlReportOptions
        {
            EmbedAudio = includeAudio && _reportConfig.EmbedAudioAsDataUri,
            MaxEmbeddedSnippets = _reportConfig.MaxEmbeddedSnippets,
        };
        var model = BuildModel(state, scopes ?? [], notes, snippets.Count > 0);
        var path = ReportPath(state.Id);
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        return HtmlReportWriter.Write(model, snippets, path, effectiveOptions);
    }

    private AcousticReportModel BuildModel(
        MergeState state,
        IReadOnlyList<AcousticScopeResult> scopes,
        IReadOnlyList<string>? notes,
        bool hasSnippets)
    {
        var conflicts = new List<AcousticConflictEntry>(state.Conflicts.Count);
        foreach (var conflict in state.Conflicts)
        {
            conflicts.Add(new AcousticConflictEntry(
                conflict.Id,
                conflict.Kind,
                conflict.Entity.ToString(),
                conflict.Field,
                OptionsForKind(conflict.Kind),
                conflict.ResolutionOptionId ?? conflict.ResolutionAction));
        }

        var modelNotes = new List<string>();
        if (notes is not null)
        {
            modelNotes.AddRange(notes);
        }

        if (scopes.Count == 0)
        {
            modelNotes.Add(NoScopesNote);
        }

        modelNotes.Add(PanApproximationNote);
        if (scopes.Count > 0 || hasSnippets)
        {
            modelNotes.Add(SyntheticNote);
        }

        return new AcousticReportModel
        {
            StateId = state.Id.Value,
            ProjectPath = state.ProjectPath,
            GeneratedAtUtc = _nowUtc(),
            ToolVersion = string.IsNullOrEmpty(state.ToolVersion) ? _toolVersion : state.ToolVersion,
            Verdict = state.Verification?.Verdict,
            Conflicts = conflicts,
            Scopes = scopes,
            Notes = modelNotes,
        };
    }

    private static List<string> OptionsForKind(string kind)
    {
        if (!Enum.TryParse<ConflictKind>(kind, ignoreCase: false, out var parsed))
        {
            return [];
        }

        var options = new List<string>();
        foreach (var option in MergeConflictFactory.OptionsFor(parsed))
        {
            options.Add(option.Id);
        }

        return options;
    }
}
