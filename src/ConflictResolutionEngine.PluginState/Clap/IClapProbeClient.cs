namespace ConflictResolutionEngine.PluginState.Clap;

/// <summary>
/// Process-isolated transport between the merge pipeline and the CLAP probe worker. The real
/// implementation (<see cref="ProcessClapProbeClient"/>) spawns the hidden <c>plugin-probe</c>
/// worker; plugin binaries are never loaded in the CLI or driver process.
/// </summary>
public interface IClapProbeClient
{
    /// <summary>
    /// Runs <paramref name="request"/> in a killable child process and returns its response. The
    /// call throws <see cref="OperationCanceledException"/> only when <paramref name="cancellationToken"/>
    /// is cancelled; probe failures are returned as an error response.
    /// </summary>
    ClapProbeResponse Invoke(ClapProbeRequest request, CancellationToken cancellationToken);
}
