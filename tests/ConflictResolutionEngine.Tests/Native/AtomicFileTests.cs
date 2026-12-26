using System.Text;
using ConflictResolutionEngine.Native.Io;
using ConflictResolutionEngine.Tests.Core;

namespace ConflictResolutionEngine.Tests.Native;

public sealed class AtomicFileTests
{
    [Fact]
    public void WriteAllText_WritesUtf8WithoutBom_AndOverwrites()
    {
        using var directory = new TestDirectory();
        var path = directory.PathOf("project.als");

        AtomicFile.WriteAllText(path, "first é");
        Assert.Equal(new UTF8Encoding(false).GetBytes("first é"), File.ReadAllBytes(path));

        AtomicFile.WriteAllText(path, "second");
        Assert.Equal("second", File.ReadAllText(path));
        Assert.Empty(Directory.GetFiles(directory.Root, "*.dawmerge.tmp.*"));
    }

    [Fact]
    public void WriteAllBytes_WritesExactBytes()
    {
        using var directory = new TestDirectory();
        var path = directory.PathOf("data.bin");
        byte[] payload = [0, 1, 2, 255];

        AtomicFile.WriteAllBytes(path, payload);

        Assert.Equal(payload, File.ReadAllBytes(path));
        Assert.Empty(Directory.GetFiles(directory.Root, "*.dawmerge.tmp.*"));
    }

    [Fact]
    public void Failure_CleansUpTempFile_AndLeavesNoPartialTarget()
    {
        using var directory = new TestDirectory();
        var targetDirectory = Directory.CreateDirectory(directory.PathOf("existing-dir")).FullName;
        File.WriteAllText(Path.Combine(targetDirectory, "keep.txt"), "keep");

        var exception = Record.Exception(() => AtomicFile.WriteAllText(targetDirectory, "payload"));

        Assert.NotNull(exception);
        Assert.True(exception is IOException or UnauthorizedAccessException, exception.GetType().FullName);
        var files = Directory.GetFiles(targetDirectory).Select(Path.GetFileName).ToArray();
        Assert.Equal("keep.txt", Assert.Single(files));
        Assert.Empty(Directory.GetFiles(directory.Root, "*.dawmerge.tmp.*"));

        Assert.Throws<DirectoryNotFoundException>(
            () => AtomicFile.WriteAllText(directory.PathOf("missing/file.txt"), "x"));
        Assert.Empty(Directory.GetFiles(directory.Root, "*.dawmerge.tmp.*"));
    }

    [Fact]
    public void TempWorkspace_CreatesAndDisposesDirectory()
    {
        var workspace = TempWorkspace.Create("test-ws");
        var directory = workspace.DirectoryPath;

        Assert.True(Directory.Exists(directory));
        Assert.Contains("test-ws-", directory.Replace('\\', '/'), StringComparison.Ordinal);
        Assert.Equal(Path.Combine(directory, "a.bin"), workspace.PathOf("a.bin"));
        File.WriteAllText(workspace.PathOf("a.bin"), "x");

        workspace.Dispose();
        Assert.False(Directory.Exists(directory));
        workspace.Dispose();

        Assert.Throws<ArgumentException>(() => TempWorkspace.Create("bad/prefix"));
        Assert.Throws<ArgumentException>(() => TempWorkspace.Create(" "));
    }

    [Fact]
    public void PathSafety_AcceptsChildren_AndRejectsEscapes()
    {
        using var directory = new TestDirectory();
        var root = directory.Root;

        Assert.Equal(
            Path.GetFullPath(Path.Combine(root, "audio", "kick.wav")),
            PathSafety.EnsureUnder(root, "audio/kick.wav"));
        Assert.Equal(Path.GetFullPath(root), PathSafety.EnsureUnder(root, "."));
        Assert.Equal(
            Path.GetFullPath(Path.Combine(root, "a.txt")),
            PathSafety.EnsureUnder(root, Path.Combine(root, "a.txt")));

        Assert.Throws<ArgumentException>(() => PathSafety.EnsureUnder(root, "../outside.txt"));
        Assert.Throws<ArgumentException>(() => PathSafety.EnsureUnder(root, "a/../../outside.txt"));
        Assert.Throws<ArgumentException>(() => PathSafety.EnsureUnder(root, "a/../b.txt"));
        Assert.Throws<ArgumentException>(() => PathSafety.EnsureUnder(root, string.Empty));
        Assert.Throws<ArgumentException>(() => PathSafety.EnsureUnder(root, Path.Combine(Path.GetTempPath(), "outside.txt")));
    }

    [Fact]
    public void PathSafety_RejectsSymlinkEscapes()
    {
        using var directory = new TestDirectory();
        using var outside = new TestDirectory();
        var linkPath = directory.PathOf("link");
        try
        {
            Directory.CreateSymbolicLink(linkPath, outside.Root);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            Assert.Skip("Symbolic links are not available in this environment: " + exception.Message);
            return;
        }

        Assert.Throws<ArgumentException>(() => PathSafety.EnsureUnder(directory.Root, "link/file.txt"));
        Assert.Throws<ArgumentException>(() => PathSafety.EnsureUnder(directory.Root, linkPath));
    }
}
