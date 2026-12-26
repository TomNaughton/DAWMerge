using System.Xml.Linq;

namespace ConflictResolutionEngine.Tests.Guards;

/// <summary>
/// Invariant: permissive licences only — no runtime NuGet packages and no direct third-party DLL
/// references. The only declared package is the test-only <c>xunit.v3</c>.
/// </summary>
public sealed class PermissiveDependencyGuardTests
{
    private static readonly string[] AllowedPackageIds = ["xunit.v3"];

    private const string AllowedPackageVersion = "4.0.4";

    private static string TestProjectPath => Path.Combine(
        TestPaths.TestsRoot,
        "ConflictResolutionEngine.Tests",
        "ConflictResolutionEngine.Tests.csproj");

    [Fact]
    public void OnlyTestProject_DeclaresPackageReferences_AndOnlyXunitV3()
    {
        var projectFiles = GuardFiles.Under(TestPaths.RepoRoot, "*.csproj");
        Assert.NotEmpty(projectFiles);
        Assert.Contains(projectFiles, static file => file.EndsWith("ConflictResolutionEngine.Tests.csproj", StringComparison.OrdinalIgnoreCase));

        foreach (var projectFile in projectFiles)
        {
            var document = XDocument.Load(projectFile);
            var packageIds = document.Descendants()
                .Where(static element => element.Name.LocalName == "PackageReference")
                .Select(static element => element.Attribute("Include")?.Value ?? string.Empty)
                .ToArray();

            if (projectFile.Equals(TestProjectPath, StringComparison.OrdinalIgnoreCase))
            {
                Assert.NotEmpty(packageIds);
                Assert.All(packageIds, static id => Assert.Contains(id, AllowedPackageIds, StringComparer.Ordinal));
                continue;
            }

            var count = packageIds.Length;
            Assert.True(
                count == 0,
                $"'{projectFile}' declares PackageReference entries ({string.Join(", ", packageIds)}); only the test project may reference {string.Join(", ", AllowedPackageIds)}.");
        }
    }

    [Fact]
    public void NoProject_ReferencesThirdPartyAssemblies()
    {
        foreach (var projectFile in GuardFiles.Under(TestPaths.RepoRoot, "*.csproj"))
        {
            var document = XDocument.Load(projectFile);
            var assemblyReferences = document.Descendants()
                .Where(static element => element.Name.LocalName == "Reference" && element.Attribute("Include") is not null)
                .Select(static element => element.Attribute("Include")!.Value)
                .ToArray();

            var count = assemblyReferences.Length;
            Assert.True(
                count == 0,
                $"'{projectFile}' contains direct assembly Reference entries: {string.Join(", ", assemblyReferences)}");
        }
    }

    [Fact]
    public void CentralPackageManagement_AllowsOnlyXunitV3AtPinnedVersion()
    {
        var propsPath = Path.Combine(TestPaths.RepoRoot, "Directory.Packages.props");
        Assert.True(File.Exists(propsPath), "Directory.Packages.props is missing.");

        var document = XDocument.Load(propsPath);
        var manageCentrally = document.Descendants()
            .SingleOrDefault(static element => element.Name.LocalName == "ManagePackageVersionsCentrally");
        Assert.NotNull(manageCentrally);
        Assert.True(
            string.Equals(manageCentrally.Value, "true", StringComparison.OrdinalIgnoreCase),
            "Central Package Management must be enabled.");

        var packageVersions = document.Descendants()
            .Where(static element => element.Name.LocalName == "PackageVersion")
            .ToArray();
        var packageCount = packageVersions.Length;
        Assert.Equal(1, packageCount);

        var package = packageVersions[0];
        Assert.Equal(AllowedPackageIds[0], package.Attribute("Include")?.Value);
        Assert.Equal(AllowedPackageVersion, package.Attribute("Version")?.Value);
    }
}
