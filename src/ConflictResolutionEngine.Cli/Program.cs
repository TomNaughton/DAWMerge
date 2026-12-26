namespace ConflictResolutionEngine.Cli;

public static class Program
{
    public static async Task<int> Main(string[] args)
    {
        var host = new CliHost(
            Console.Out,
            Console.Error,
            Console.In,
            stdoutIsConsole: !Console.IsOutputRedirected);
        return await host.RunAsync(args, CancellationToken.None).ConfigureAwait(false);
    }
}
