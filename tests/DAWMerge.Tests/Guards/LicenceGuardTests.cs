namespace DAWMerge.Tests.Guards;

/// <summary>
/// Invariant: permissive licences only — applied to the project itself. The repository ships the
/// Apache-2.0 <c>LICENSE</c>, a <c>NOTICE</c>, a DCO-based <c>CONTRIBUTING.md</c>, the funding
/// configuration and the ADR that records the decision. The guard fails if the root licence
/// disappears or gains a copyleft or source-available marker.
/// </summary>
public sealed class LicenceGuardTests
{
    private const string LicenceAdr = "docs/adr/0007-project-licence-apache-2-0.md";

    private static readonly string[] RequiredLicencePhrases =
    [
        "Apache License",
        "Version 2.0, January 2004",
        "TERMS AND CONDITIONS FOR USE, REPRODUCTION, AND DISTRIBUTION",
        "Grant of Copyright License",
        "Grant of Patent License",
        "4. Redistribution.",
        "7. Disclaimer of Warranty.",
        "8. Limitation of Liability.",
        "END OF TERMS AND CONDITIONS",
    ];

    private static readonly string[] ForbiddenLicenceMarkers =
    [
        "GNU General Public License",
        "GNU Lesser General Public License",
        "GNU Affero General Public License",
        "Server Side Public License",
        "Business Source License",
        "Elastic License",
        "PolyForm",
        "Commons Clause",
    ];

    [Fact]
    public void RootLicence_ExistsAndIsApache2()
    {
        var text = ReadRepoFile("LICENSE");

        foreach (var phrase in RequiredLicencePhrases)
        {
            Assert.Contains(phrase, text, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void RootLicence_ContainsNoCopyleftOrSourceAvailableMarker()
    {
        var text = ReadRepoFile("LICENSE");

        foreach (var marker in ForbiddenLicenceMarkers)
        {
            Assert.DoesNotContain(marker, text, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public void Notice_StatesTheProjectLicenceAndPointsAtThirdPartyNotices()
    {
        var text = ReadRepoFile("NOTICE");

        Assert.Contains("dawmerge", text, StringComparison.Ordinal);
        Assert.Contains("Apache License, Version 2.0", text, StringComparison.Ordinal);
        Assert.Contains("THIRD_PARTY_NOTICES.md", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Contributing_DocumentsDcoSignOffAndTheVerificationGate()
    {
        var text = ReadRepoFile("CONTRIBUTING.md");

        Assert.Contains("Apache License 2.0", text, StringComparison.Ordinal);
        Assert.Contains("Developer Certificate of Origin", text, StringComparison.Ordinal);
        Assert.Contains("Signed-off-by:", text, StringComparison.Ordinal);
        Assert.Contains("git commit -s", text, StringComparison.Ordinal);
        Assert.Contains("Conventional Commits", text, StringComparison.Ordinal);
        Assert.Contains("dotnet build DAWMerge.slnx -c Release", text, StringComparison.Ordinal);
        Assert.Contains("dotnet test --solution DAWMerge.slnx -c Release --no-build", text, StringComparison.Ordinal);
        Assert.Contains("synthetic", text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void FundingConfiguration_ExistsAndDeclaresASponsorTarget()
    {
        var text = ReadRepoFile(".github/FUNDING.yml");

        Assert.Contains("github:", text, StringComparison.Ordinal);
    }

    [Fact]
    public void LicenceAdr_ExistsAndIsLinkedFromTheReadme()
    {
        var adr = ReadRepoFile(LicenceAdr);
        Assert.Contains("Apache License, Version 2.0", adr, StringComparison.Ordinal);

        var readme = ReadRepoFile("README.md");
        Assert.Contains("(LICENSE)", readme, StringComparison.Ordinal);
        Assert.Contains("(CONTRIBUTING.md)", readme, StringComparison.Ordinal);
        Assert.Contains($"({LicenceAdr})", readme, StringComparison.Ordinal);
    }

    private static string ReadRepoFile(string relativePath)
    {
        var fullPath = Path.Combine(TestPaths.RepoRoot, relativePath.Replace('/', Path.DirectorySeparatorChar));
        Assert.True(File.Exists(fullPath), $"Required repository file is missing: {relativePath}");
        return File.ReadAllText(fullPath);
    }
}
