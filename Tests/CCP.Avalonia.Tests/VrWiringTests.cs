using System;
using System.IO;
using System.Linq;
using ConditioningControlPanel.Avalonia.Views.Controls;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>
/// PORTED from WPF VrVideoPagePanelTests, VrSendWiringTests and VrWiringScanTests (7.4.7, lane zvr): the HypnoTube page panel
/// follows the owner rule on this head too (the real page, visible on the PC and muted, locked to hypnotube.com, read by the
/// one Core page reader, closed with the send), the VR page's send, pick and unpair wiring matches WPF, and the app starts
/// the service, the bridge and its stop paths (panic, sign-out, exit, a Prime change).
/// </summary>
public sealed class VrWiringTests
{
    [Fact]
    public void The_panel_browser_stays_on_hypnotube_and_keeps_one_argument_string()
    {
        Assert.True(VrVideoPageView.AllowsTopLevel(new Uri("https://hypnotube.com/video/video-107110.html")));
        Assert.True(VrVideoPageView.AllowsTopLevel(new Uri("https://www.hypnotube.com/video/video-107110.html")));
        Assert.False(VrVideoPageView.AllowsTopLevel(new Uri("https://ads.example.com/click")));
        Assert.False(VrVideoPageView.AllowsTopLevel(new Uri("http://hypnotube.com/")));
        Assert.False(VrVideoPageView.AllowsTopLevel(null));
        Assert.Contains("--mute-audio", VrVideoPageView.BrowserArguments);
        Assert.Equal("browser_data_vrpage", VrVideoPageView.UserDataFolderName);
    }

    [Fact]
    public void The_panel_host_is_the_apps_web_host_visible_muted_and_reuses_the_one_page_reader()
    {
        var src = Read("Views", "Controls", "VrVideoPageView.cs");
        // The one cross-platform web seam (WebView2 on Windows, WebKitGTK on Linux), muted at the engine and on the page.
        Assert.Contains("HostFactory = () => new WebHost()", src);
        Assert.Contains("SetEngineMutedAsync(true)", src);
        Assert.Contains("SetMutedAsync(true)", src);
        Assert.Contains("VrPageReader.StringifiedScript", src);
        Assert.Contains("VrPageReader.UnwrapAnswer(", src);
        Assert.Contains("VrPageReader.PageUrlFor(videoId)", src);
        Assert.Contains("web.WindowsBrowserArguments = BrowserArguments", src);
        Assert.Contains("web.SuppressNewWindows = true", src);
        Assert.Contains("web.AllowNavigation = AllowsTopLevel", src);
        Assert.Contains("Children.Add(web)", src);
        foreach (var banned in new[] { "Minimized", "IsVisible = false", "Opacity = 0", "HttpClient", "GateScrolller = false", "BlockAds = true" })
            Assert.DoesNotContain(banned, src);
        // The reader's script and its checks live in one place (Core).
        Assert.DoesNotContain("plyr_player", src);
    }

    [Fact]
    public void The_page_opens_in_the_panel_never_the_dashboard_browser_and_closes_with_the_send()
    {
        var bridge = Read("Views", "Windows", "MainShellWindow.Vr.Bridge.cs");
        foreach (var banned in new[] { "NavigateToUrlInBrowser(", "FocusBrowserSurface(", "_browser", "ShowTab(\"settings\")", "HttpClient" })
            Assert.DoesNotContain(banned, bridge);
        Assert.Contains("view.ShowVideoPage(page)", bridge);
        Assert.Contains("page.OpenAsync(id)", bridge);
        Assert.Contains("page.ReadAsync()", bridge);
        Assert.Contains("VrPageReader.WaitAsync(", bridge);
        var stopped = bridge.Substring(bridge.IndexOf("internal void OnVrBridgeStopped()", StringComparison.Ordinal));
        Assert.True(stopped.IndexOf("CloseVrVideoPage();", StringComparison.Ordinal) < stopped.IndexOf("_vrInFlight", StringComparison.Ordinal));

        var send = Read("Views", "Windows", "MainShellWindow.Vr.Send.cs");
        var end = send.Substring(send.IndexOf("private void EndVrPlaying()", StringComparison.Ordinal));
        Assert.Contains("CloseVrVideoPage();", end.Substring(0, end.IndexOf('}')));
        var stop = send.Substring(send.IndexOf("private void OnVrStopPressed()", StringComparison.Ordinal));
        Assert.Contains("CloseVrVideoPage();", stop.Substring(0, stop.IndexOf('}')));
        Assert.Contains("!(card != null && card.HasVideo && card.Track == pageView.VideoId)", send);
        Assert.Contains("if (_vrPageView?.VideoId != videoId) CancelVrResolve();", send);
        Assert.Contains("vr.Bridge.ResolveAheadAsync(videoId)", send);
        Assert.Contains("_vrNow.Update(", send);
        Assert.Contains("_vrNow.OnHeadsetPick(", bridge);
    }

    [Fact]
    public void A_pick_made_inside_vr_switches_the_apps_own_tab_and_never_takes_the_foreground()
    {
        var bridge = Read("Views", "Windows", "MainShellWindow.Vr.Bridge.cs");
        var follow = bridge.Substring(bridge.IndexOf("private void FollowHeadsetPick()", StringComparison.Ordinal));
        follow = follow.Substring(0, follow.IndexOf("\n        }", StringComparison.Ordinal));
        Assert.Contains("ShowTab(VrTabKey)", follow);
        Assert.Contains("vr_toast_playing_fmt", follow);
        foreach (var banned in new[] { "Activate(", "SetForegroundWindow", "Topmost", "WindowState = WindowState.Normal", "Show()" })
            Assert.DoesNotContain(banned, follow);
    }

    [Fact]
    public void Unpair_goes_to_the_website_and_ends_what_played_on_this_pc()
    {
        var vr = Read("Views", "Windows", "MainShellWindow.Vr.cs");
        Assert.Contains("view.UnpairRequested += () => _ = UnpairHeadsetAsync();", vr);
        Assert.Contains("view.SendRequested += intent => _ = SendToHeadsetAsync(intent);", vr);
        Assert.Contains("view.PrimeRequested += () => ShowVaultGate(null, 2);", vr);
        Assert.Contains("vr.ReleasePanicHold();", vr);
        var unpair = vr.Substring(vr.IndexOf("private async Task UnpairHeadsetAsync()", StringComparison.Ordinal));
        unpair = unpair.Substring(0, unpair.IndexOf("\n        }", StringComparison.Ordinal));
        Assert.Contains("vr.UnpairAsync()", unpair);
        Assert.Contains("EndVrPlaying();", unpair);
        Assert.Contains("vr_unpair_ok", unpair);
    }

    [Fact]
    public void The_vr_tab_is_a_real_panel_and_its_show_paints_the_page()
    {
        var nav = Read("Views", "Windows", "MainShellWindow.TabNavigation.cs");
        Assert.Contains("[\"vr\"] = \"VrTab\"", nav);
        Assert.Contains("case \"vr\": OnVrPageShown(); break;", nav);
        // VrTab is a cold tab: MainShellWindow.LazyTabs.cs builds it on first FindControl.
        var lazy = Read("Views", "Windows", "MainShellWindow.LazyTabs.cs");
        Assert.Contains("[\"VrTab\"] = (() => new Tabs.VrTabView(), TabDefaultMargin)", lazy);
    }

    [Fact]
    public void The_app_starts_the_service_and_wires_the_bridge_to_panic_sign_out_exit_and_prime()
    {
        var app = Read("App.axaml.cs");
        Assert.Contains("StartVr(lockdown);", app);
        Assert.Contains("Vr?.Shutdown()", app);
        Assert.True(app.Split("_ = Vr?.EvaluateBridgeAsync()").Length >= 3, "Patreon and SubscribeStar tier changes recheck the bridge");
        var start = Read("App.Vr.cs");
        Assert.Contains("VrService.Current = vr", start.Replace("ConditioningControlPanel.Services.Vr.", ""));
        Assert.Contains("VrIndexService.CatalogueProvider = () => CatalogueLookup", start.Replace("ConditioningControlPanel.Services.Vr.", ""));
        Assert.Contains("ResolveVrVideoAsync(id, ct)", start);
        Assert.Contains("OnVrBridgeStopped()", start);
        Assert.Contains("App.Vr?.SignedOut();", Read("Platform", "AccountSeed.cs"));
        var panic = Read("Views", "Windows", "PanicSurfaces.cs");
        Assert.Contains("new(\"vr\", _ => App.Vr?.StopFor(ConditioningControlPanel.Services.Vr.VrWire.StopPanic)", panic);
    }

    [Fact]
    public void Every_word_the_page_uses_is_in_all_ten_language_files()
    {
        var root = RepoRoot();
        var langs = Directory.GetFiles(Path.Combine(root, "CCP.Core", "Localization", "Languages"), "*.json");
        Assert.Equal(10, langs.Length);
        var axaml = Read("Views", "Tabs", "VrTabView.axaml");
        var code = string.Concat(new[] { "MainShellWindow.Vr.cs", "MainShellWindow.Vr.Send.cs", "MainShellWindow.Vr.Bridge.cs" }
            .Select(f => Read("Views", "Windows", f)));
        var keys = System.Text.RegularExpressions.Regex.Matches(axaml + code + Read("Views", "Tabs", "VrTabView.axaml.cs"), "\"?(vr_[a-z_]+)\"?")
            .Select(m => m.Groups[1].Value).Where(k => !k.EndsWith('_')).Distinct().ToList();
        Assert.NotEmpty(keys);
        foreach (var lang in langs)
        {
            var text = File.ReadAllText(lang);
            foreach (var key in keys) Assert.True(text.Contains($"\"{key}\""), $"{Path.GetFileName(lang)} misses {key}");
        }
    }

    private static string Read(params string[] parts) =>
        File.ReadAllText(Path.Combine(RepoRoot(), "CCP.Avalonia", Path.Combine(parts)));

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !Directory.Exists(Path.Combine(dir.FullName, "CCP.Avalonia"))) dir = dir.Parent;
        Assert.NotNull(dir);
        return dir!.FullName;
    }
}
