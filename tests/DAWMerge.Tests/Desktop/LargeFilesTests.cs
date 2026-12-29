using DAWMerge.Tests.Fixtures;
using DAWMerge.Tests.Merge;
using DAWMerge.Vcs.Git;

namespace DAWMerge.Tests.Desktop;

public sealed class LargeFilesTests
{
    [Fact]
    public void Driver_UsesAllThreeCachedInputsAndReturnsARealPointer()
    {
        using var repo = new TempGitRepo();
        Assert.SkipWhen(!repo.RunGit("lfs", "version").Succeeded, "Git LFS is unavailable.");
        repo.RunGitOrThrow("lfs", "install", "--local");
        repo.WriteText(".gitattributes", "*.rpp filter=lfs diff=lfs merge=dawmerge -text\n");
        var fixture = new RppMergeFixture();
        var original = fixture.Base;
        var ours = fixture.EditTrackVolume(original, fixture.TrackA, 0.2);
        var theirs = fixture.EditTrackVolume(original, fixture.TrackB, 0.3);
        string Pointer(string file, byte[] bytes)
        {
            repo.Write(file, bytes);
            repo.RunGitOrThrow("add", "--", file);
            var blob = repo.Git.RunBytes(["show", ":" + file], repo.Root);
            Assert.True(blob.Succeeded);
            Assert.True(LargeFiles.IsPointer(blob.StdOut));
            return repo.Write(file + ".ptr", blob.StdOut);
        }

        var args = new GitDriverArgs(Pointer("base.rpp", original), Pointer("mix.rpp", ours),
            Pointer("other.rpp", theirs), 7, "mix.rpp");
        using var log = new StringWriter(System.Globalization.CultureInfo.InvariantCulture);
        var token = TestContext.Current.CancellationToken;
        var driver = new GitDriverCommand();
        Assert.True(driver.Run(repo.Root, args, log, token) == 0, log.ToString());
        var pointer = File.ReadAllBytes(args.OursPath);
        Assert.True(LargeFiles.IsPointer(pointer));
        var graph = fixture.Lift(LargeFiles.Materialize(repo.Root, pointer, token));
        Assert.Equal(0.2, MergeHarness.NumberField(graph, fixture.TrackA, fixture.VolumeField), 5);
        Assert.Equal(0.3, MergeHarness.NumberField(graph, fixture.TrackB, fixture.VolumeField), 5);
        repo.WriteText("other.rpp.ptr", "version https://git-lfs.github.com/spec/v1\noid sha256:" + new string('0', 64) + "\nsize 99\n");
        Assert.Equal(1, driver.Run(repo.Root, args, log, token));
        Assert.Equal(pointer, File.ReadAllBytes(args.OursPath));
    }
}
