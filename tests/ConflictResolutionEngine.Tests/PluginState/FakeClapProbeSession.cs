using System.Buffers.Binary;
using System.Globalization;
using ConflictResolutionEngine.Core.Abstractions;
using ConflictResolutionEngine.Core.Config;
using ConflictResolutionEngine.PluginState.Clap;
using ConflictResolutionEngine.PluginState.Merge;
using ConflictResolutionEngine.PluginState.Text;
using ConflictResolutionEngine.Tests.Core;

namespace ConflictResolutionEngine.Tests.PluginState;

/// <summary>
/// Managed twin of the native synthetic test plugin state blob (36 bytes, little-endian): magic,
/// version, gain, tone, hidden and the opaque residue that only lives in the state.
/// </summary>
internal sealed record ClapTestPluginState(double Gain, double Tone, double Hidden, uint Residue)
{
    public const uint Magic = 0x4D574144u;
    public const uint Version = 1u;
    public const int BlobLength = 36;
    public const uint DefaultResidue = 0x5EEDu;

    public static ClapTestPluginState Default { get; } = new(0.5, 0.0, 0.0, DefaultResidue);

    public static byte[] Create(double gain = 0.5, double tone = 0.0, double hidden = 0.0, uint residue = DefaultResidue)
    {
        return new ClapTestPluginState(gain, tone, hidden, residue).ToBytes();
    }

    public byte[] ToBytes()
    {
        var blob = new byte[BlobLength];
        BinaryPrimitives.WriteUInt32LittleEndian(blob.AsSpan(0, 4), Magic);
        BinaryPrimitives.WriteUInt32LittleEndian(blob.AsSpan(4, 4), Version);
        BinaryPrimitives.WriteDoubleLittleEndian(blob.AsSpan(8, 8), Gain);
        BinaryPrimitives.WriteDoubleLittleEndian(blob.AsSpan(16, 8), Tone);
        BinaryPrimitives.WriteDoubleLittleEndian(blob.AsSpan(24, 8), Hidden);
        BinaryPrimitives.WriteUInt32LittleEndian(blob.AsSpan(32, 4), Residue);
        return blob;
    }

    public static bool TryParse(byte[]? bytes, out ClapTestPluginState? state)
    {
        state = null;
        if (bytes is null || bytes.Length != BlobLength)
        {
            return false;
        }

        if (BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(0, 4)) != Magic
            || BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(4, 4)) != Version)
        {
            return false;
        }

        state = new ClapTestPluginState(
            BinaryPrimitives.ReadDoubleLittleEndian(bytes.AsSpan(8, 8)),
            BinaryPrimitives.ReadDoubleLittleEndian(bytes.AsSpan(16, 8)),
            BinaryPrimitives.ReadDoubleLittleEndian(bytes.AsSpan(24, 8)),
            BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(32, 4)));
        return true;
    }

    public static ClapTestPluginState Parse(byte[] bytes)
    {
        if (!TryParse(bytes, out var state) || state is null)
        {
            throw new FormatException("Not a synthetic test-plugin state blob.");
        }

        return state;
    }
}

/// <summary>Failure/latency knobs of the managed fake plugin.</summary>
internal sealed record FakeClapPluginOptions
{
    public string? LoadFailure { get; init; }

    public bool IgnoreGainEdits { get; init; }

    public bool QuantizeGainOnSave { get; init; }

    /// <summary>Simulates a plugin layout the render probe cannot drive (no audio output port).</summary>
    public bool RenderUnsupported { get; init; }
}

/// <summary>
/// In-process fake of <see cref="IClapProbeSession"/> mirroring the synthetic native plugin:
/// three parameters (gain, stepped tone, hidden) with identical display text and a byte-exact
/// state blob. Used by the protocol and resynthesizer tests without loading native code.
/// </summary>
internal sealed class FakeClapProbeSession : IClapProbeSession
{
    private readonly FakeClapPluginOptions _options;
    private ClapTestPluginState _state = ClapTestPluginState.Default;

    public FakeClapProbeSession(FakeClapPluginOptions? options = null)
    {
        _options = options ?? new FakeClapPluginOptions();
    }

    public bool StateSupported => true;

    public bool ParametersSupported => true;

    public void LoadState(byte[] state)
    {
        if (_options.LoadFailure is not null)
        {
            throw new ClapProbeException(ClapProbeProtocol.LoadFailed, _options.LoadFailure);
        }

        if (!ClapTestPluginState.TryParse(state, out var parsed) || parsed is null)
        {
            throw new ClapProbeException(ClapProbeProtocol.LoadFailed, "Invalid synthetic test-plugin state blob.");
        }

        _state = parsed;
    }

    public IReadOnlyList<PluginParameterValue> ReadParameters()
    {
        var toneIndex = Math.Clamp((int)(_state.Tone + 0.5), 0, 3);
        string[] toneNames = ["Sine", "Triangle", "Saw", "Square"];
        return
        [
            new PluginParameterValue(
                "0",
                null,
                "gain",
                _state.Gain,
                _state.Gain,
                _state.Gain.ToString("0.00", CultureInfo.InvariantCulture),
                ParameterFlags.None),
            new PluginParameterValue(
                "1",
                null,
                "tone",
                _state.Tone,
                _state.Tone,
                toneNames[toneIndex],
                ParameterFlags.Stepped),
            new PluginParameterValue(
                "2",
                null,
                "hidden",
                _state.Hidden,
                _state.Hidden,
                _state.Hidden >= 0.5 ? "on" : "off",
                ParameterFlags.Hidden),
        ];
    }

    public IReadOnlyList<PluginParameterValue> ApplyParameterEdits(IReadOnlyList<ParameterEdit> edits)
    {
        ArgumentNullException.ThrowIfNull(edits);
        foreach (var edit in edits)
        {
            var value = edit.Normalized ?? 0.0;
            switch (edit.Id)
            {
                case "0":
                    if (!_options.IgnoreGainEdits)
                    {
                        _state = _state with { Gain = value };
                    }

                    break;
                case "1":
                    _state = _state with { Tone = Math.Clamp((double)(int)value, 0.0, 3.0) };
                    break;
                case "2":
                    _state = _state with { Hidden = Math.Clamp(value, 0.0, 1.0) };
                    break;
                default:
                    throw new ClapProbeException(
                        ClapProbeProtocol.ApplyFailed,
                        $"Unknown parameter id '{edit.Id}'.");
            }
        }

        var reread = ReadParameters();
        foreach (var edit in edits)
        {
            var expected = edit.Normalized ?? 0.0;
            var actual = reread.FirstOrDefault(parameter => string.Equals(parameter.Id, edit.Id, StringComparison.Ordinal));
            var actualValue = actual?.Normalized ?? double.NaN;
            var tolerance = Math.Max(1e-9, 1e-7 * Math.Max(Math.Abs(expected), Math.Abs(actualValue)));
            if (actual is null || Math.Abs(expected - actualValue) > tolerance)
            {
                throw new ClapProbeException(
                    ClapProbeProtocol.ApplyFailed,
                    $"Parameter '{edit.Id}' did not read back after flush.");
            }
        }

        return reread;
    }

    public byte[] SaveState()
    {
        if (_options.QuantizeGainOnSave)
        {
            var quantized = Math.Floor(_state.Gain * 2.0) / 2.0;
            return (_state with { Gain = quantized }).ToBytes();
        }

        return _state.ToBytes();
    }

    public void Dispose()
    {
    }
}

/// <summary>
/// In-process <see cref="IClapProbeClient"/> that executes probe operations against fresh
/// <see cref="FakeClapProbeSession"/> instances, mirroring the worker without files or processes.
/// Shared by protocol, resynthesizer and merger tests.
/// </summary>
internal sealed class FakeClapProbeClient : IClapProbeClient
{
    private readonly FakeClapPluginOptions _options;
    private readonly List<ClapProbeRequest> _requests = [];

    public FakeClapProbeClient(FakeClapPluginOptions? options = null)
    {
        _options = options ?? new FakeClapPluginOptions();
    }

    public int Invocations => _requests.Count;

    public IReadOnlyList<ClapProbeRequest> Requests => _requests;

    public ClapProbeResponse Invoke(ClapProbeRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();
        _requests.Add(request);
        var results = new List<ClapProbeOperationResult>(request.Operations.Count);
        foreach (var operation in request.Operations)
        {
            switch (operation.Op)
            {
                case ClapProbeProtocol.OpInspect:
                    try
                    {
                        using var session = new FakeClapProbeSession(_options);
                        session.LoadState(operation.State ?? []);
                        results.Add(new ClapProbeOperationResult(
                            ClapProbeProtocol.OpInspect,
                            Params: ToWire(session.ReadParameters())));
                    }
                    catch (ClapProbeException exception)
                    {
                        return ClapProbeResponse.Failure(exception.Code, exception.Message);
                    }

                    break;

                case ClapProbeProtocol.OpResynthesize:
                    try
                    {
                        var edits = operation.Edits ?? [];
                        byte[] saved;
                        using (var session = new FakeClapProbeSession(_options))
                        {
                            session.LoadState(operation.BaseState ?? []);
                            if (edits.Count > 0)
                            {
                                var parameterEdits = new List<ParameterEdit>(edits.Count);
                                foreach (var edit in edits)
                                {
                                    parameterEdits.Add(new ParameterEdit(edit.Id, edit.Value));
                                }

                                session.ApplyParameterEdits(parameterEdits);
                            }

                            saved = session.SaveState();
                        }

                        using var reload = new FakeClapProbeSession(_options);
                        reload.LoadState(saved);
                        results.Add(new ClapProbeOperationResult(
                            ClapProbeProtocol.OpResynthesize,
                            ReloadParams: ToWire(reload.ReadParameters()),
                            OutputState: saved));
                    }
                    catch (ClapProbeException exception)
                    {
                        return ClapProbeResponse.Failure(exception.Code, exception.Message);
                    }

                    break;

                case ClapProbeProtocol.OpRender:
                    try
                    {
                        results.Add(Render(operation, _options));
                    }
                    catch (ClapProbeException exception)
                    {
                        return ClapProbeResponse.Failure(exception.Code, exception.Message);
                    }

                    break;

                default:
                    return ClapProbeResponse.Failure(
                        ClapProbeProtocol.Unsupported,
                        $"Unknown probe operation '{operation.Op}'.");
            }
        }

        return ClapProbeResponse.Success(results);
    }

    private static List<ClapProbeParameter> ToWire(IReadOnlyList<PluginParameterValue> parameters)
    {
        var wire = new List<ClapProbeParameter>(parameters.Count);
        foreach (var parameter in parameters)
        {
            wire.Add(new ClapProbeParameter(
                parameter.Id,
                parameter.Module ?? string.Empty,
                parameter.Name ?? string.Empty,
                parameter.Normalized ?? parameter.Plain ?? 0.0,
                parameter.Display,
                ClapProbeIntrospector.FormatFlags(parameter.Flags)));
        }

        return wire;
    }

    /// <summary>
    /// Mirrors the native test plugin's render probe in managed code: the effect stimulus (1 kHz
    /// sine plus xorshift noise) runs through the plugin's one-pole smoothing at gain × 2, returned
    /// as mono little-endian float32 — the same shape and signal the real worker writes.
    /// </summary>
    private static ClapProbeOperationResult Render(ClapProbeOperation operation, FakeClapPluginOptions options)
    {
        if (options.RenderUnsupported)
        {
            throw new ClapProbeException(
                ClapProbeProtocol.Unsupported,
                "The plugin exposes no audio output port.");
        }

        var stimulus = operation.Stimulus ?? ClapRenderStimulus.Effect;
        if (!ClapRenderStimulus.IsKnown(stimulus))
        {
            throw new ClapProbeException(ClapProbeProtocol.Unsupported, $"Unknown render stimulus '{stimulus}'.");
        }

        var seconds = operation.Seconds ?? ClapRenderStimulus.DefaultSeconds;
        var sampleRate = operation.SampleRate ?? ClapRenderStimulus.DefaultSampleRate;
        var state = ClapTestPluginState.Parse(operation.State ?? []);
        var frames = (int)ClapRenderStimulus.FramesFor(seconds, sampleRate);
        var input = ClapRenderStimulus.BuildInput(stimulus, sampleRate, frames);
        var gain = state.Gain * 2.0;
        var alpha = 0.05 + (0.25 * Math.Clamp((int)state.Tone, 0, 3));
        var filterState = 0.0;
        var audio = new byte[frames * sizeof(float)];
        for (var frame = 0; frame < frames; frame++)
        {
            filterState += alpha * ((input[frame] * gain) - filterState);
            BinaryPrimitives.WriteSingleLittleEndian(audio.AsSpan(frame * sizeof(float), sizeof(float)), (float)filterState);
        }

        return new ClapProbeOperationResult(ClapProbeProtocol.OpRender, OutputAudio: audio);
    }
}

/// <summary>
/// Shared fixture for probe tests: a temp plugin root with a placeholder plugin file, an allowed
/// catalog, an allowlist config covering the plugin path and the fake client/resynthesizer pair.
/// </summary>
internal sealed class ClapProbeTestEnvironment : IDisposable
{
    private readonly TestDirectory _directory = new();

    public ClapProbeTestEnvironment(FakeClapPluginOptions? options = null, PluginProbeConfig? config = null)
    {
        var root = _directory.PathOf("clap-root");
        Directory.CreateDirectory(root);
        PluginPath = Path.Combine(root, "test.clap");
        File.WriteAllBytes(PluginPath, [0x4D, 0x5A]);
        Catalog = new ClapPluginCatalog([root]);
        Config = config ?? new PluginProbeConfig
        {
            Mode = PluginProbeMode.Allowlist,
            AllowedPlugins = [PluginPath],
            AllowResynthesis = true,
        };
        Client = new FakeClapProbeClient(options);
        Resynthesizer = new PluginProbeResynthesizer(Client, Config, Catalog);
    }

    public string PluginPath { get; }

    public ClapPluginCatalog Catalog { get; }

    public PluginProbeConfig Config { get; }

    public FakeClapProbeClient Client { get; }

    public PluginProbeResynthesizer Resynthesizer { get; }

    public PluginIdentity Identity => new(
        PluginFormat.Clap,
        "CLAP: Clap Test Plugin|" + PluginPath,
        "Clap Test Plugin",
        "dawmerge");

    public void Dispose()
    {
        _directory.Dispose();
    }
}
