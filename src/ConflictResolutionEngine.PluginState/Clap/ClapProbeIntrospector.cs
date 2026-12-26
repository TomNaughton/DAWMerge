using ConflictResolutionEngine.PluginState.Diff;
using ConflictResolutionEngine.PluginState.Text;

namespace ConflictResolutionEngine.PluginState.Clap;

/// <summary>Target of one probe invocation: plugin binary, its allowed root, optional id and timeout.</summary>
public sealed record ClapProbeTarget(string PluginPath, string AllowedRoot, string? PluginId, int TimeoutMs);

/// <summary>Outcome of inspecting one state blob: parameters or the probe error code and message.</summary>
public sealed record ClapInspectResult(
    bool Ok,
    IReadOnlyList<PluginParameterValue> Parameters,
    string? ErrorCode = null,
    string? ErrorMessage = null)
{
    public static ClapInspectResult Failure(string code, string message)
        => new(false, [], code, message);
}

/// <summary>
/// Inspects plugin-state blobs through an <see cref="IClapProbeClient"/>: sends one <c>inspect</c>
/// operation, maps the wire parameter records to <see cref="PluginParameterValue"/> values with the
/// plugin's own display text and flags, and keeps probe failures as explicit error codes instead
/// of exceptions.
/// </summary>
public static class ClapProbeIntrospector
{
    /// <summary>Evidence method name for the CLAP probe.</summary>
    public const string Method = "clap.probe";

    private const string FlagStepped = "stepped";
    private const string FlagPeriodic = "periodic";
    private const string FlagHidden = "hidden";
    private const string FlagReadOnly = "readonly";
    private const string FlagBypass = "bypass";
    private const string FlagModulatable = "modulatable";
    private const string FlagPerNote = "per-note";

    public static ClapInspectResult Inspect(
        IClapProbeClient client,
        ClapProbeTarget target,
        byte[] state,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(state);
        ClapProbeResponse response;
        try
        {
            response = client.Invoke(
                new ClapProbeRequest(
                    target.PluginPath,
                    target.AllowedRoot,
                    target.PluginId,
                    target.TimeoutMs,
                    [ClapProbeOperation.Inspect(state)]),
                cancellationToken);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return ClapInspectResult.Failure(ClapProbeProtocol.PluginCrashed, exception.Message);
        }

        if (!response.Ok)
        {
            var error = response.Error
                ?? new ClapProbeError(ClapProbeProtocol.PluginCrashed, "The CLAP probe failed without an error message.");
            return ClapInspectResult.Failure(error.Code, error.Message);
        }

        var result = response.Results.Count == 1 ? response.Results[0] : null;
        if (result is null
            || !string.Equals(result.Op, ClapProbeProtocol.OpInspect, StringComparison.Ordinal)
            || result.Params is null)
        {
            return ClapInspectResult.Failure(
                ClapProbeProtocol.PluginCrashed,
                "The CLAP probe returned an invalid inspect response.");
        }

        var parameters = new List<PluginParameterValue>(result.Params.Count);
        foreach (var parameter in result.Params)
        {
            parameters.Add(new PluginParameterValue(
                parameter.Id,
                string.IsNullOrEmpty(parameter.Module) ? null : parameter.Module,
                string.IsNullOrEmpty(parameter.Name) ? null : parameter.Name,
                parameter.Value,
                parameter.Value,
                parameter.Display,
                ParseFlags(parameter.Flags)));
        }

        return new ClapInspectResult(true, parameters);
    }

    /// <summary>
    /// Interprets a base→other CLAP state change through the probe: parameter deltas when the
    /// plugin reports different values, <c>NonParameterChanged</c> when the parameters are equal
    /// but the blobs differ (residual state), and an unexplained diff when inspection fails.
    /// </summary>
    public static StateDiff Diff(
        IClapProbeClient client,
        ClapProbeTarget target,
        byte[] baseState,
        byte[] otherState,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(baseState);
        ArgumentNullException.ThrowIfNull(otherState);
        if (baseState.AsSpan().SequenceEqual(otherState))
        {
            return new StateDiff(false, [], [], false, null, true);
        }

        var baseInspect = Inspect(client, target, baseState, cancellationToken);
        var otherInspect = Inspect(client, target, otherState, cancellationToken);
        if (!baseInspect.Ok || !otherInspect.Ok)
        {
            return new StateDiff(true, [], [], false, null, false);
        }

        var baseSnapshot = new ParameterSnapshot(Method, baseInspect.Parameters, true, Core.Model.ContentHash.Of(baseState));
        var otherSnapshot = new ParameterSnapshot(Method, otherInspect.Parameters, true, Core.Model.ContentHash.Of(otherState));
        var deltas = PluginStateDiffer.DiffSnapshots(baseSnapshot, otherSnapshot);
        var nonParameterChanged = deltas.Count == 0;
        return new StateDiff(true, deltas, [], nonParameterChanged, Method, !nonParameterChanged);
    }

    public static ParameterFlags ParseFlags(IReadOnlyList<string>? flags)
    {
        var parsed = ParameterFlags.None;
        if (flags is null)
        {
            return parsed;
        }

        foreach (var flag in flags)
        {
            if (string.Equals(flag, FlagStepped, StringComparison.OrdinalIgnoreCase))
            {
                parsed |= ParameterFlags.Stepped;
            }
            else if (string.Equals(flag, FlagPeriodic, StringComparison.OrdinalIgnoreCase))
            {
                parsed |= ParameterFlags.Periodic;
            }
            else if (string.Equals(flag, FlagHidden, StringComparison.OrdinalIgnoreCase))
            {
                parsed |= ParameterFlags.Hidden;
            }
            else if (string.Equals(flag, FlagReadOnly, StringComparison.OrdinalIgnoreCase))
            {
                parsed |= ParameterFlags.ReadOnly;
            }
            else if (string.Equals(flag, FlagBypass, StringComparison.OrdinalIgnoreCase))
            {
                parsed |= ParameterFlags.Bypass;
            }
            else if (string.Equals(flag, FlagModulatable, StringComparison.OrdinalIgnoreCase))
            {
                parsed |= ParameterFlags.Modulatable;
            }
            else if (string.Equals(flag, FlagPerNote, StringComparison.OrdinalIgnoreCase))
            {
                parsed |= ParameterFlags.PerNote;
            }
        }

        return parsed;
    }

    /// <summary>Formats parameter flags as the protocol's deterministic flag tokens (declaration order).</summary>
    public static IReadOnlyList<string> FormatFlags(ParameterFlags flags)
    {
        var tokens = new List<string>();
        if (flags.HasFlag(ParameterFlags.Stepped))
        {
            tokens.Add(FlagStepped);
        }

        if (flags.HasFlag(ParameterFlags.Periodic))
        {
            tokens.Add(FlagPeriodic);
        }

        if (flags.HasFlag(ParameterFlags.Hidden))
        {
            tokens.Add(FlagHidden);
        }

        if (flags.HasFlag(ParameterFlags.ReadOnly))
        {
            tokens.Add(FlagReadOnly);
        }

        if (flags.HasFlag(ParameterFlags.Bypass))
        {
            tokens.Add(FlagBypass);
        }

        if (flags.HasFlag(ParameterFlags.Modulatable))
        {
            tokens.Add(FlagModulatable);
        }

        if (flags.HasFlag(ParameterFlags.PerNote))
        {
            tokens.Add(FlagPerNote);
        }

        return tokens;
    }
}
