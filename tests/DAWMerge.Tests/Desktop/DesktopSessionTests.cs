using DAWMerge.Desktop;

namespace DAWMerge.Tests.Desktop;

public sealed class DesktopSessionTests
{
    private static string Key(string html)
    {
        const string marker = "const capability='";
        Assert.Contains(marker, html, StringComparison.Ordinal);
        return html.Substring(html.IndexOf(marker, StringComparison.Ordinal) + marker.Length, 64);
    }

    [Fact]
    public void Window_IsSelfContainedAndIgnoresOtherWindows()
    {
        using var first = new DesktopSession(true);
        using var other = new DesktopSession(true);
        var html = first.Document();
        Assert.Contains("default-src 'none'", html, StringComparison.Ordinal);
        Assert.DoesNotContain("src=\"", html, StringComparison.Ordinal);
        Assert.DoesNotContain("connectNative", html, StringComparison.Ordinal);
        Assert.DoesNotContain("id=\"wave\"", html, StringComparison.Ordinal);
        Assert.Contains("id=\"scope\"", html, StringComparison.Ordinal);
        const string ready = "{\"action\":\"ready\"}";
        first.Receive(ready);
        first.Receive(Key(other.Document()) + ready);
        Assert.False(first.Ready);
        first.Receive(Key(html) + ready);
        Assert.True(first.ShouldExit);
    }

    [Fact]
    public void Close_ProtectsOutstandingDecisions()
    {
        using var session = new DesktopSession(false);
        var key = Key(session.Document());
        Assert.True(session.CanClose());
        session.Receive(key + "{\"action\":\"dirty\"}");
        Assert.False(session.CanClose());
        Assert.Contains("requestClose", session.Poll(), StringComparison.Ordinal);
        Assert.False(session.ShouldExit);
        session.Receive(key + "{\"action\":\"clean\"}");
        Assert.True(session.CanClose());
        session.Receive(key + "{\"action\":\"dirty\"}");
        session.Receive(key + "{\"action\":\"close\"}");
        Assert.True(session.ShouldExit);
    }
}
