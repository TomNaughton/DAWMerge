using ConflictResolutionEngine.Audio.Stems;
using ConflictResolutionEngine.Core.Config;
using ConflictResolutionEngine.Core.Conflicts;
using ConflictResolutionEngine.Core.Merge;
using ConflictResolutionEngine.Core.Model;

namespace ConflictResolutionEngine.Engine;

/// <summary>
/// Turns a merge result into the acoustic verification scopes the audio evidence is collected
/// for: one scope per conflict that needs an audible check, one per auto-resolution that touched
/// an audible field. Conflicts without a track become session scopes over every timeline track;
/// a merge without a timeline projection yields <c>ScopeUnresolved</c> and no scopes, and the
/// configured <see cref="AudioConfig.MaxScopes"/> cap turns extras into a <c>ScopeLimit</c>
/// finding.
/// </summary>
public static class VerificationScopeBuilder
{
    public const string SessionScopeId = "session";
    public const string AutoResolutionScopePrefix = "A-";
    public const int ScopeIdHexLength = 10;

    public static ScopeBuildResult Build(
        MergeResult? result,
        TimelineProjection? oursTimeline,
        TimelineProjection? mergedTimeline,
        StemManifest stems,
        AudioConfig config,
        string projectPath)
    {
        ArgumentNullException.ThrowIfNull(stems);
        ArgumentNullException.ThrowIfNull(config);
        ArgumentException.ThrowIfNullOrEmpty(projectPath);
        var findings = new List<VerificationFinding>();
        if (result is null)
        {
            return new ScopeBuildResult([], findings);
        }

        var timeline = mergedTimeline ?? oursTimeline;
        if (timeline is null)
        {
            findings.Add(new VerificationFinding(
                VerificationFindingCodes.ScopeUnresolved,
                "No timeline projection is available for this format; audio checks are skipped for every conflict.",
                VerificationSeverity.Warning));
            return new ScopeBuildResult([], findings);
        }

        var pad = Math.Max(0.0, config.ScopePaddingSeconds);
        var maxScopes = Math.Max(1, config.MaxScopes);
        var allTracks = timeline.Tracks.Select(static track => track.Id).ToList();
        var length = Math.Max(0.0, timeline.LengthSeconds);
        var scopes = new List<VerificationScope>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var skipped = 0;
        foreach (var conflict in result.Conflicts)
        {
            if (conflict.AcousticScope is { RequiresAudibleCheck: false } || !seen.Add(conflict.Id))
            {
                continue;
            }

            if (scopes.Count >= maxScopes)
            {
                skipped++;
                continue;
            }

            var derived = Derive(result, conflict.Entity);
            var trackIds = conflict.AcousticScope is { TrackIds.Count: > 0 } explicitTracks
                ? explicitTracks.TrackIds
                : derived.TrackIds;
            var hasWindow = conflict.AcousticScope is { } explicitWindow
                && explicitWindow.EndSeconds > explicitWindow.StartSeconds;
            scopes.Add(CreateScope(
                conflict.Id,
                conflict.Id,
                trackIds,
                allTracks,
                hasWindow ? conflict.AcousticScope!.StartSeconds : derived.StartSeconds,
                hasWindow ? conflict.AcousticScope!.EndSeconds : derived.EndSeconds,
                length,
                pad,
                stems,
                projectPath,
                timeline));
        }

        foreach (var auto in result.AutoResolutions)
        {
            if (!TouchesAudibleField(auto.Field))
            {
                continue;
            }

            var scopeId = AutoResolutionScopeId(auto);
            if (!seen.Add(scopeId))
            {
                continue;
            }

            if (scopes.Count >= maxScopes)
            {
                skipped++;
                continue;
            }

            var derived = Derive(result, auto.Entity);
            scopes.Add(CreateScope(
                scopeId,
                null,
                derived.TrackIds,
                allTracks,
                derived.StartSeconds,
                derived.EndSeconds,
                length,
                pad,
                stems,
                projectPath,
                timeline));
        }

        if (skipped > 0)
        {
            findings.Add(new VerificationFinding(
                VerificationFindingCodes.ScopeLimit,
                $"{skipped} additional scope(s) were skipped: the verification scope cap of {maxScopes} was reached.",
                VerificationSeverity.Warning));
        }

        return new ScopeBuildResult(scopes, findings);
    }

    /// <summary>True when an auto-resolution touched a field a listener can hear.</summary>
    public static bool TouchesAudibleField(string? field)
    {
        return field is null || MergeConflictFactory.IsAudibleField(field);
    }

    /// <summary>Deterministic scope id of one auto-resolution: <c>A-</c> plus ten hex digits.</summary>
    public static string AutoResolutionScopeId(AutoResolution auto)
    {
        ArgumentNullException.ThrowIfNull(auto);
        var material = string.Concat(auto.RuleId, "|", auto.Entity.ToString(), "|", auto.Field ?? string.Empty);
        return AutoResolutionScopePrefix + ContentHash.OfString(material).ShortHex[..ScopeIdHexLength];
    }

    private static VerificationScope CreateScope(
        string scopeId,
        string? conflictId,
        IReadOnlyList<EntityId> trackIds,
        IReadOnlyList<EntityId> allTracks,
        double? startSeconds,
        double? endSeconds,
        double length,
        double pad,
        StemManifest stems,
        string projectPath,
        TimelineProjection timeline)
    {
        var tracks = trackIds.Count > 0 ? trackIds : allTracks;
        var start = startSeconds ?? 0.0;
        var resolvedEnd = endSeconds;
        if (startSeconds is null && endSeconds is null)
        {
            // Without an explicit clip window, a region stem covering the tracks may name one.
            var region = NewestRegionStem(stems, projectPath, tracks);
            if (region is not null)
            {
                start = region.StartSeconds;
                resolvedEnd = region.StartSeconds + region.DurationSeconds;
            }
        }

        var end = resolvedEnd ?? length;
        if (end <= start)
        {
            end = length;
        }

        var windowStart = Math.Max(0.0, start - pad);
        var windowEnd = end + pad;
        if (length > 0.0)
        {
            windowEnd = Math.Min(windowEnd, length);
        }

        if (windowEnd < windowStart)
        {
            windowEnd = windowStart;
        }

        var kind = conflictId is null ? VerificationScopeKind.AutoResolved : VerificationScopeKind.Conflict;
        if (trackIds.Count == 0 && conflictId is not null)
        {
            // A conflict without a track belongs to the whole session; its scope covers every track.
            kind = VerificationScopeKind.Session;
        }

        return new VerificationScope(
            scopeId,
            conflictId,
            kind,
            tracks,
            TrackLabel(timeline, tracks),
            windowStart,
            windowEnd);
    }

    private static string TrackLabel(TimelineProjection timeline, IReadOnlyList<EntityId> tracks)
    {
        if (tracks.Count == 0)
        {
            return "(session)";
        }

        var names = new List<string>(tracks.Count);
        foreach (var trackId in tracks)
        {
            var name = timeline.Tracks.FirstOrDefault(track => track.Id == trackId)?.Name;
            names.Add(string.IsNullOrEmpty(name) ? trackId.ToString() : name);
        }

        return names.Count <= 2
            ? string.Join(", ", names)
            : string.Join(", ", names.Take(2)) + $" (+{names.Count - 2})";
    }

    private static StemEntry? NewestRegionStem(StemManifest stems, string projectPath, IReadOnlyList<EntityId> tracks)
    {
        StemEntry? best = null;
        foreach (var trackId in tracks)
        {
            var entries = StemLocator.FindAll(
                stems,
                projectPath,
                revision: null,
                trackKey: trackId.ToString(),
                scope: StemScope.Region);
            foreach (var entry in entries)
            {
                if (best is null
                    || entry.RenderedAtUtc > best.RenderedAtUtc
                    || (entry.RenderedAtUtc == best.RenderedAtUtc && string.CompareOrdinal(entry.Id, best.Id) > 0))
                {
                    best = entry;
                }
            }
        }

        return best;
    }

    private static (IReadOnlyList<EntityId> TrackIds, double? StartSeconds, double? EndSeconds) Derive(
        MergeResult result,
        EntityId entity)
    {
        foreach (var graph in new[] { result.Merged, result.Ours, result.Theirs, result.Base })
        {
            if (!graph.TryGetEntity(entity, out var found) || found is null)
            {
                continue;
            }

            var window = ClipWindow(graph, entity);
            return (TrackAncestors(graph, entity), window.Start, window.End);
        }

        return ([], null, null);
    }

    private static List<EntityId> TrackAncestors(ProjectGraph graph, EntityId entity)
    {
        var tracks = new List<EntityId>();
        foreach (var segment in graph.PathOf(entity).Segments)
        {
            if (segment.Kind == EntityKind.Track && !tracks.Contains(segment))
            {
                tracks.Add(segment);
            }
        }

        if (tracks.Count == 0
            && graph.TryGetEntity(entity, out var self)
            && self is not null
            && self.Kind == EntityKind.Track)
        {
            tracks.Add(entity);
        }

        return tracks;
    }

    private static (double? Start, double? End) ClipWindow(ProjectGraph graph, EntityId entity)
    {
        var segments = graph.PathOf(entity).Segments;
        for (var index = segments.Count - 1; index >= 0; index--)
        {
            if (!graph.TryGetEntity(segments[index], out var candidate) || candidate is null)
            {
                continue;
            }

            if (candidate.Fields.TryGetValue("clip.start", out var startValue)
                && candidate.Fields.TryGetValue("clip.end", out var endValue)
                && startValue is NumberFieldValue startNumber
                && endValue is NumberFieldValue endNumber)
            {
                return (startNumber.Value, endNumber.Value);
            }
        }

        return (null, null);
    }
}