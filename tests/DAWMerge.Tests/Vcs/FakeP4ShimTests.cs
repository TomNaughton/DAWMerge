using DAWMerge.Tests.Fixtures;

namespace DAWMerge.Tests.Vcs;

/// <summary>
/// The POSIX <c>p4</c> shim is launched directly by <c>PerforceClient</c> (no shell), so it must
/// carry the execute bit; without it every Perforce test fails on Linux with a launch error.
/// </summary>
public sealed class FakeP4ShimTests
{
    [Fact]
    public void WindowsShim_IsTheCmdWrapper()
    {
        using var shim = new FakeP4Shim();

        if (OperatingSystem.IsWindows())
        {
            Assert.EndsWith("p4.cmd", shim.Executable, StringComparison.Ordinal);
        }
        else
        {
            Assert.EndsWith("p4", shim.Executable, StringComparison.Ordinal);
        }

        Assert.True(File.Exists(shim.Executable), $"Shim executable is missing: {shim.Executable}");
    }

    [Fact]
    public void PosixShim_IsExecutable()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        using var shim = new FakeP4Shim();
        var mode = File.GetUnixFileMode(shim.Executable);

        Assert.True(
            mode.HasFlag(UnixFileMode.UserExecute),
            $"The p4 shim '{shim.Executable}' is not executable (mode: {mode}).");
        Assert.True(mode.HasFlag(UnixFileMode.UserRead), $"The p4 shim '{shim.Executable}' is not readable (mode: {mode}).");
    }
}
