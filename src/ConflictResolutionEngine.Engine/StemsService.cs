using System.Globalization;
using System.Text;
using ConflictResolutionEngine.Audio.Stems;
using ConflictResolutionEngine.Audio.Wav;
using ConflictResolutionEngine.Core.Abstractions;
using ConflictResolutionEngine.Core.Model;
using ConflictResolutionEngine.Core.State;
using ConflictResolutionEngine.Formats;
using ConflictResolutionEngine.Native.Io;

namespace ConflictResolutionEngine.Engine;

/// <summary>
/// Resolves a project revision token to the hash of the project file bytes at that revision.
/// <c>HEAD</c> needs Git and is injected by the CLI layer (Engine does not reference Vcs); returns
/// <c>null</c> when the revision does not exist.
/// </summary>
public delegate ContentHash? ProjectRevisionResolver(string projectPath, string revision);

/// <summary>Input of <see cref="StemsService.AddStem"/>: one rendered WAV plus the stem's identity.</summary>
public sealed record AddStemRequest(
    string ProjectPath,
    string WavPath,
    StemScope Scope,
    string Track,
    string? Revision = null,
    string? StateId = null,
    string? Renderer = null,
    double? StartSeconds = null,
    double? DurationSeconds = null,
    bool AllowMismatch = false);

/// <summary>The stored stem entry plus any warnings (for example an accepted layout mismatch).</summary>
public sealed record AddStemResult(StemEntry Entry, IReadOnlyList<string> Warnings);

/// <summary>A track as the render plan lists it: display name, entity key and an audio/midi summary.</summary>
public sealed record StemTrackInfo(string Name, string Key, string Kind);

/// <summary>
/// Stem bookkeeping for the <c>dawmerge audio</c> verbs: resolves tracks by name or key against the
/// lifted graph, resolves revisions (<c>&lt;sha256&gt;</c>, <c>HEAD</c> via the injected resolver,
/// <c>merged</c> via the merge state), checks WAV layouts and produces the markdown render plan.
/// </summary>
public sealed class StemsService
{
    public const string DefaultRenderer = "unknown";
    public const string DefaultToolVersion = "0.1.0";

    private readonly AdapterRegistry _registry;
    private readonly ProjectRevisionResolver? _revisionResolver;
    private readonly string _toolVersion;
    private readonly Func<DateTimeOffset> _nowUtc;

    public StemsService(
        string repositoryRoot,
        string stateDirectory,
        AdapterRegistry? registry = null,
        ProjectRevisionResolver? revisionResolver = null,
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
        StateStore = new MergeStateStore(Path.GetFullPath(stateDirectory));
        Store = new StemStore(RepositoryRoot);
        _registry = registry ?? AdapterRegistry.CreateDefault();
        _revisionResolver = revisionResolver;
        _toolVersion = toolVersion ?? DefaultToolVersion;
        _nowUtc = nowUtc ?? (() => DateTimeOffset.UtcNow);
    }

    public string RepositoryRoot { get; }

    public StemStore Store { get; }

    public MergeStateStore StateStore { get; }

    public StemManifest LoadManifest()
    {
        return Store.LoadManifest();
    }

    public IReadOnlyList<StemEntry> ListStems(string? projectPath = null)
    {
        var manifest = Store.LoadManifest();
        if (string.IsNullOrWhiteSpace(projectPath))
        {
            return manifest.Entries;
        }

        return StemLocator.FindAll(manifest, projectPath);
    }

    public StemGcResult Gc(bool dryRun)
    {
        return Store.Gc(dryRun);
    }

    /// <summary>
    /// Resolves the project file, the track (by key or unique case-insensitive name), the revision
    /// and the WAV layout, then stores the stem. Ambiguous track names, layout mismatches and
    /// unknown revisions throw <see cref="InvalidOperationException"/> with the candidates listed.
    /// </summary>
    public AddStemResult AddStem(AddStemRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var fullProjectPath = ResolveProjectFilePath(request.ProjectPath);
        var relativeProjectPath = RelativeProjectPath(fullProjectPath);
        var fileName = Path.GetFileName(fullProjectPath);
        var projectBytes = File.ReadAllBytes(fullProjectPath);
        var (_, graph) = LiftProject(projectBytes, fileName);
        var track = ResolveTrack(graph, request.Track);

        var wavPath = Path.GetFullPath(request.WavPath);
        if (!File.Exists(wavPath))
        {
            throw new FileNotFoundException($"WAV file '{wavPath}' was not found.", wavPath);
        }

        var wavBytes = File.ReadAllBytes(wavPath);
        WavInfo info;
        try
        {
            using var stream = new MemoryStream(wavBytes, writable: false);
            info = WavReader.ReadInfo(stream);
        }
        catch (FormatException exception)
        {
            throw new InvalidOperationException("The stem payload is not a supported WAV file: " + exception.Message, exception);
        }

        var stateId = ResolveStateId(request.StateId);
        var revision = ResolveRevision(relativeProjectPath, projectBytes, request.Revision, stateId);
        var start = request.StartSeconds ?? 0.0;
        var duration = request.DurationSeconds ?? info.FrameCount / (double)info.SampleRate;
        if (start < 0.0)
        {
            throw new InvalidOperationException("--start must not be negative.");
        }

        if (duration <= 0.0)
        {
            throw new InvalidOperationException("--duration must be positive.");
        }

        var format = StemFormat.FromWavFormat(info.Format);
        var warnings = new List<string>();
        CheckLayout(format, relativeProjectPath, request.AllowMismatch, warnings);
        var trackKey = track.Id.ToString();
        var entry = new StemEntry
        {
            Id = StemKey.Compute(relativeProjectPath, revision, trackKey, request.Scope, start, duration),
            ProjectPath = relativeProjectPath,
            ProjectRevision = revision,
            TrackKey = trackKey,
            TrackName = track.Name ?? string.Empty,
            Scope = request.Scope,
            StartSeconds = start,
            DurationSeconds = duration,
            Renderer = string.IsNullOrWhiteSpace(request.Renderer) ? DefaultRenderer : request.Renderer,
            ToolVersion = _toolVersion,
            RenderedAtUtc = _nowUtc(),
            StateId = stateId?.Value,
        };
        var stored = Store.Add(wavBytes, entry);
        return new AddStemResult(stored, warnings);
    }

    /// <summary>
    /// Markdown stem render plan: the project's tracks (name, key, kind), the conflict regions per
    /// track when a merge state is supplied, and copy-ready <c>dawmerge audio add-stem</c> commands.
    /// </summary>
    public string BuildRenderPlan(string projectPath, string? stateIdText = null)
    {
        var fullProjectPath = ResolveProjectFilePath(projectPath);
        var relativeProjectPath = RelativeProjectPath(fullProjectPath);
        var fileName = Path.GetFileName(fullProjectPath);
        var projectBytes = File.ReadAllBytes(fullProjectPath);
        var (adapter, graph) = LiftProject(projectBytes, fileName);
        var timeline = adapter.ProjectTimeline(graph, CancellationToken.None);
        MergeState? state = null;
        if (!string.IsNullOrWhiteSpace(stateIdText))
        {
            if (!StateId.TryParse(stateIdText, out var parsed))
            {
                throw new InvalidOperationException($"Invalid merge state id '{stateIdText}'.");
            }

            state = StateStore.Load(parsed);
        }

        var tracks = CollectTracks(graph, timeline);
        var builder = new StringBuilder();
        builder.Append("# Stem render plan — ").Append(EscapeInline(relativeProjectPath)).Append("\n\n");
        builder.Append("- project: `").Append(relativeProjectPath).Append("`\n");
        builder.Append("- revision: `").Append(ContentHash.Of(projectBytes)).Append("` (working tree)\n");
        builder.Append("- state: ").Append(state is null ? "(none)" : "`" + state.Id.Value + "`").Append("\n\n");
        builder.Append("## Tracks\n\n");
        if (tracks.Count == 0)
        {
            builder.Append("_No tracks found in the lifted graph._\n\n");
        }
        else
        {
            builder.Append("| Track | Key | Kind |\n| --- | --- | --- |\n");
            foreach (var track in tracks)
            {
                builder.Append("| ").Append(EscapeCell(track.Name)).Append(" | `").Append(track.Key)
                    .Append("` | ").Append(track.Kind).Append(" |\n");
            }

            builder.Append('\n');
        }

        if (state is not null)
        {
            AppendConflictRegions(builder, graph, tracks, state);
        }

        builder.Append("## Commands\n\n```text\n");
        foreach (var track in tracks)
        {
            builder.Append(string.Create(
                CultureInfo.InvariantCulture,
                $"dawmerge audio add-stem --project {Quote(relativeProjectPath)} --track {Quote(track.Key)} --scope track --file <{Slug(track.Name)}.wav>\n"));
        }

        builder.Append("```\n");
        return builder.ToString();
    }

    /// <summary>Writes the render plan markdown to <paramref name="path"/> atomically and returns the path.</summary>
    public string WriteRenderPlan(string projectPath, string? stateIdText, string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        var markdown = BuildRenderPlan(projectPath, stateIdText);
        var fullPath = Path.GetFullPath(path);
        var directory = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        AtomicFile.WriteAllText(fullPath, markdown);
        return fullPath;
    }

    private (IProjectAdapter Adapter, ProjectGraph Graph) LiftProject(byte[] projectBytes, string fileName)
    {
        var adapter = _registry.Resolve(projectBytes, fileName)
            ?? throw new InvalidOperationException($"No adapter can handle '{fileName}'.");
        var document = adapter.Codec.Decode(projectBytes, fileName);
        var graph = adapter.Lift(document, LiftOptions.Default, CancellationToken.None);
        return (adapter, graph);
    }

    private string ResolveProjectFilePath(string projectPath)
    {
        ArgumentException.ThrowIfNullOrEmpty(projectPath);
        var candidate = Path.IsPathRooted(projectPath) ? projectPath : Path.Combine(RepositoryRoot, projectPath);
        var fullPath = Path.GetFullPath(candidate);
        if (!File.Exists(fullPath))
        {
            throw new FileNotFoundException($"Project file '{fullPath}' was not found.", fullPath);
        }

        return fullPath;
    }

    private string RelativeProjectPath(string fullProjectPath)
    {
        var relative = Path.GetRelativePath(RepositoryRoot, fullProjectPath);
        if (relative.StartsWith("..", StringComparison.Ordinal) || Path.IsPathRooted(relative))
        {
            throw new InvalidOperationException(
                $"Project '{fullProjectPath}' is outside the repository root '{RepositoryRoot}'.");
        }

        return relative.Replace('\\', '/');
    }

    private static ProjectEntity ResolveTrack(ProjectGraph graph, string trackSelector)
    {
        ArgumentException.ThrowIfNullOrEmpty(trackSelector);
        var tracks = new List<ProjectEntity>();
        foreach (var entity in graph.Descendants(graph.RootId))
        {
            if (entity.Kind == EntityKind.Track)
            {
                tracks.Add(entity);
            }
        }

        foreach (var track in tracks)
        {
            if (string.Equals(track.Id.ToString(), trackSelector, StringComparison.OrdinalIgnoreCase))
            {
                return track;
            }
        }

        var byName = new List<ProjectEntity>();
        foreach (var track in tracks)
        {
            if (string.Equals(track.Name ?? string.Empty, trackSelector, StringComparison.OrdinalIgnoreCase))
            {
                byName.Add(track);
            }
        }

        if (byName.Count == 1)
        {
            return byName[0];
        }

        if (byName.Count > 1)
        {
            var candidates = string.Join(", ", byName.Select(static track => track.Id.ToString()));
            throw new InvalidOperationException(
                $"Track name '{trackSelector}' is ambiguous. Candidate keys: {candidates}.");
        }

        var available = string.Join(", ", tracks.Select(static track => $"{track.Name ?? "(unnamed)"} [{track.Id}]"));
        throw new InvalidOperationException(
            $"Track '{trackSelector}' was not found. Available tracks: {(available.Length == 0 ? "(none)" : available)}.");
    }

    private StateId? ResolveStateId(string? stateIdText)
    {
        if (string.IsNullOrWhiteSpace(stateIdText))
        {
            return null;
        }

        if (!StateId.TryParse(stateIdText, out var stateId))
        {
            throw new InvalidOperationException($"Invalid merge state id '{stateIdText}'.");
        }

        if (!StateStore.TryLoad(stateId, out _))
        {
            throw new FileNotFoundException(
                $"Merge state '{stateId}' was not found under '{StateStore.StateDirectory}'.",
                StateStore.StatePath(stateId));
        }

        return stateId;
    }

    private ContentHash ResolveRevision(
        string relativeProjectPath,
        byte[] projectBytes,
        string? revision,
        StateId? stateId)
    {
        var token = revision?.Trim();
        if (string.IsNullOrEmpty(token) || string.Equals(token, "worktree", StringComparison.OrdinalIgnoreCase))
        {
            return ContentHash.Of(projectBytes);
        }

        if (string.Equals(token, "HEAD", StringComparison.OrdinalIgnoreCase))
        {
            if (_revisionResolver is null)
            {
                throw new InvalidOperationException("Resolving revision 'HEAD' requires a Git repository and a revision resolver.");
            }

            return _revisionResolver(relativeProjectPath, "HEAD")
                ?? throw new InvalidOperationException(
                    $"Revision 'HEAD' of '{relativeProjectPath}' was not found in Git history.");
        }

        if (string.Equals(token, "merged", StringComparison.OrdinalIgnoreCase))
        {
            if (stateId is null)
            {
                throw new InvalidOperationException("Revision 'merged' requires --state <id>.");
            }

            var state = StateStore.Load(stateId.Value);
            return (state.FinalMergedHash ?? state.PartialMergedHash)
                ?? throw new InvalidOperationException(
                    $"Merge state '{stateId.Value.Value}' has no merged hash yet; apply the merge first.");
        }

        if (ContentHash.TryParseHex(token, out var hash))
        {
            return hash;
        }

        throw new InvalidOperationException($"Revision '{token}' is not a sha256 hash, 'HEAD' or 'merged'.");
    }

    private void CheckLayout(StemFormat format, string relativeProjectPath, bool allowMismatch, List<string> warnings)
    {
        foreach (var existing in Store.LoadManifest().Entries)
        {
            if (!string.Equals(StemLocator.Normalize(existing.ProjectPath), relativeProjectPath, StringComparison.Ordinal)
                || existing.Format.IsLayoutCompatibleWith(format))
            {
                continue;
            }

            var message = $"WAV layout {format} differs from existing stem '{existing.Id}' ({existing.Format}).";
            if (!allowMismatch)
            {
                throw new InvalidOperationException(message + " Pass --allow-mismatch to store it anyway.");
            }

            warnings.Add(message);
            return;
        }
    }

    private static List<StemTrackInfo> CollectTracks(ProjectGraph graph, TimelineProjection? timeline)
    {
        var tracks = new List<StemTrackInfo>();
        foreach (var entity in graph.Descendants(graph.RootId))
        {
            if (entity.Kind == EntityKind.Track)
            {
                tracks.Add(new StemTrackInfo(entity.Name ?? string.Empty, entity.Id.ToString(), TrackKind(entity.Id, timeline)));
            }
        }

        return tracks;
    }

    private static string TrackKind(EntityId trackId, TimelineProjection? timeline)
    {
        if (timeline is null)
        {
            return "track";
        }

        foreach (var track in timeline.Tracks)
        {
            if (track.Id != trackId)
            {
                continue;
            }

            var hasAudio = false;
            var hasMidi = false;
            foreach (var clip in track.Clips)
            {
                if (clip.Kind == TimelineContentKind.Audio)
                {
                    hasAudio = true;
                }
                else
                {
                    hasMidi = true;
                }
            }

            return (hasAudio, hasMidi) switch
            {
                (true, true) => "audio+midi",
                (true, false) => "audio",
                (false, true) => "midi",
                (false, false) => "empty",
            };
        }

        return "track";
    }

    private static void AppendConflictRegions(
        StringBuilder builder,
        ProjectGraph graph,
        IReadOnlyList<StemTrackInfo> tracks,
        MergeState state)
    {
        builder.Append("## Conflict regions\n\n");
        if (state.Conflicts.Count == 0)
        {
            builder.Append("_No conflicts recorded for state `").Append(state.Id.Value).Append("`._\n\n");
            return;
        }

        var byTrack = new Dictionary<string, List<ConflictStateRecord>>(StringComparer.Ordinal);
        foreach (var conflict in state.Conflicts)
        {
            var owner = FindOwningTrack(graph, conflict.Entity) ?? "-";
            if (!byTrack.TryGetValue(owner, out var list))
            {
                list = [];
                byTrack.Add(owner, list);
            }

            list.Add(conflict);
        }

        foreach (var track in tracks)
        {
            if (!byTrack.TryGetValue(track.Key, out var conflicts))
            {
                continue;
            }

            AppendConflictList(builder, track.Name.Length == 0 ? "(unnamed)" : track.Name, "`" + track.Key + "`", conflicts);
        }

        if (byTrack.TryGetValue("-", out var orphans))
        {
            AppendConflictList(builder, "Unmapped", "not found in the current graph", orphans);
        }
    }

    private static void AppendConflictList(
        StringBuilder builder,
        string title,
        string keyLabel,
        IReadOnlyList<ConflictStateRecord> conflicts)
    {
        builder.Append("### ").Append(EscapeInline(title)).Append(" — ").Append(keyLabel).Append("\n\n");
        foreach (var conflict in conflicts)
        {
            builder.Append("- `").Append(conflict.Id).Append("` ").Append(conflict.Kind);
            if (conflict.Field is { Length: > 0 } field)
            {
                builder.Append(" on `").Append(field).Append('`');
            }

            builder.Append(conflict.ResolutionOptionId is { Length: > 0 } option
                ? " (resolved: " + option + ")"
                : " (unresolved)");
            builder.Append('\n');
        }

        builder.Append('\n');
    }

    private static string? FindOwningTrack(ProjectGraph graph, EntityId entity)
    {
        if (entity.IsNone || !graph.TryGetEntity(entity, out var current) || current is null)
        {
            return null;
        }

        while (current is not null)
        {
            if (current.Kind == EntityKind.Track)
            {
                return current.Id.ToString();
            }

            current = current.Parent is { } parentId && graph.TryGetEntity(parentId, out var parent) ? parent : null;
        }

        return null;
    }

    private static string EscapeInline(string text)
    {
        return text.Replace('\n', ' ').Replace('\r', ' ');
    }

    private static string EscapeCell(string text)
    {
        var label = text.Length == 0 ? "(unnamed)" : text;
        return EscapeInline(label).Replace("|", "\\|", StringComparison.Ordinal);
    }

    private static string Quote(string text)
    {
        return "\"" + text + "\"";
    }

    private static string Slug(string text)
    {
        var builder = new StringBuilder(text.Length);
        foreach (var character in text)
        {
            if (char.IsAsciiLetterOrDigit(character))
            {
                builder.Append(char.ToLowerInvariant(character));
            }
            else if (builder.Length > 0 && builder[^1] != '-')
            {
                builder.Append('-');
            }
        }

        var slug = builder.ToString().Trim('-');
        return slug.Length == 0 ? "track" : slug;
    }
}
