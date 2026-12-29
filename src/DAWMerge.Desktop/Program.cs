using System.Text.Json;

namespace DAWMerge.Desktop;

internal static class Program
{
    private const string Origin = "chrome-extension://ceomdflcpkjhjldacmmhfaplglodeikb/";

    [STAThread]
    private static int Main(string[] args)
    {
        // Finder and desktop launchers may omit the package manager's executable directory.
        string[] locations = OperatingSystem.IsMacOS() ? ["/opt/homebrew/bin", "/usr/local/bin"] :
            OperatingSystem.IsWindows() ? [Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Perforce")] : [];
        var search = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        foreach (var directory in locations.Where(Directory.Exists))
        {
            if (!search.Split(Path.PathSeparator).Contains(directory, StringComparer.Ordinal))
            {
                search = search.Length == 0 ? directory : search + Path.PathSeparator + directory;
            }
        }

        Environment.SetEnvironmentVariable("PATH", search);
        var check = args is ["--window-check"];
        if (!check && args.Length != 0 && !args[0].StartsWith("-psn_", StringComparison.Ordinal))
        {
            return RunWorkerAsync(args).GetAwaiter().GetResult();
        }

        using var session = new DesktopSession(check);
        if (OperatingSystem.IsWindows())
        {
            return WindowsWindow.Run(session);
        }

        if (OperatingSystem.IsMacOS())
        {
            return MacWindow.Run(session);
        }

        return OperatingSystem.IsLinux() ? LinuxWindow.Run(session) : 1;
    }

    private static async Task<int> RunWorkerAsync(string[] args)
    {
        // Git and the isolated probe worker invoke the installing process by path.
        if (args[0] is "merge-driver" or "textconv" or "plugin-probe")
        {
            return await Cli.Program.Main(args).ConfigureAwait(false);
        }

        if (args[0] != Origin)
        {
            return 1;
        }

        using var input = Console.OpenStandardInput();
        using var output = Console.OpenStandardOutput();
        var header = new byte[4];
        var workspace = new Workspace();
        CancellationTokenSource? running = null;
        Task response = Task.CompletedTask;
        while (await input.ReadAsync(header.AsMemory(0, 1)).ConfigureAwait(false) != 0)
        {
            await input.ReadExactlyAsync(header.AsMemory(1)).ConfigureAwait(false);
            var length = BitConverter.ToInt32(header);
            if (length is <= 0 or > 32 * 1024 * 1024)
            {
                return 1;
            }

            var bytes = new byte[length];
            await input.ReadExactlyAsync(bytes).ConfigureAwait(false);
            if (bytes.AsSpan().SequenceEqual("{\"action\":\"cancel\"}"u8))
            {
                running?.Cancel();
                continue;
            }

            await response.ConfigureAwait(false);
            running?.Dispose();
            running = new CancellationTokenSource();
            var token = running.Token;
            response = Task.Run(() => RespondAsync(workspace, bytes, output, token), CancellationToken.None);
        }

        await response.ConfigureAwait(false);
        running?.Dispose();
        return 0;
    }

    private static async Task RespondAsync(Workspace workspace, byte[] bytes, Stream output, CancellationToken token)
    {
        string result;
        try
        {
            using var document = JsonDocument.Parse(bytes);
            var data = await workspace.HandleAsync(document.RootElement, token).ConfigureAwait(false);
            result = JsonSerializer.Serialize(new { data }, JsonSerializerOptions.Web);
        }
        catch (OperationCanceledException)
        {
            result = JsonSerializer.Serialize(new { error = "Canceled. Refresh the workspace before retrying external operations." });
        }
        catch (Exception ex)
        {
            result = JsonSerializer.Serialize(new { error = ex.Message });
        }

        // Keep each native response below the browser's one MiB message limit.
        for (var offset = 0; offset < result.Length;)
        {
            var count = Math.Min(100000, result.Length - offset);
            var frame = JsonSerializer.SerializeToUtf8Bytes(new
            {
                chunk = result.Substring(offset, count),
                end = offset + count == result.Length,
            });
            await output.WriteAsync(BitConverter.GetBytes(frame.Length), CancellationToken.None).ConfigureAwait(false);
            await output.WriteAsync(frame, CancellationToken.None).ConfigureAwait(false);
            offset += count;
        }

        await output.FlushAsync(CancellationToken.None).ConfigureAwait(false);
    }
}
