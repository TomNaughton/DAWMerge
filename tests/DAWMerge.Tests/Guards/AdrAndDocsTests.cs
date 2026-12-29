using System.Xml.Linq;

namespace DAWMerge.Tests.Guards;

/// <summary>
/// Documentation and layout rails: AGENTS.md states the invariants and the build protocol, every
/// plan referenced from the master plan exists, and the solution carries all eight source projects
/// plus the single test project.
/// </summary>
public sealed class AdrAndDocsTests
{
    private static readonly string[] RequiredInvariantKeywords =
    [
        "No silent loss",
        "No guessing inside opaque bytes",
        "No audio claim without audio evidence",
        "Local-first",
        "Permissive licences only",
        "Deterministic + atomic",
        "Plugins are code",
    ];

    [Fact]
    public void AgentsMd_MentionsEveryInvariantAndProtocol()
    {
        var path = Path.Combine(TestPaths.RepoRoot, "AGENTS.md");
        Assert.True(File.Exists(path), "AGENTS.md is missing.");
        var text = File.ReadAllText(path);

        foreach (var keyword in RequiredInvariantKeywords)
        {
            Assert.Contains(keyword, text, StringComparison.Ordinal);
        }

        Assert.Contains("Conventional Commits", text, StringComparison.Ordinal);
        Assert.Contains("feat/step-NN-", text, StringComparison.Ordinal);
        Assert.Contains("dotnet build DAWMerge.slnx -c Release", text, StringComparison.Ordinal);
        Assert.Contains("dotnet test --solution DAWMerge.slnx -c Release --no-build", text, StringComparison.Ordinal);
        Assert.Contains("MIT", text, StringComparison.Ordinal);
        Assert.Contains("synthetic", text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("implementation_plan.md", text, StringComparison.Ordinal);
    }

    [Fact]
    public void PlanFilesReferencedFromImplementationPlan_Exist()
    {
        var indexPath = Path.Combine(TestPaths.RepoRoot, "implementation_plan.md");
        Assert.True(File.Exists(indexPath), "implementation_plan.md is missing.");

        var references = ExtractPlanReferences(File.ReadAllText(indexPath)).ToArray();
        Assert.NotEmpty(references);

        foreach (var relativePath in references)
        {
            var fullPath = Path.Combine(TestPaths.RepoRoot, relativePath.Replace('/', Path.DirectorySeparatorChar));
            Assert.True(File.Exists(fullPath), $"Plan file referenced from implementation_plan.md is missing: {relativePath}");
        }
    }

    [Fact]
    public void BootstrapDocuments_Exist()
    {
        string[] requiredDocuments =
        [
            "README.md",
            "THIRD_PARTY_NOTICES.md",
            "docs/adr/0001-dotnet10-cli-zero-runtime-deps.md",
            "docs/adr/0002-lossless-text-splice-patching.md",
        ];

        foreach (var relativePath in requiredDocuments)
        {
            var fullPath = Path.Combine(TestPaths.RepoRoot, relativePath.Replace('/', Path.DirectorySeparatorChar));
            Assert.True(File.Exists(fullPath), $"Missing bootstrap document: {relativePath}");
        }
    }

    [Fact]
    public void Solution_ContainsNineSourceProjectsAndOneTestProject()
    {
        var solutionPath = Path.Combine(TestPaths.RepoRoot, "DAWMerge.slnx");
        Assert.True(File.Exists(solutionPath), "DAWMerge.slnx is missing.");

        var document = XDocument.Load(solutionPath);
        var projects = document.Descendants()
            .Where(static element => element.Name.LocalName == "Project")
            .Select(static element => element.Attribute("Path")?.Value ?? string.Empty)
            .ToArray();

        var totalCount = projects.Length;
        var sourceCount = projects.Count(static project => project.StartsWith("src/", StringComparison.Ordinal));
        var testCount = projects.Count(static project => project.StartsWith("tests/", StringComparison.Ordinal));

        Assert.Equal(10, totalCount);
        Assert.Equal(9, sourceCount);
        Assert.Equal(1, testCount);
        foreach (var layer in new[] { "Core", "Native", "Formats", "PluginState", "Audio", "Engine", "Vcs", "Cli", "Desktop" })
        {
            Assert.Contains($"src/DAWMerge.{layer}/DAWMerge.{layer}.csproj", projects);
        }

        Assert.Contains("tests/DAWMerge.Tests/DAWMerge.Tests.csproj", projects);

        foreach (var project in projects)
        {
            var fullPath = Path.Combine(TestPaths.RepoRoot, project.Replace('/', Path.DirectorySeparatorChar));
            Assert.True(File.Exists(fullPath), $"Solution references a missing project: {project}");
        }
    }

    private static IEnumerable<string> ExtractPlanReferences(string markdown)
    {
        const string marker = "](plans/";
        var index = markdown.IndexOf(marker, StringComparison.Ordinal);
        while (index >= 0)
        {
            var start = index + 2;
            var end = markdown.IndexOf(')', start);
            if (end < 0)
            {
                yield break;
            }

            var target = markdown[start..end];
            if (target.EndsWith(".md", StringComparison.OrdinalIgnoreCase))
            {
                yield return target;
            }

            index = markdown.IndexOf(marker, end, StringComparison.Ordinal);
        }
    }
}
