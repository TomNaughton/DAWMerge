namespace ConflictResolutionEngine.Core.Model;

public enum TimelineContentKind
{
    Audio,
    Midi,
}

/// <summary>
/// One clip on the format-independent timeline. <see cref="SourceOffsetSeconds"/> is where playback
/// starts inside the media file, <see cref="Gain"/> is the linear clip gain and the fade fields are
/// linear ramps at the clip edges — the exact subset the preview renderer can reproduce.
/// </summary>
public sealed record TimelineClip(
    EntityId Id,
    string? Name,
    TimelineContentKind Kind,
    double StartSeconds,
    double LengthSeconds,
    bool IsPreviewSupported,
    EntityId? TrackId = null,
    string? PreviewUnsupportedReason = null,
    string? SourceFile = null,
    double SourceOffsetSeconds = 0.0,
    double Gain = 1.0,
    double FadeInSeconds = 0.0,
    double FadeOutSeconds = 0.0);

public sealed record TimelineNote(
    EntityId Id,
    EntityId ClipId,
    int Pitch,
    double StartSeconds,
    double DurationSeconds,
    double Velocity);

/// <summary>
/// One track of the timeline with the mixer values the preview renderer reproduces: linear
/// <see cref="Volume"/>, <see cref="Pan"/> in <c>[-1, 1]</c>, and the mute/solo flags.
/// </summary>
public sealed record TimelineTrack(
    EntityId Id,
    string Name,
    IReadOnlyList<TimelineClip> Clips,
    IReadOnlyList<TimelineNote> Notes,
    double Volume = 1.0,
    double Pan = 0.0,
    bool Mute = false,
    bool Solo = false)
{
    public bool Equals(TimelineTrack? other)
    {
        if (other is null)
        {
            return false;
        }

        if (ReferenceEquals(this, other))
        {
            return true;
        }

        return Id == other.Id
            && string.Equals(Name, other.Name, StringComparison.Ordinal)
            && Volume.Equals(other.Volume)
            && Pan.Equals(other.Pan)
            && Mute == other.Mute
            && Solo == other.Solo
            && SequenceEquals(Clips, other.Clips)
            && SequenceEquals(Notes, other.Notes);
    }

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(Id);
        hash.Add(Name, StringComparer.Ordinal);
        hash.Add(Volume);
        hash.Add(Pan);
        hash.Add(Mute);
        hash.Add(Solo);
        foreach (var clip in Clips)
        {
            hash.Add(clip);
        }

        foreach (var note in Notes)
        {
            hash.Add(note);
        }

        return hash.ToHashCode();
    }

    internal static bool SequenceEquals<T>(IReadOnlyList<T> left, IReadOnlyList<T> right)
    {
        if (ReferenceEquals(left, right))
        {
            return true;
        }

        if (left.Count != right.Count)
        {
            return false;
        }

        for (var index = 0; index < left.Count; index++)
        {
            if (!EqualityComparer<T>.Default.Equals(left[index], right[index]))
            {
                return false;
            }
        }

        return true;
    }
}

/// <summary>
/// Format-independent timeline projection used by reports and preview rendering.
/// </summary>
public sealed record TimelineProjection(
    IReadOnlyList<TimelineTrack> Tracks,
    double LengthSeconds,
    string? PreviewUnsupportedReason = null)
{
    public bool IsPreviewSupported => PreviewUnsupportedReason is null
        && Tracks.All(static track => track.Clips.All(static clip => clip.IsPreviewSupported));

    public bool Equals(TimelineProjection? other)
    {
        if (other is null)
        {
            return false;
        }

        if (ReferenceEquals(this, other))
        {
            return true;
        }

        return LengthSeconds.Equals(other.LengthSeconds)
            && string.Equals(PreviewUnsupportedReason, other.PreviewUnsupportedReason, StringComparison.Ordinal)
            && TimelineTrack.SequenceEquals(Tracks, other.Tracks);
    }

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(LengthSeconds);
        hash.Add(PreviewUnsupportedReason, StringComparer.Ordinal);
        foreach (var track in Tracks)
        {
            hash.Add(track);
        }

        return hash.ToHashCode();
    }
}
