using System.Text;
using System.Text.Json.Nodes;
using DAWMerge.Tests.Core;

namespace DAWMerge.Tests.Fixtures;

/// <summary>
/// Stand-in for the Perforce CLI: writes <c>p4.cmd</c> (Windows) or <c>p4</c> (POSIX) plus
/// <c>fake-p4.ps1</c>, a <c>scenario.json</c> mapping argv patterns to canned stdout/stderr/exit
/// codes and printed file bytes, and an <c>invocations.log</c> recording every invocation.
/// </summary>
public sealed class FakeP4Shim : IDisposable
{
    private readonly TestDirectory _directory;
    private readonly List<FakeP4Rule> _rules = [];
    private readonly string _shimDirectory;
    private readonly string _logPath;
    private readonly string _scenarioPath;

    public FakeP4Shim()
    {
        _directory = new TestDirectory();
        _shimDirectory = _directory.PathOf("shim");
        Directory.CreateDirectory(_shimDirectory);
        _logPath = Path.Combine(_shimDirectory, "invocations.log");
        _scenarioPath = Path.Combine(_shimDirectory, "scenario.json");
        WriteScripts();
        Executable = OperatingSystem.IsWindows()
            ? Path.Combine(_shimDirectory, "p4.cmd")
            : Path.Combine(_shimDirectory, "p4");
        WriteScenario();
    }

    public string Executable { get; }

    public IReadOnlyList<string[]> Invocations
    {
        get
        {
            if (!File.Exists(_logPath))
            {
                return [];
            }

            var invocations = new List<string[]>();
            foreach (var line in File.ReadAllLines(_logPath))
            {
                if (line.Length == 0)
                {
                    continue;
                }

                invocations.Add(line.Split('|'));
            }

            return invocations;
        }
    }

    public void AddRule(
        IReadOnlyList<string> args,
        string? stdout = null,
        int exitCode = 0,
        string? stderr = null)
    {
        ArgumentNullException.ThrowIfNull(args);
        _rules.Add(new FakeP4Rule(args.ToArray(), stdout, null, stderr, exitCode));
        WriteScenario();
    }

    public void AddFileRule(IReadOnlyList<string> args, string sourcePath, int exitCode = 0)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentException.ThrowIfNullOrEmpty(sourcePath);
        var fileName = "stdout-" + _rules.Count.ToString(System.Globalization.CultureInfo.InvariantCulture) + ".bin";
        File.Copy(sourcePath, Path.Combine(_shimDirectory, fileName), overwrite: true);
        _rules.Add(new FakeP4Rule(args.ToArray(), null, fileName, null, exitCode));
        WriteScenario();
    }

    public void AddFileRule(IReadOnlyList<string> args, byte[] bytes, int exitCode = 0)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(bytes);
        var fileName = "stdout-" + _rules.Count.ToString(System.Globalization.CultureInfo.InvariantCulture) + ".bin";
        File.WriteAllBytes(Path.Combine(_shimDirectory, fileName), bytes);
        _rules.Add(new FakeP4Rule(args.ToArray(), null, fileName, null, exitCode));
        WriteScenario();
    }

    /// <summary>True when an invocation's leading arguments match <paramref name="prefix"/>.</summary>
    public bool WasInvoked(params string[] prefix)
    {
        return CountInvocations(prefix) > 0;
    }

    public int CountInvocations(params string[] prefix)
    {
        ArgumentNullException.ThrowIfNull(prefix);
        var count = 0;
        foreach (var invocation in Invocations)
        {
            if (invocation.Length < prefix.Length)
            {
                continue;
            }

            var matched = true;
            for (var index = 0; index < prefix.Length; index++)
            {
                if (!string.Equals(invocation[index], prefix[index], StringComparison.Ordinal))
                {
                    matched = false;
                    break;
                }
            }

            if (matched)
            {
                count++;
            }
        }

        return count;
    }

    public void Dispose()
    {
        _directory.Dispose();
    }

    private sealed record FakeP4Rule(string[] Args, string? Stdout, string? StdoutFile, string? Stderr, int ExitCode);

    private void WriteScenario()
    {
        var rules = new JsonArray();
        foreach (var rule in _rules)
        {
            var args = new JsonArray();
            foreach (var argument in rule.Args)
            {
                args.Add(argument);
            }

            var node = new JsonObject
            {
                ["args"] = args,
                ["exitCode"] = rule.ExitCode,
            };
            if (rule.Stdout is not null)
            {
                node["stdout"] = rule.Stdout;
            }

            if (rule.StdoutFile is not null)
            {
                node["stdoutFile"] = rule.StdoutFile;
            }

            if (rule.Stderr is not null)
            {
                node["stderr"] = rule.Stderr;
            }

            rules.Add(node);
        }

        var scenario = new JsonObject { ["rules"] = rules };
        File.WriteAllText(
            _scenarioPath,
            scenario.ToJsonString(),
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
    }

    private void WriteScripts()
    {
        var ps1 = """
            $ErrorActionPreference = 'Stop'
            $dir = Split-Path -Parent $MyInvocation.MyCommand.Path
            $logPath = Join-Path $dir 'invocations.log'
            $line = (@($args) -join '|')
            Add-Content -LiteralPath $logPath -Value $line -Encoding UTF8
            $scenario = Get-Content -Raw -LiteralPath (Join-Path $dir 'scenario.json') | ConvertFrom-Json
            $argv = @($args)
            foreach ($rule in @($scenario.rules)) {
              $pattern = @($rule.args)
              if ($pattern.Count -ne $argv.Count) { continue }
              $matched = $true
              for ($i = 0; $i -lt $pattern.Count; $i++) {
                if ($pattern[$i] -ne '*' -and $pattern[$i] -cne $argv[$i]) { $matched = $false; break }
              }
              if (-not $matched) { continue }
              if ($rule.stderr) { [Console]::Error.WriteLine([string]$rule.stderr) }
              $out = [Console]::OpenStandardOutput()
              if ($rule.stdoutFile) {
                $bytes = [System.IO.File]::ReadAllBytes((Join-Path $dir ([string]$rule.stdoutFile)))
                $out.Write($bytes, 0, $bytes.Length)
              } elseif ($null -ne $rule.stdout) {
                $bytes = [System.Text.Encoding]::UTF8.GetBytes([string]$rule.stdout)
                $out.Write($bytes, 0, $bytes.Length)
              }
              $out.Flush()
              exit ([int]$rule.exitCode)
            }
            exit 0
            """;
        var utf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        File.WriteAllText(Path.Combine(_shimDirectory, "fake-p4.ps1"), ps1, utf8);
        var cmd = "@echo off\r\npwsh -NoProfile -NonInteractive -ExecutionPolicy Bypass -File \"%~dp0fake-p4.ps1\" %*\r\n";
        File.WriteAllText(Path.Combine(_shimDirectory, "p4.cmd"), cmd, utf8);
        var sh = "#!/bin/sh\nexec pwsh -NoProfile -NonInteractive -File \"$(dirname \"$0\")/fake-p4.ps1\" \"$@\"\n";
        var posixShimPath = Path.Combine(_shimDirectory, "p4");
        File.WriteAllText(posixShimPath, sh, utf8);
        if (!OperatingSystem.IsWindows())
        {
            // PerforceClient launches p4 directly (UseShellExecute = false), so without the execute
            // bit the shim cannot start and every Perforce test exits with a launch failure.
            File.SetUnixFileMode(
                posixShimPath,
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
                | UnixFileMode.GroupRead | UnixFileMode.GroupExecute
                | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
        }
    }
}
