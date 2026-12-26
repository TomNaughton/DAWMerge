namespace ConflictResolutionEngine.Tests.Guards;

/// <summary>
/// Invariants: permissive licences only and plugins are code — no forbidden binary/SDK references
/// in <c>src/**</c>, and every process launch lives in an explicitly allowlisted file.
/// </summary>
public sealed class NoForbiddenBinariesTests
{
    private static readonly string[] ForbiddenTokens = ["ffmpeg", "ffprobe", "vst3sdk", "JUCE"];

    private static readonly string[] ProcessAllowlist =
    [
        "Vcs/Git/GitProcess.cs",
        "Vcs/Perforce/PerforceClient.cs",
        "PluginState/Clap/ClapProbeSession.cs",
        "Engine/PluginRenderProbe.cs",
        "Cli/Commands/HearCommand.cs",
        "Cli/Commands/ReportCommand.cs",
    ];

    [Fact]
    public void Src_ContainsNoForbiddenBinaryOrSdkReferences()
    {
        foreach (var file in GuardFiles.Under(TestPaths.SrcRoot, "*"))
        {
            var text = File.ReadAllText(file);
            foreach (var token in ForbiddenTokens)
            {
                Assert.False(
                    text.Contains(token, StringComparison.OrdinalIgnoreCase),
                    $"'{file}' mentions forbidden dependency '{token}'.");
            }
        }
    }

    [Fact]
    public void ProcessApi_IsUsedOnlyInAllowlistedFiles()
    {
        foreach (var file in GuardFiles.Under(TestPaths.SrcRoot, "*.cs"))
        {
            if (!UsesProcessApi(File.ReadAllText(file)))
            {
                continue;
            }

            var relativePath = GuardFiles.RelativeToSrc(file);
            Assert.True(
                IsAllowlisted(relativePath),
                $"System.Diagnostics.Process is used outside the allowlist: 'src/{relativePath}'.");
        }
    }

    private static bool UsesProcessApi(string text)
    {
        return text.Contains("System.Diagnostics", StringComparison.Ordinal)
            && (GuardFiles.ContainsIdentifier(text, "Process")
                || GuardFiles.ContainsIdentifier(text, "ProcessStartInfo"));
    }

    private static bool IsAllowlisted(string relativePath)
    {
        foreach (var entry in ProcessAllowlist)
        {
            if (relativePath.Equals(entry, StringComparison.OrdinalIgnoreCase)
                || relativePath.EndsWith("/" + entry, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }
}
