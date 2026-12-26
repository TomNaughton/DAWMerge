using ConflictResolutionEngine.Audio.Wav;

namespace ConflictResolutionEngine.Audio.Render;

/// <summary>Machine-readable reasons a media source could not be resolved.</summary>
public static class MediaReasons
{
    public const string Ok = "ok";
    public const string Missing = "media-missing";
    public const string Unreadable = "media-unreadable";
    public const string OutsideRoot = "media-outside-root";
    public const string UnsupportedSource = "media-unsupported-source";
}

/// <summary>
/// Outcome of resolving one media source: the decoded buffer on success, otherwise the reason.
/// <see cref="Resolved"/> is the single truth callers branch on; <see cref="Buffer"/> is never set
/// unless <see cref="Resolved"/>.
/// </summary>
public sealed record ResolvedMedia(AudioBuffer? Buffer, bool Resolved, string Reason)
{
    public static ResolvedMedia Success(AudioBuffer buffer)
    {
        ArgumentNullException.ThrowIfNull(buffer);
        return new ResolvedMedia(buffer, Resolved: true, MediaReasons.Ok);
    }

    public static ResolvedMedia Failure(string reason)
    {
        ArgumentException.ThrowIfNullOrEmpty(reason);
        return new ResolvedMedia(null, Resolved: false, reason);
    }
}

/// <summary>
/// Resolves a timeline clip's source string (a project-relative path or a <c>zip:</c> entry) to
/// decoded audio. Implementations cache per instance and return <c>null</c> for source schemes they
/// do not handle; a handled but unresolvable source returns a failed <see cref="ResolvedMedia"/>.
/// </summary>
public interface IMediaResolver
{
    ResolvedMedia? Resolve(string source);
}
