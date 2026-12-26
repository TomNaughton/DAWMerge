using System.Diagnostics;
using System.Text;
using System.Text.Json;
using ConflictResolutionEngine.Cli;
using ConflictResolutionEngine.Tests.Core;

namespace ConflictResolutionEngine.Tests.Cli;

internal sealed record CliRunResult(int ExitCode, string Stdout, string Stderr);

/// <summary>
/// In-process and out-of-process CLI runners with temp fixture, capture and JSON helpers shared by
/// the CLI contract tests.
/// </summary>
internal static class CliHarness
{
    public static CliRunResult Run(string[] args, bool stdoutIsConsole = false, string stdin = "")
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var host = new CliHost(stdout, stderr, new StringReader(stdin), stdoutIsConsole);
        var exitCode = host.RunAsync(args, CancellationToken.None).GetAwaiter().GetResult();
        return new CliRunResult(exitCode, stdout.ToString(), stderr.ToString());
    }

    public static CliRunResult RunExe(params string[] args)
    {
        var exeName = OperatingSystem.IsWindows() ? "dawmerge.exe" : "dawmerge";
        var exePath = Path.Combine(AppContext.BaseDirectory, exeName);
        Assert.True(File.Exists(exePath), $"The dawmerge executable was not found at '{exePath}'.");
        var startInfo = new ProcessStartInfo
        {
            FileName = exePath,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var arg in args)
        {
            startInfo.ArgumentList.Add(arg);
        }

        using var process = Process.Start(startInfo)
            ?? throw new InvalidOperationException("Failed to start the dawmerge executable.");
        process.StandardInput.Close();
        var stdoutTask = process.StandardOutput.ReadToEndAsync();
        var stderrTask = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(30_000))
        {
            process.Kill(entireProcessTree: true);
            throw new TimeoutException("The dawmerge executable did not exit within 30 seconds.");
        }

        Task.WaitAll(stdoutTask, stderrTask);
        return new CliRunResult(process.ExitCode, stdoutTask.Result, stderrTask.Result);
    }

    public static JsonDocument ParseJsonObject(CliRunResult result)
    {
        var document = JsonDocument.Parse(result.Stdout);
        if (document.RootElement.ValueKind != JsonValueKind.Object)
        {
            document.Dispose();
            throw new InvalidOperationException("Expected exactly one JSON object on stdout.");
        }

        return document;
    }

    public static string WriteBytes(TestDirectory directory, string relativePath, byte[] bytes)
    {
        ArgumentNullException.ThrowIfNull(directory);
        ArgumentNullException.ThrowIfNull(bytes);
        var path = directory.PathOf(relativePath);
        var parent = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(parent))
        {
            Directory.CreateDirectory(parent);
        }

        File.WriteAllBytes(path, bytes);
        return path;
    }

    public static string WriteText(TestDirectory directory, string relativePath, string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return WriteBytes(directory, relativePath, Encoding.UTF8.GetBytes(text));
    }

    public static (string BasePath, string OursPath, string TheirsPath, string OutPath) WriteMergeInputs(
        TestDirectory directory,
        string fileName,
        byte[] baseBytes,
        byte[] oursBytes,
        byte[] theirsBytes)
    {
        ArgumentNullException.ThrowIfNull(directory);
        var basePath = WriteBytes(directory, "in/base-" + fileName, baseBytes);
        var oursPath = WriteBytes(directory, "in/ours-" + fileName, oursBytes);
        var theirsPath = WriteBytes(directory, "in/theirs-" + fileName, theirsBytes);
        var outPath = directory.PathOf("out/" + fileName);
        return (basePath, oursPath, theirsPath, outPath);
    }

    public static CommandSpec SpecFor(string verb)
    {
        ArgumentNullException.ThrowIfNull(verb);
        foreach (var command in CliHost.DefaultCommands)
        {
            if (string.Equals(command.Name, verb, StringComparison.Ordinal))
            {
                return command;
            }
        }

        throw new InvalidOperationException($"Unknown command '{verb}'.");
    }
}
