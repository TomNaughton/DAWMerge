using ConflictResolutionEngine.Audio.Wav;
using ConflictResolutionEngine.Core.Model;
using ConflictResolutionEngine.Native.Io;

namespace ConflictResolutionEngine.Audio.Render;

/// <summary>Sides a snippet can play. <see cref="Delta"/> is the aligned <c>ours − theirs</c> difference.</summary>
public enum SnippetSide
{
    Base,
    Ours,
    Theirs,
    Merged,
    Delta,
}

/// <summary>Token helpers and the fixed side order used by <see cref="SnippetBuilder"/>.</summary>
public static class SnippetSides
{
    /// <summary>Base, ours, theirs, merged, delta — the order snippets are written in.</summary>
    public static IReadOnlyList<SnippetSide> Ordered { get; } =
        [SnippetSide.Base, SnippetSide.Ours, SnippetSide.Theirs, SnippetSide.Merged, SnippetSide.Delta];

    public static string ToToken(this SnippetSide side)
    {
        return side switch
        {
            SnippetSide.Base => "base",
            SnippetSide.Ours => "ours",
            SnippetSide.Theirs => "theirs",
            SnippetSide.Merged => "merged",
            SnippetSide.Delta => "delta",
            _ => throw new ArgumentOutOfRangeException(nameof(side), side, "Unknown snippet side."),
        };
    }

    public static bool TryParse(string? text, out SnippetSide side)
    {
        side = SnippetSide.Base;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        foreach (var candidate in Ordered)
        {
            if (string.Equals(candidate.ToToken(), text.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                side = candidate;
                return true;
            }
        }

        return false;
    }
}

/// <summary>The region a snippet covers: a scope id and its start and end in seconds.</summary>
public sealed record SnippetScope(string ScopeId, double StartSeconds, double EndSeconds);

/// <summary>Where and how snippets are written.</summary>
public sealed record SnippetBuildOptions
{
    /// <summary>Target directory (<c>&lt;stateDir&gt;/&lt;id&gt;/snippets</c>).</summary>
    public string Directory { get; init; } = string.Empty;

    /// <summary>Merge state id; seeds the deterministic TPDF dither when <see cref="Dither"/> is set.</summary>
    public string StateId { get; init; } = string.Empty;

    /// <summary>Seconds added before and after the scope region, clamped to the buffers.</summary>
    public double PadSeconds { get; init; } = 1.0;

    /// <summary>Cap on the number of files written (<c>AudioConfig.MaxSnippets</c>).</summary>
    public int MaxSnippets { get; init; } = 64;

    /// <summary>Add deterministic TPDF dither to the 16-bit output.</summary>
    public bool Dither { get; init; } = true;

    /// <summary>Derive a delta snippet (ours − theirs) when both sides are supplied.</summary>
    public bool IncludeDelta { get; init; } = true;
}

/// <summary>One written snippet: identity, file location, WAV bytes and the rendered region.</summary>
public sealed record SnippetFile(
    string ScopeId,
    SnippetSide Side,
    string File,
    string Path,
    byte[] WavBytes,
    double StartSeconds,
    double EndSeconds);

/// <summary>The snippets written for one scope; <see cref="Truncated"/> is set when the cap was hit.</summary>
public sealed record SnippetSet(IReadOnlyList<SnippetFile> Snippets, bool Truncated);

/// <summary>
/// Turns per-side renders of one scope into 16-bit WAV snippets named
/// <c>&lt;scopeId&gt;-&lt;side&gt;.wav</c> under the state's <c>snippets/</c> directory. The region
/// is <c>[scope.Start − pad, scope.End + pad]</c> clamped to each buffer; a missing side writes
/// nothing; the delta side is computed as the sample-aligned <c>ours − theirs</c> difference when
/// both sides exist. Output count is capped by <see cref="SnippetBuildOptions.MaxSnippets"/>.
/// </summary>
public static class SnippetBuilder
{
    public static SnippetSet Build(
        SnippetScope scope,
        IReadOnlyDictionary<SnippetSide, AudioBuffer> sides,
        SnippetBuildOptions options)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(sides);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentException.ThrowIfNullOrEmpty(scope.ScopeId);
        ArgumentException.ThrowIfNullOrEmpty(options.Directory);
        ArgumentOutOfRangeException.ThrowIfNegative(options.PadSeconds);
        ArgumentOutOfRangeException.ThrowIfNegative(options.MaxSnippets);

        var regionStart = Math.Max(0.0, scope.StartSeconds - options.PadSeconds);
        var regionEnd = Math.Max(regionStart, scope.EndSeconds + options.PadSeconds);
        var files = new List<SnippetFile>();
        var truncated = false;
        foreach (var side in SnippetSides.Ordered)
        {
            var buffer = BufferFor(side, sides, options.IncludeDelta);
            if (buffer is null)
            {
                continue;
            }

            var slice = Slice(buffer, regionStart, regionEnd, out var startSeconds, out var endSeconds);
            if (slice is null)
            {
                continue;
            }

            if (files.Count >= options.MaxSnippets)
            {
                truncated = true;
                break;
            }

            var file = scope.ScopeId + "-" + side.ToToken() + ".wav";
            var path = Path.Combine(options.Directory, file);
            var bytes = Encode(slice, options);
            Directory.CreateDirectory(options.Directory);
            AtomicFile.WriteAllBytes(path, bytes);
            files.Add(new SnippetFile(scope.ScopeId, side, file, path, bytes, startSeconds, endSeconds));
        }

        return new SnippetSet(files, truncated);
    }

    private static AudioBuffer? BufferFor(
        SnippetSide side,
        IReadOnlyDictionary<SnippetSide, AudioBuffer> sides,
        bool includeDelta)
    {
        if (side != SnippetSide.Delta)
        {
            return sides.TryGetValue(side, out var buffer) ? buffer : null;
        }

        if (sides.TryGetValue(SnippetSide.Delta, out var explicitDelta))
        {
            return explicitDelta;
        }

        if (!includeDelta
            || !sides.TryGetValue(SnippetSide.Ours, out var ours)
            || !sides.TryGetValue(SnippetSide.Theirs, out var theirs)
            || ours.SampleRate != theirs.SampleRate
            || ours.Channels != theirs.Channels)
        {
            return null;
        }

        var frames = Math.Min(ours.FrameCount, theirs.FrameCount);
        var samples = new float[frames * ours.Channels];
        for (long index = 0; index < samples.Length; index++)
        {
            samples[index] = ours.Interleaved[index] - theirs.Interleaved[index];
        }

        return new AudioBuffer(ours.SampleRate, ours.Channels, samples, frames);
    }

    private static AudioBuffer? Slice(
        AudioBuffer buffer,
        double startSeconds,
        double endSeconds,
        out double start,
        out double end)
    {
        var sampleRate = buffer.SampleRate;
        var startFrame = Math.Clamp((long)Math.Round(startSeconds * sampleRate), 0, buffer.FrameCount);
        var endFrame = Math.Clamp((long)Math.Round(endSeconds * sampleRate), startFrame, buffer.FrameCount);
        var frames = endFrame - startFrame;
        start = startFrame / (double)sampleRate;
        end = endFrame / (double)sampleRate;
        return frames > 0 ? buffer.Slice(startFrame, frames) : null;
    }

    private static byte[] Encode(AudioBuffer buffer, SnippetBuildOptions options)
    {
        using var stream = new MemoryStream();
        WavWriter.Write(
            stream,
            buffer,
            WavSampleFormat.Pcm16,
            new WavWriteOptions { Dither = options.Dither, DitherSeed = Seed(options.StateId) });
        return stream.ToArray();
    }

    /// <summary>Deterministic dither seed derived from the state id (<c>0x0DA35EED</c> when empty).</summary>
    public static uint Seed(string stateId)
    {
        if (string.IsNullOrEmpty(stateId))
        {
            return 0x0DA3_5EEDu;
        }

        var hash = ContentHash.OfString(stateId);
        var span = hash.AsSpan();
        return (uint)((span[0] << 24) | (span[1] << 16) | (span[2] << 8) | span[3]);
    }
}
