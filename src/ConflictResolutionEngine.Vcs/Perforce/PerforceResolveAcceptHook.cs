using ConflictResolutionEngine.Engine;

namespace ConflictResolutionEngine.Vcs.Perforce;

/// <summary>
/// <see cref="IP4ResolveAcceptHook"/> backed by <see cref="PerforceClient"/>, supplied by the CLI
/// for <c>dawmerge resolve --apply --p4-accept</c>.
/// </summary>
public sealed class PerforceResolveAcceptHook : IP4ResolveAcceptHook
{
    private readonly PerforceClient _client;

    public PerforceResolveAcceptHook(PerforceClient client)
    {
        _client = client ?? throw new ArgumentNullException(nameof(client));
    }

    public string? AcceptYours(string clientFilePath)
    {
        ArgumentException.ThrowIfNullOrEmpty(clientFilePath);
        var result = _client.Run(["resolve", "-ay", clientFilePath]);
        if (result.Succeeded)
        {
            return null;
        }

        return string.IsNullOrWhiteSpace(result.StdErr)
            ? $"p4 resolve -ay exited with {result.ExitCode}"
            : result.StdErr.Trim();
    }
}
