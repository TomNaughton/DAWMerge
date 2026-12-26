using System.Buffers.Binary;
using ConflictResolutionEngine.Audio.Wav;
using ConflictResolutionEngine.PluginState.Clap;

namespace ConflictResolutionEngine.Engine;

/// <summary>Outcome of one CLAP render attempt: raw float32 audio or the reason it is unavailable.</summary>
public sealed record PluginRenderResult(byte[]? Audio, string? Reason, string? Message)
{
    public bool Rendered => Audio is not null;
}

/// <summary>Outcome of one CLAP render attempt as a decoded mono <see cref="AudioBuffer"/>.</summary>
public sealed record PluginRenderBufferResult(AudioBuffer? Buffer, string? Reason, string? Message)
{
    public bool Rendered => Buffer is not null;
}

/// <summary>
/// CLAP render probe: renders a plugin state through the plugin with the process-isolated worker
/// (<see cref="IClapProbeClient"/>, the same client as the state probe) and the deterministic
/// <see cref="TestStimulus"/>. The worker (<see cref="ClapProbeWorker"/>) drives the plugin's
/// activate/process/deactivate callbacks and writes mono float32 audio; an unsupported layout
/// yields <see cref="UnsupportedReason"/> and callers fall back to stems, preview or pending
/// audio. Renders are device-scoped, never mix-scoped.
/// </summary>
public sealed class PluginRenderProbe
{
    public const string UnsupportedReason = "render-unsupported";

    private readonly IClapProbeClient _client;

    public PluginRenderProbe(IClapProbeClient client)
    {
        ArgumentNullException.ThrowIfNull(client);
        _client = client;
    }

    /// <summary>The stimulus a render request uses when the caller does not name one: the fixed effect stimulus.</summary>
    public static string DefaultStimulus => TestStimulus.Effect;

    /// <summary>
    /// Requests a render of <paramref name="state"/> for <paramref name="seconds"/> at
    /// <paramref name="sampleRate"/> with the named stimulus (<c>effect</c> or <c>instrument</c>).
    /// Returns the raw float32 interleaved audio bytes when the worker produced them, otherwise a
    /// reason (<see cref="UnsupportedReason"/> for an unsupported layout or worker, else a probe
    /// error code).
    /// </summary>
    public PluginRenderResult TryRender(
        ClapProbeTarget target,
        byte[] state,
        string stimulus,
        double seconds,
        int sampleRate,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(state);
        ArgumentException.ThrowIfNullOrEmpty(stimulus);
        if (seconds <= 0 || sampleRate <= 0)
        {
            return new PluginRenderResult(
                null,
                UnsupportedReason,
                "Render duration and sample rate must be positive.");
        }

        ClapProbeResponse response;
        try
        {
            response = _client.Invoke(
                new ClapProbeRequest(
                    target.PluginPath,
                    target.AllowedRoot,
                    target.PluginId,
                    target.TimeoutMs,
                    [ClapProbeOperation.Render(state, stimulus, seconds, sampleRate)]),
                cancellationToken);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return new PluginRenderResult(null, ClapProbeProtocol.PluginCrashed, exception.Message);
        }

        if (!response.Ok)
        {
            var error = response.Error;
            if (error is null || string.Equals(error.Code, ClapProbeProtocol.Unsupported, StringComparison.Ordinal))
            {
                return new PluginRenderResult(
                    null,
                    UnsupportedReason,
                    error?.Message ?? "The CLAP worker does not support render operations yet.");
            }

            return new PluginRenderResult(null, error.Code, error.Message);
        }

        var result = response.Results.Count == 1 ? response.Results[0] : null;
        if (result?.OutputAudio is null)
        {
            return new PluginRenderResult(
                null,
                UnsupportedReason,
                "The CLAP worker returned no rendered audio.");
        }

        return new PluginRenderResult(result.OutputAudio, null, null);
    }

    /// <summary>
    /// Same as <see cref="TryRender"/> but decodes the mono little-endian float32 payload into an
    /// <see cref="AudioBuffer"/> at <paramref name="sampleRate"/>. A payload whose length is not a
    /// multiple of four bytes is <see cref="UnsupportedReason"/>.
    /// </summary>
    public PluginRenderBufferResult TryRenderBuffer(
        ClapProbeTarget target,
        byte[] state,
        string stimulus,
        double seconds,
        int sampleRate,
        CancellationToken cancellationToken)
    {
        var result = TryRender(target, state, stimulus, seconds, sampleRate, cancellationToken);
        if (!result.Rendered || result.Audio is null)
        {
            return new PluginRenderBufferResult(null, result.Reason, result.Message);
        }

        var bytes = result.Audio;
        if (bytes.Length % sizeof(float) != 0)
        {
            return new PluginRenderBufferResult(
                null,
                UnsupportedReason,
                $"The rendered audio holds {bytes.Length} bytes, which is not a whole number of float32 samples.");
        }

        var frames = bytes.Length / sizeof(float);
        var samples = new float[frames];
        for (var index = 0; index < frames; index++)
        {
            samples[index] = BinaryPrimitives.ReadSingleLittleEndian(bytes.AsSpan(index * sizeof(float), sizeof(float)));
        }

        return new PluginRenderBufferResult(new AudioBuffer(sampleRate, 1, samples, frames), null, null);
    }
}
