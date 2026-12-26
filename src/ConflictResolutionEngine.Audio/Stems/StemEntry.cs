using System.Globalization;
using System.Text.Json.Serialization;
using ConflictResolutionEngine.Audio.Wav;
using ConflictResolutionEngine.Core.Model;

namespace ConflictResolutionEngine.Audio.Stems;

/// <summary>What a stem covers: a whole track, a bus, the master sum, or an explicit region.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<StemScope>))]
public enum StemScope
{
    [JsonStringEnumMemberName("track")]
    Track,

    [JsonStringEnumMemberName("bus")]
    Bus,

    [JsonStringEnumMemberName("master")]
    Master,

    [JsonStringEnumMemberName("region")]
    Region,
}

/// <summary>Token helpers for <see cref="StemScope"/>.</summary>
public static class StemScopes
{
    private static readonly StemScope[] All = [StemScope.Track, StemScope.Bus, StemScope.Master, StemScope.Region];

    public static IReadOnlyList<StemScope> Values => All;

    public static string ToToken(this StemScope scope)
    {
        return scope switch
        {
            StemScope.Track => "track",
            StemScope.Bus => "bus",
            StemScope.Master => "master",
            StemScope.Region => "region",
            _ => throw new ArgumentOutOfRangeException(nameof(scope), scope, "Unknown stem scope."),
        };
    }

    public static bool TryParse(string? text, out StemScope scope)
    {
        scope = StemScope.Track;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        foreach (var candidate in All)
        {
            if (string.Equals(candidate.ToToken(), text.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                scope = candidate;
                return true;
            }
        }

        return false;
    }
}

/// <summary>The WAV layout of a stored stem: sample rate, channels, bit depth and encoding.</summary>
public sealed record StemFormat(int SampleRate, int Channels, int BitsPerSample, string Encoding)
{
    public static StemFormat FromWavFormat(WavFormat format)
    {
        ArgumentNullException.ThrowIfNull(format);
        var encoding = format.Encoding switch
        {
            WavEncoding.Pcm => "pcm",
            WavEncoding.IeeeFloat => "float",
            _ => format.Encoding.ToString().ToLowerInvariant(),
        };
        return new StemFormat(format.SampleRate, format.Channels, format.BitsPerSample, encoding);
    }

    /// <summary>True when two formats describe the same sample rate and channel count.</summary>
    public bool IsLayoutCompatibleWith(StemFormat other)
    {
        ArgumentNullException.ThrowIfNull(other);
        return SampleRate == other.SampleRate && Channels == other.Channels;
    }

    public override string ToString()
    {
        return string.Create(
            CultureInfo.InvariantCulture,
            $"{Encoding} {BitsPerSample}-bit {SampleRate} Hz {Channels} ch");
    }
}

/// <summary>
/// Manifest record of one rendered stem. <see cref="ProjectRevision"/> is the hash of the project
/// file bytes the stem was rendered from; <see cref="BlobFile"/> is the file name inside the blob
/// directory and <see cref="BlobHash"/> the SHA-256 of the stored WAV bytes.
/// </summary>
public sealed record StemEntry
{
    public string Id { get; init; } = string.Empty;

    /// <summary>Repository-relative project path with <c>/</c> separators.</summary>
    public string ProjectPath { get; init; } = string.Empty;

    public ContentHash ProjectRevision { get; init; }

    /// <summary>Track identity in the lifted graph (<c>EntityId.ToString()</c>).</summary>
    public string TrackKey { get; init; } = string.Empty;

    public string TrackName { get; init; } = string.Empty;

    public StemScope Scope { get; init; } = StemScope.Track;

    public double StartSeconds { get; init; }

    public double DurationSeconds { get; init; }

    public StemFormat Format { get; init; } = new(48000, 2, 24, "pcm");

    public string BlobFile { get; init; } = string.Empty;

    public ContentHash BlobHash { get; init; }

    public string Renderer { get; init; } = string.Empty;

    public string ToolVersion { get; init; } = string.Empty;

    public DateTimeOffset RenderedAtUtc { get; init; }

    public string? StateId { get; init; }
}
