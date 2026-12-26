using ConflictResolutionEngine.Core.Config;
using ConflictResolutionEngine.Tests.Fixtures;

namespace ConflictResolutionEngine.Tests.Vcs;

/// <summary>Shared Perforce shim rules for the resolve and trigger tests.</summary>
internal static class P4TestSupport
{
    public const string DepotPath = "//depot/projects/project.als";
    public const string AlsDepotPath = "//depot/projects/project.als";

    public static DawmergeConfig ConfigFor(FakeP4Shim shim)
    {
        return DawmergeConfig.Default with
        {
            Perforce = PerforceConfig.Default with
            {
                P4Executable = shim.Executable,
                TimeoutSeconds = 30,
            },
        };
    }

    public static void AddPreview(
        FakeP4Shim shim,
        string clientFile,
        string depotPath,
        string? theirsRevision)
    {
        var revLine = theirsRevision is null ? string.Empty : $"... theirsRev {theirsRevision}\n";
        shim.AddRule(
            ["-ztag", "resolve", "-n", clientFile],
            stdout: $"... clientFile {clientFile}\n... depotFile {depotPath}\n... theirsFile {depotPath}\n{revLine}... op vs\n");
    }

    public static void AddTheirs(FakeP4Shim shim, string depotPath, string revision, byte[] bytes)
    {
        shim.AddFileRule(["print", "-q", depotPath + "#" + revision], bytes);
    }

    public static void AddBaseResolve(FakeP4Shim shim, string clientFile, string baseChange)
    {
        shim.AddRule(["-ztag", "resolve", "-o", clientFile], stdout: $"... baseChange {baseChange}\n");
    }

    public static void AddFiles(FakeP4Shim shim, string depotPath, string change, string revision)
    {
        shim.AddRule(
            ["files", depotPath + "@=" + change],
            stdout: $"{depotPath}#{revision} change {change} by user@client (text)\n");
    }

    public static void AddPrint(FakeP4Shim shim, string spec, byte[] bytes)
    {
        shim.AddFileRule(["print", "-q", spec], bytes);
    }

    public static void AddAccept(FakeP4Shim shim, string clientFile)
    {
        shim.AddRule(["resolve", "-ay", clientFile], stdout: string.Empty);
    }

    public static void AddHave(FakeP4Shim shim, string clientFile, string revision)
    {
        shim.AddRule(["have", clientFile], stdout: $"{clientFile}#{revision} change 1 by user@client (text)\n");
    }
}
