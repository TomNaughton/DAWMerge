namespace ConflictResolutionEngine.Tests.Guards;

/// <summary>
/// Invariant: local-first — zero network code anywhere in <c>src/**</c>. The guard scans every
/// source and project file for network API tokens and for conditionally compiled network blocks.
/// </summary>
public sealed class ZeroNetworkGuardTests
{
    private static readonly string[] ForbiddenTokens =
    [
        "System.Net",
        "HttpClient",
        "HttpMessageHandler",
        "WebRequest",
        "WebClient",
        "Socket",
        "TcpClient",
        "UdpClient",
        "Dns.",
        "SmtpClient",
        "System.Net.WebSockets",
    ];

    private static IEnumerable<string> SrcSourceAndProjectFiles()
    {
        return GuardFiles.Under(TestPaths.SrcRoot, "*.cs")
            .Concat(GuardFiles.Under(TestPaths.SrcRoot, "*.csproj"));
    }

    [Fact]
    public void Src_IsNotEmpty()
    {
        Assert.NotEmpty(SrcSourceAndProjectFiles());
    }

    [Fact]
    public void SrcSourcesAndProjects_ContainNoNetworkApiTokens()
    {
        foreach (var file in SrcSourceAndProjectFiles())
        {
            var text = File.ReadAllText(file);
            foreach (var token in ForbiddenTokens)
            {
                Assert.False(
                    text.Contains(token, StringComparison.Ordinal),
                    $"'{file}' contains forbidden network token '{token}'.");
            }
        }
    }

    [Fact]
    public void SrcSources_ContainNoConditionalNetworkCompilation()
    {
        foreach (var file in SrcSourceAndProjectFiles())
        {
            foreach (var line in File.ReadLines(file))
            {
                if (IsConditionalNetworkLine(line))
                {
                    Assert.Fail($"'{file}' contains #if-guarded NETWORK code: {line.Trim()}");
                }
            }
        }
    }

    private static bool IsConditionalNetworkLine(string line)
    {
        var trimmed = line.TrimStart();
        if (trimmed.Length == 0 || trimmed[0] != '#')
        {
            return false;
        }

        var directive = trimmed[1..].TrimStart();
        var isConditional = directive.StartsWith("if", StringComparison.Ordinal)
            || directive.StartsWith("elif", StringComparison.Ordinal);
        return isConditional && directive.Contains("NETWORK", StringComparison.OrdinalIgnoreCase);
    }
}
