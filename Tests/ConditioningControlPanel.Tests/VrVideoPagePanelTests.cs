using System;
using System.IO;
using System.Windows;
using CCP.Core.Vr;
using ConditioningControlPanel.Controls;
using ConditioningControlPanel.Services.Vr;
using Xunit;

namespace ConditioningControlPanel.Tests;

/// <summary>
/// The video's HypnoTube page as a visible, muted panel on the VR page in the playing card (owner decision 2026-12-10,
/// "Show it inside the VR page"; VR first, BRIEF-VRFIRST): when the panel closes, the panel's browser rules, and the wiring that
/// takes the page reader off the dashboard browser. No test here opens a browser or fetches HypnoTube.
/// </summary>
public class VrVideoPagePanelTests
{
    [Fact]
    public void The_panel_browser_stays_on_hypnotube_and_cuts_itself_to_the_scrolled_view()
    {
        Assert.True(VrVideoPageView.AllowsTopLevel("https://hypnotube.com/video/video-107110.html"));
        Assert.True(VrVideoPageView.AllowsTopLevel("https://www.hypnotube.com/video/video-107110.html"));
        Assert.False(VrVideoPageView.AllowsTopLevel("https://ads.example.com/click"));
        Assert.False(VrVideoPageView.AllowsTopLevel("http://hypnotube.com/"));
        Assert.False(VrVideoPageView.AllowsTopLevel(null));

        var panel = new Size(480, 270);
        Assert.Equal(new Rect(0, 0, 480, 270), VrVideoPageView.VisibleRect(new Rect(-100, -300, 1100, 900), panel));
        Assert.Equal(new Rect(0, 120, 480, 150), VrVideoPageView.VisibleRect(new Rect(-100, 120, 1100, 900), panel));
        Assert.Equal(new Rect(0, 0, 0, 0), VrVideoPageView.VisibleRect(new Rect(0, 400, 1100, 900), panel));

        Assert.Contains("--mute-audio", VrVideoPageView.BrowserArguments);
        Assert.Equal("browser_data_vrpage", VrVideoPageView.UserDataFolderName);
    }

    [Fact]
    public void The_panel_host_follows_the_webview_rules_and_reuses_the_one_page_reader()
    {
        var src = Read("Controls", "VrVideoPageView.cs");
        Assert.Contains("ScrolllerWebGate.Attach(core)", src);
        Assert.Contains("core.IsMuted = true", src);
        Assert.Contains("VrPageReader.Script", src);
        Assert.Contains("VrPageReader.PageUrlFor(videoId)", src);
        Assert.Contains("AdditionalBrowserArguments = BrowserArguments", src);
        Assert.Contains("NewWindowRequested", src);
        Assert.Contains("SetWindowRgn", src);
        foreach (var banned in new[] { "Minimized", ".Hide()", "Visibility.Hidden", "HttpClient", "AllowsTransparency = true" })
            Assert.DoesNotContain(banned, src);
        // The reader's script and its checks live in one place.
        Assert.DoesNotContain("plyr_player", src);
    }

    [Fact]
    public void The_page_opens_in_the_panel_never_the_dashboard_browser_and_closes_with_the_send()
    {
        var bridge = Read("MainWindow", "MainWindow.Vr.Bridge.cs");
        foreach (var banned in new[] { "NavigateToUrlInBrowser(", "FocusBrowserSurface(", "_browser", "ShowTab(\"settings\")" })
            Assert.DoesNotContain(banned, bridge);
        Assert.Contains("view.ShowVideoPage(page)", bridge);
        Assert.Contains("page.OpenAsync(id)", bridge);
        Assert.Contains("page.ReadAsync()", bridge);
        Assert.Contains("VrPageReader.WaitAsync(", bridge);
        // Stop, panic, Lockdown and sign-out all stop the bridge: the panel closes there, in flight or not.
        var stopped = bridge.Substring(bridge.IndexOf("internal void OnVrBridgeStopped()", StringComparison.Ordinal));
        Assert.True(stopped.IndexOf("CloseVrVideoPage();", StringComparison.Ordinal) < stopped.IndexOf("_vrInFlight", StringComparison.Ordinal));

        var send = Read("MainWindow", "MainWindow.Vr.Send.cs");
        var end = send.Substring(send.IndexOf("private void EndVrPlaying()", StringComparison.Ordinal));
        Assert.Contains("CloseVrVideoPage();", end.Substring(0, end.IndexOf('}')));
        var stop = send.Substring(send.IndexOf("private void OnVrStopPressed()", StringComparison.Ordinal));
        Assert.Contains("CloseVrVideoPage();", stop.Substring(0, stop.IndexOf('}')));
        // The page stays exactly while the playing card names its video.
        Assert.Contains("!(card != null && card.HasVideo && card.Track == page.VideoId)", send);
        Assert.Contains("if (_vrPageView?.VideoId != videoId) CancelVrResolve();", send);

        foreach (var lang in Directory.GetFiles(Path.GetDirectoryName(SourceRoots.FindProductFile("Localization", "Languages", "en.json"))!, "*.json"))
            Assert.Contains("\"vr_page_panel_caption\"", File.ReadAllText(lang));
    }

    private static string Read(params string[] parts) =>
        File.ReadAllText(Path.Combine(RepoRoot(), "ConditioningControlPanel", Path.Combine(parts)));

    private static string RepoRoot()
    {
        var dir = AppContext.BaseDirectory;
        while (dir != null && !File.Exists(Path.Combine(dir, "ConditioningControlPanel", "ConditioningControlPanel.csproj")))
            dir = Path.GetDirectoryName(dir);
        return dir ?? throw new InvalidOperationException("repo root not found");
    }
}
