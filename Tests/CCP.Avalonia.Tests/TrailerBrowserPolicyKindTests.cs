using ConditioningControlPanel.Avalonia.Platform;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>ccp-bugs #1903: a WebView2 process that restarts by itself is not a dead page, so no game window closes or
/// relaunches on it (WPF twin: TcHostRules.ProcessFailed).</summary>
public sealed class TrailerBrowserPolicyKindTests
{
    [Theory]
    [InlineData("GpuProcessExited")]
    [InlineData("UtilityProcessExited")]
    [InlineData("PpapiPluginProcessExited")]
    [InlineData("PpapiBrokerProcessExited")]
    public void A_process_WebView2_restarts_by_itself_is_not_a_failure(string kind)
        => Assert.True(TrailerBrowserPolicy.RecoversByItself(kind));

    [Theory]
    [InlineData("BrowserProcessExited")]
    [InlineData("RenderProcessExited")]
    [InlineData("RenderProcessUnresponsive")]
    [InlineData("FrameRenderProcessExited")]
    [InlineData("SandboxHelperProcessExited")]
    [InlineData("UnknownProcessExited")]
    public void A_dead_page_or_browser_is_still_a_failure(string kind)
        => Assert.False(TrailerBrowserPolicy.RecoversByItself(kind));

    [Fact]
    public void The_Windows_watch_asks_the_rule_before_it_reports_a_failure()
    {
        var dir = new System.IO.DirectoryInfo(System.AppContext.BaseDirectory);
        const string rel = "CCP.Avalonia/Platform/TrailerBrowserPolicy.cs";
        while (dir != null && !System.IO.File.Exists(System.IO.Path.Combine(dir.FullName, rel))) dir = dir.Parent;
        Assert.NotNull(dir);
        var src = System.IO.File.ReadAllText(System.IO.Path.Combine(dir!.FullName, rel));
        var at = src.IndexOf("callback = (_, e) =>", System.StringComparison.Ordinal);
        Assert.True(at >= 0);
        var body = src.Substring(at, 400);
        var rule = body.IndexOf("RecoversByItself(e.ProcessFailedKind.ToString())", System.StringComparison.Ordinal);
        Assert.True(rule >= 0 && rule < body.IndexOf("failed()", System.StringComparison.Ordinal));
    }
}
