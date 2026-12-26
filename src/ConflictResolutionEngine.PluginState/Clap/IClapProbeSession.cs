using ConflictResolutionEngine.PluginState.Text;

namespace ConflictResolutionEngine.PluginState.Clap;

/// <summary>
/// The operations one live CLAP plugin instance offers to the probe: load one state blob, read
/// every declared parameter through the plugin's own <c>clap.params</c>, apply parameter edits
/// through <c>flush</c> and save the state back through <c>clap.state</c>. One fresh session per
/// state blob; sessions are never reused across sides or operations. Failures throw
/// <see cref="ClapProbeException"/> with a protocol error code.
/// </summary>
public interface IClapProbeSession : IDisposable
{
    bool StateSupported { get; }

    bool ParametersSupported { get; }

    /// <summary>Restores <paramref name="state"/> through <c>clap.state.load</c>; throws <c>load-failed</c> on rejection.</summary>
    void LoadState(byte[] state);

    /// <summary>Reads every declared parameter (count = 0 when the plugin exposes no <c>clap.params</c>).</summary>
    IReadOnlyList<PluginParameterValue> ReadParameters();

    /// <summary>
    /// Sends <c>clap_event_param_value</c> events through <c>clap.params.flush</c> and re-reads the
    /// parameters; edited ids that do not read back within tolerance throw <c>apply-failed</c>.
    /// </summary>
    IReadOnlyList<PluginParameterValue> ApplyParameterEdits(IReadOnlyList<ParameterEdit> edits);

    /// <summary>Saves the current state through <c>clap.state.save</c>.</summary>
    byte[] SaveState();
}
