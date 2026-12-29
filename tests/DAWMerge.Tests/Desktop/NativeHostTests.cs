using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace DAWMerge.Tests.Desktop;

public sealed class NativeHostTests
{
    [Theory]
    [InlineData("chrome-extension://ceomdflcpkjhjldacmmhfaplglodeikb/", true)]
    [InlineData("chrome-extension://aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa/", false)]
    public async Task FramedStartup_OnlyAllowsTheDesktopExtension(string origin, bool allowed)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        var token = timeout.Token;
        var host = Path.Combine(AppContext.BaseDirectory, OperatingSystem.IsWindows()
            ? "DAWMerge.Desktop.exe" : "DAWMerge.Desktop");
        using var process = new Process
        {
            StartInfo = new ProcessStartInfo(host)
            {
                ArgumentList = { origin },
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            },
        };
        Assert.True(process.Start());
        try
        {
            if (allowed)
            {
                var input = process.StandardInput.BaseStream;
                var request = Encoding.UTF8.GetBytes("{\"action\":\"start\"}");
                await input.WriteAsync(BitConverter.GetBytes(request.Length), token);
                await input.WriteAsync(request, token);
                await input.FlushAsync(token);
                var response = new StringBuilder();
                var output = process.StandardOutput.BaseStream;
                var header = new byte[4];
                while (true)
                {
                    await output.ReadExactlyAsync(header, token);
                    var length = BitConverter.ToInt32(header);
                    Assert.InRange(length, 1, 1024 * 1024 - 1);
                    var bytes = new byte[length];
                    await output.ReadExactlyAsync(bytes, token);
                    using var frame = JsonDocument.Parse(bytes);
                    response.Append(frame.RootElement.GetProperty("chunk").GetString());
                    if (frame.RootElement.GetProperty("end").GetBoolean())
                    {
                        break;
                    }
                }

                using var body = JsonDocument.Parse(response.ToString());
                var data = body.RootElement.GetProperty("data");
                Assert.Contains(data.GetProperty("tools").EnumerateArray(), t => t.GetProperty("name").GetString() == "verify");
            }

            process.StandardInput.Close();
            await process.WaitForExitAsync(token);
            Assert.Equal(allowed ? 0 : 1, process.ExitCode);
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
    }
}
