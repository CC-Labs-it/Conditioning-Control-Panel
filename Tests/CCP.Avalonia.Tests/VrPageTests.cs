using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Controls;
using ConditioningControlPanel.Avalonia.Views.Controls;
using ConditioningControlPanel.Avalonia.Views.Tabs;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Services.Vr;
using Newtonsoft.Json.Linq;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>
/// The VR page on Avalonia (lane AVA, C:/wt-vr-kit/ccp/BRIEF-SHIP.md): the page's three states as WPF paints them, the
/// HypnoTube page panel (muted before anything loads, locked to hypnotube.com, one reader answer on both engines), and
/// the wiring WPF's VrBridgeHookTests scans for (the page shows, never hides; sign-out, exit and panic stop the bridge).
/// With CCP_TEST_EVIDENCE_DIR set, the page writes stills of each state; CCP_VR_STILL_ROWS names a JSON file of real
/// catalogue rows (ht, title, show, thumbnail as a file URI) for those stills.
/// </summary>
public sealed class VrPageTests
{
    private static void EnsureApp()
    {
        if (Application.Current is null)
            ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp()
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
    }

    private static Window Host(Control content)
    {
        var w = new Window { Width = 1180, Height = 900, Content = content };
        w.Show();
        Dispatcher.UIThread.RunJobs();
        return w;
    }

    private static List<VrIndexEntry> Rows()
    {
        if (Environment.GetEnvironmentVariable("CCP_VR_STILL_ROWS") is { Length: > 0 } file && File.Exists(file))
            return JArray.Parse(File.ReadAllText(file)).Select(r => new VrIndexEntry((string)r["ht"]!,
                new VrCaps(true, (bool?)r["show"] == true, true), (string?)r["title"], (string?)r["thumbnail"])).ToList();
        return new List<VrIndexEntry>
        {
            new("9815", new VrCaps(true, true, true), "Sissy Virus Installation"),
            new("38547", new VrCaps(true, true, true), null),
            new("42", new VrCaps(false, false, true), "A level only"),
        };
    }

    /// <summary>Pumps until the async thumbnails land (they decode off the UI thread), at most two seconds.</summary>
    private static void Settle()
    {
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < 2000)
        {
            Dispatcher.UIThread.RunJobs();
            Thread.Sleep(40);
        }
        Dispatcher.UIThread.RunJobs();
    }

    private static void Still(Window host, string name)
    {
        if (Environment.GetEnvironmentVariable("CCP_TEST_EVIDENCE_DIR") is not { Length: > 0 } dir) return;
        Directory.CreateDirectory(dir);
        Settle();
        using var frame = host.CaptureRenderedFrame();
        frame?.Save(Path.Combine(dir, name));
    }

    [Fact]
    public Task The_page_asks_for_a_code_then_lists_the_videos_then_shows_what_plays() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        EnsureApp();
        var page = new VrTabView();
        var host = Host(page);
        try
        {
            var rows = Rows();
            page.Paint(prime: true, lockdown: false);
            page.ShowVideos(rows);
            page.ShowStatus(paired: false, "Your headset is off", headsetOn: false, problem: false);
            Dispatcher.UIThread.RunJobs();
            Assert.True(page.PairBoxShown);
            Assert.False(page.PickerShown);
            Assert.False(page.PlayingShown);
            Still(host, "vr-1-not-paired.png");

            page.ShowResult("", ok: true);
            page.ShowStatus(paired: true, "Your headset is ready", headsetOn: true, problem: false);
            Dispatcher.UIThread.RunJobs();
            Assert.False(page.PairBoxShown);
            Assert.True(page.PickerShown);
            Assert.Equal(rows[0].Ht, page.SelectedVideo?.Ht);
            Assert.Equal(rows.Count, page.VideoCount);
            Assert.True(page.FindControl<Button>("BtnPlay")!.IsEnabled);
            Assert.Equal(rows[0].Caps.Session, page.FindControl<Button>("BtnWatch")!.IsEnabled);
            Still(host, "vr-2-paired.png");

            // A video plays: the card with its picture and title, and the video's page under it, visible.
            var stand = new Border { Background = Brushes.Black };
            page.ShowPlaying(VrPageRules.TitleOf(rows[0]), "Playing in your headset", rows[0].Thumbnail, playing: true);
            page.ShowVideoPage(stand);
            Dispatcher.UIThread.RunJobs();
            Assert.True(page.PlayingShown);
            Assert.True(page.VideoPageShown);
            Assert.True(stand.IsEffectivelyVisible);
            Assert.Equal(VrPageRules.TitleOf(rows[0]), page.PlayingTitle);
            Still(host, "vr-3-playing.png");

            // Nothing plays any more but the page still shows: the card stays (the page is never hidden on this page).
            page.ShowPlaying(null, null, null, false);
            Assert.True(page.PlayingShown);
            page.HideVideoPage();
            page.ShowPlaying(null, null, null, false);
            Assert.False(page.PlayingShown);
            Assert.False(page.VideoPageShown);
        }
        finally { host.Close(); }
        return Task.CompletedTask;
    });

    [Fact]
    public Task Below_prime_the_page_keeps_everything_visible_and_locks_the_buttons() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        EnsureApp();
        var page = new VrTabView();
        var host = Host(page);
        try
        {
            page.ShowVideos(Rows());
            page.ShowStatus(paired: true, "Your headset is ready", headsetOn: true, problem: false);
            page.Paint(prime: false, lockdown: false);
            Dispatcher.UIThread.RunJobs();
            Assert.True(page.FindControl<Border>("PrimeCard")!.IsVisible);
            Assert.True(page.PickerShown);
            Assert.False(page.FindControl<Button>("BtnPlay")!.IsEnabled);
            Assert.False(page.FindControl<Button>("BtnWatch")!.IsEnabled);
            Assert.False(page.FindControl<Button>("BtnPairGo")!.IsEnabled);
            Still(host, "vr-4-below-prime.png");

            // Lockdown: Prime, yet the sends stay shut and the status line reports it as a problem.
            page.Paint(prime: true, lockdown: true);
            page.ShowStatus(paired: true, "Lockdown is on", headsetOn: true, problem: true);
            Assert.False(page.FindControl<Button>("BtnPlay")!.IsEnabled);
            Assert.True(page.FindControl<Grid>("StatusRow")!.IsVisible);
        }
        finally { host.Close(); }
        return Task.CompletedTask;
    });

    [Fact]
    public Task Play_and_Watch_send_the_chosen_video_and_read_Sending_while_it_goes() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        EnsureApp();
        var page = new VrTabView();
        var host = Host(page);
        try
        {
            var sent = new List<VrIntent>();
            page.SendRequested += sent.Add;
            page.ShowVideos(Rows());
            page.ShowStatus(paired: true, "ready", headsetOn: true, problem: false);
            page.Paint(prime: true, lockdown: false);
            page.FindControl<Button>("BtnPlay")!.RaiseEvent(new global::Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            page.FindControl<Button>("BtnWatch")!.RaiseEvent(new global::Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(new[] { VrMode.Play, VrMode.Session }, sent.Select(i => i.Mode));
            Assert.All(sent, i => Assert.Equal(Rows()[0].Ht, i.Track));

            page.MarkPick(VrSendTracker.KeyOf(sent[0]), "vr_btn_sending");
            Assert.Equal(ConditioningControlPanel.Localization.Loc.Get("vr_btn_sending"), page.FindControl<TextBlock>("TxtBtnPlay")!.Text);
            Assert.Equal(ConditioningControlPanel.Localization.Loc.Get("vr_btn_watch"), page.FindControl<TextBlock>("TxtBtnWatch")!.Text);
            page.MarkPick(null, null);
            Assert.Equal(ConditioningControlPanel.Localization.Loc.Get("vr_btn_play"), page.FindControl<TextBlock>("TxtBtnPlay")!.Text);
        }
        finally { host.Close(); }
        return Task.CompletedTask;
    });

    // ---------------------------------------------------------------- the HypnoTube page panel

    [Fact]
    public Task The_panel_mutes_before_it_navigates_and_reads_one_answer_on_both_engines() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        EnsureApp();
        var mutes = new List<bool>();
        var scripts = new List<string>();
        string? answer = null;
        WebHost? web = null;
        VrVideoPageView.CreateHost = () => web = new WebHost
        {
            NativeMuteInvoker = m => { mutes.Add(m); return Task.FromResult(true); },
            ScriptInvoker = s => { scripts.Add(s); return Task.FromResult(answer); },
        };
        var panel = new VrVideoPageView();
        try
        {
            await panel.OpenAsync("9815");
            Assert.NotNull(web);
            Assert.Equal("9815", panel.VideoId);
            Assert.NotEmpty(mutes);
            Assert.All(mutes, Assert.True);
            Assert.Equal(VrVideoPageView.BrowserArguments, web!.WindowsBrowserArguments);
            Assert.Contains("--mute-audio", VrVideoPageView.BrowserArguments);
            Assert.EndsWith(VrVideoPageView.UserDataFolderName, web.PersistentUserDataFolder);
            Assert.True(web.SuppressNewWindows);

            // WebView2 quotes the reader's text; WebKitGTK hands it back raw. The panel answers the same either way.
            const string json = "{\"href\":\"https://hypnotube.com/video/video-9815.html\",\"sources\":[]}";
            answer = Newtonsoft.Json.JsonConvert.ToString(json);
            Assert.Equal(json, await panel.ReadAsync());
            answer = json;
            Assert.Equal(json, await panel.ReadAsync());
            Assert.All(scripts, s => Assert.Equal(VrPageReader.ScriptAsText, s));

            panel.Close();
            panel.Close();
            Assert.True(panel.IsClosed);
            Assert.Null(panel.VideoId);
            Assert.Null(await panel.ReadAsync());
            Assert.False(await panel.OpenAsync("9815"));
        }
        finally
        {
            VrVideoPageView.CreateHost = null;
            panel.Close();
        }
    });

    [Theory]
    [InlineData("https://hypnotube.com/video/video-9815.html", true)]
    [InlineData("https://www.hypnotube.com/video/x-9815.html", true)]
    [InlineData("https://ads.example.com/click", false)]
    [InlineData("http://hypnotube.com/video/video-9815.html", false)]
    public void The_panel_stays_on_hypnotube(string url, bool allowed) =>
        Assert.Equal(allowed, VrVideoPageView.AllowsTopLevel(new Uri(url)));

    // ---------------------------------------------------------------- the wiring (WPF VrBridgeHookTests scans)

    private static string RepoRoot([CallerFilePath] string here = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", ".."));

    private static string Source(params string[] parts) => File.ReadAllText(Path.Combine(new[] { RepoRoot(), "CCP.Avalonia" }.Concat(parts).ToArray()));

    [Fact]
    public void The_browser_hook_shows_the_page_on_the_vr_page_and_never_hides_it()
    {
        var bridge = Source("Views", "Windows", "MainShellWindow.Vr.Bridge.cs");
        Assert.Contains("view.ShowVideoPage(page)", bridge);
        foreach (var banned in new[] { "WindowState = WindowState.Minimized", ".Hide()", "IsVisible = false", "new WebHost", "HttpClient", "ExternalOpener" })
            Assert.DoesNotContain(banned, bridge);
        var panel = Source("Controls", "VrVideoPageView.cs");
        Assert.Contains("SetEngineMutedAsync(true)", panel);
        Assert.DoesNotContain("IsVisible = false", panel);
    }

    [Fact]
    public void The_app_wires_the_bridge_to_sign_out_exit_panic_and_the_browser()
    {
        var app = Source("App.axaml.cs");
        Assert.Contains("VrBridgeHost.CreateDefault(", app);
        Assert.Contains("shell.ResolveVrVideoAsync(id, ct)", app);
        Assert.Contains("vr.StartBridgeLife();", app);
        Assert.Contains("Vr?.Shutdown()", app);
        Assert.Contains("vr.Attach(lockdown);", app);
        Assert.Contains("VrIndexService.Catalogue = CatalogueLookup;", app);
        Assert.Contains("App.Vr?.SignedOut()", Source("Platform", "AccountSeed.cs"));
        Assert.Contains(PanicSurfaces.All, s => s.Id == "vr");
        Assert.Equal(new[] { "https://app.cclabs.app" }, VrBridgeHost.SiteOrigins);
    }

    [Fact]
    public void Every_door_reaches_the_vr_page_and_the_launcher_tile_is_prime()
    {
        Assert.Equal("VrTab", typeof(MainShellWindow).GetField("TabPanels",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!.GetValue(null) is IReadOnlyDictionary<string, string> map ? map["vr"] : null);
        Assert.True(LauncherWindow.Destinations.ContainsKey("vr"));
        Assert.Contains(LauncherWindow.VisibleCards, c => c.Id == "vr");
        var old = ConditioningControlPanel.CoreEntitlement.HasLabProvider;
        try
        {
            ConditioningControlPanel.CoreEntitlement.HasLabProvider = () => false;
            Assert.True(LauncherWindow.Destinations["vr"].Locked());
            ConditioningControlPanel.CoreEntitlement.HasLabProvider = () => true;
            Assert.False(LauncherWindow.Destinations["vr"].Locked());
        }
        finally { ConditioningControlPanel.CoreEntitlement.HasLabProvider = old; }
        Assert.Contains("ShowTab(ConditioningControlPanel.Services.Vr.VrWire.PanelTabKey)", Source("Views", "Tabs", "PlayTabView.axaml.cs"));
        Assert.True(ExclusivesTabView.IsOnThisBuild("vr"));
    }
}
