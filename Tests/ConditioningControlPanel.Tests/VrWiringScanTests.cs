using System;
using System.IO;
using ConditioningControlPanel.Services.Safety;
using ConditioningControlPanel.Services.Vr;
using Xunit;

namespace ConditioningControlPanel.Tests;

/// <summary>The WPF head's VR wiring, read from its source (lane zvr kept these here when the VR services and their
/// behaviour tests moved to CCP.Core and Tests/CCP.Core.Tests/Vr). In the GameSurfaces collection because other classes
/// there swap the panic registry.</summary>
[Collection(GameSurfacesCollection.Name)]
public class VrWiringScanTests
{
    [Fact]
    public void The_panic_registry_knows_the_headset()
        => Assert.Contains("vr", GameSurfaces.Ids());

    [Fact]
    public void The_app_starts_the_beat_and_a_prime_change_rechecks_it()
    {
        var dir = AppContext.BaseDirectory;
        while (dir != null && !File.Exists(Path.Combine(dir, "ConditioningControlPanel", "ConditioningControlPanel.csproj")))
            dir = Path.GetDirectoryName(dir);
        var app = File.ReadAllText(Path.Combine(dir!, "ConditioningControlPanel", "App.xaml.cs"));
        Assert.Contains("Vr.StartBridgeLife();", app);
        Assert.Contains("Patreon.TierChanged += (_, _) => _ = Vr?.EvaluateBridgeAsync();", app);
        var svc = File.ReadAllText(Path.Combine(dir!, "CCP.Core", "Vr", "VrService.cs"));
        Assert.Contains("LockdownDeactivated += () => _ = EvaluateBridgeAsync();", svc);
        // No Windows card any more: Windows asks by itself.
        Assert.DoesNotContain("WindowsPrompt", svc);
    }

    [Fact]
    public void The_browser_hook_shows_the_page_in_the_vr_page_panel_and_never_hides_it()
    {
        // Owner decision 2026-12-10 ("Show it inside the VR page"): the page shows in the VR page's panel, visible and
        // muted; VrVideoPagePanelTests holds the panel's own rules. The hook may READ a minimised window (VR first: a pick
        // made in the headset then shows as a toast), never minimise or hide anything itself.
        var text = File.ReadAllText(Path.Combine(RepoRoot(), "ConditioningControlPanel", "MainWindow", "MainWindow.Vr.Bridge.cs"));
        Assert.Contains("view.ShowVideoPage(page)", text);
        var panel = File.ReadAllText(Path.Combine(RepoRoot(), "ConditioningControlPanel", "Controls", "VrVideoPageView.cs"));
        Assert.Contains("IsMuted = true", panel);
        foreach (var banned in new[] { "WindowState = WindowState.Minimized", ".Hide()", "Visibility.Collapsed", "Visibility.Hidden", "new WebView2", "CoreWebView2Environment", "HttpClient", "NavigateToUrlInBrowser(" })
            Assert.DoesNotContain(banned, text);
    }

    [Fact]
    public void The_app_wires_the_bridge_to_sign_out_exit_and_the_browser()
    {
        var root = RepoRoot();
        var app = File.ReadAllText(Path.Combine(root, "ConditioningControlPanel", "App.xaml.cs"));
        Assert.Contains("VrBridgeHost.CreateDefault(", app);
        Assert.Contains("mw.ResolveVrVideoAsync(id, ct)", app);
        Assert.Contains("OwnPool = Services.Chaos.DtrhAssetManifest.EnumerateActive", app);
        Assert.Contains("Services.Vr.VrService.Current = Vr;", app);
        Assert.Contains("Vr?.Shutdown()", app);
        var login = File.ReadAllText(Path.Combine(root, "ConditioningControlPanel", "MainWindow", "MainWindow.Login.cs"));
        Assert.Contains("App.Vr?.SignedOut()", login);
        Assert.Equal(new[] { "https://app.cclabs.app" }, VrBridgeHost.SiteOrigins);
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "ConditioningControlPanel.sln"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("repo root not found");
    }
}
