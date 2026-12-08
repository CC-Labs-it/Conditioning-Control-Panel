using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Headless;
using Avalonia.Skia;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Controls;
using ConditioningControlPanel.Avalonia.Views.Games;
using ConditioningControlPanel.Avalonia.Views.Tabs;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.JustDrop;
using ConditioningControlPanel.Services.EmiDesk;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>Just Drop's door on this head (WPF MainWindow.TabNavigation.cs:264-272 -> JustDropHostService.LaunchShop):
/// ShowTab("justdrop") is a no-op while the server flag is shut, opens the shop's GameWindow when it is open,
/// the token rides the handoff request once, page frames reach Core JustDropService, and a panic closes it.
/// No network: the window never gets an engine headless and the door flag is set directly.</summary>
public sealed class JustDropWindowTests
{
    private static void Run(Action<MainShellWindow> body)
    {
        AvaloniaTestDispatcher.Run(() => WithRestoredEmiUsage(() =>
        {
            if (Application.Current is null)
                global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp()
                    .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                    .SetupWithoutStarting();
            var service = new SettingsService();
            CoreSettings.ServiceProvider = () => service;
            var s = CoreSettings.Current;
            (s.Welcomed, s.HasAcceptedAgeVerification, s.WhatMovedCardShown) = (true, true, 1);   // P52/P76
            var ledger = Path.Combine(Path.GetTempPath(), "jd-ledger-" + Guid.NewGuid().ToString("N") + ".json");
            var (oldLedger, oldXp, oldIn, oldSecret) = (CreditedOrders.FilePathOverride, CoreProgression.AddXPProvider, CoreAccount.IsLoggedInProvider, CoreSecrets.RetrieveProvider);
            CreditedOrders.FilePathOverride = ledger;
            CoreAccount.IsLoggedInProvider = () => false;
            var shell = new MainShellWindow();
            try
            {
                shell.Show();
                Dispatcher.UIThread.RunJobs();
                body(shell);
            }
            finally
            {
                GameWindow.CloseAllForPanic();
                shell.Close();
                JustDropService.SetServerEnabledForTests(false);
                (CreditedOrders.FilePathOverride, CoreProgression.AddXPProvider, CoreAccount.IsLoggedInProvider, CoreSecrets.RetrieveProvider) = (oldLedger, oldXp, oldIn, oldSecret);
                CoreSettings.ServiceProvider = null;
                try { File.Delete(ledger); } catch { }
            }
        }));
    }

    private static readonly FieldInfo EmiSaveTimer = typeof(EmiState).GetField("_saveTimer", BindingFlags.Static | BindingFlags.NonPublic)!;
    private static readonly FieldInfo EmiSaveContext = typeof(EmiState).GetField("_saveCtx", BindingFlags.Static | BindingFlags.NonPublic)!;

    // A shop open mutates the shared singleton and arms a timer whose callback can already be
    // queued on the UI thread. Stop and join the timer, then drain queued saves after restoring
    // the entries, so neither memory nor a delayed write carries the test's usage forward.
    private static void WithRestoredEmiUsage(Action action, SynchronizationContext? saveContext = null)
    {
        const string id = GameWindow.JustDropId;
        var state = EmiState.Current;
        bool hadUsage = state.Usage.TryGetValue(id, out int usage);
        bool hadScore = state.OpenScore.TryGetValue(id, out double score);
        bool hadAt = state.UsageAt.TryGetValue(id, out long at);
        var oldContext = EmiSaveContext.GetValue(null);
        // Every save this test schedules posts back to the dispatcher we can drain.
        EmiSaveContext.SetValue(null, saveContext ?? SynchronizationContext.Current);
        try { action(); }
        finally
        {
            try
            {
                if (EmiSaveTimer.GetValue(null) is Timer timer)
                {
                    using var stopped = new ManualResetEvent(false);
                    if (timer.Dispose(stopped)) stopped.WaitOne();
                    EmiSaveTimer.SetValue(null, null);
                }
                if (hadUsage) state.Usage[id] = usage; else state.Usage.Remove(id);
                if (hadScore) state.OpenScore[id] = score; else state.OpenScore.Remove(id);
                if (hadAt) state.UsageAt[id] = at; else state.UsageAt.Remove(id);
                Dispatcher.UIThread.RunJobs(); // includes saves posted before the timer was joined
                EmiState.SaveNow(); // replace any write that landed while the test was running
            }
            finally { EmiSaveContext.SetValue(null, oldContext); }
        }
    }

    private static GameWindow? Open() => GameWindow.OpenForTests(GameWindow.JustDropId);

    private static global::Avalonia.Platform.Screen FrameScreen(PixelRect bounds, bool primary)
    {
        var screen = (global::Avalonia.Platform.Screen)Activator.CreateInstance(typeof(global::Avalonia.Platform.PlatformScreen),
            new object[] { new global::Avalonia.Platform.PlatformHandle(new IntPtr(bounds.X + 1), "headless-test") })!;
        typeof(global::Avalonia.Platform.Screen).GetProperty("Bounds")!.SetValue(screen, bounds);
        typeof(global::Avalonia.Platform.Screen).GetProperty("WorkingArea")!.SetValue(screen, bounds);
        typeof(global::Avalonia.Platform.Screen).GetProperty("Scaling")!.SetValue(screen, 1d);
        typeof(global::Avalonia.Platform.Screen).GetProperty("IsPrimary")!.SetValue(screen, primary);
        return screen;
    }

    private static void Fullscreen(GameWindow window, bool on) => typeof(GameWindow)
        .GetMethod("SetJustDropFullscreen", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(window, new object[] { on });

    [Theory]
    [InlineData("gtk")]
    [InlineData("wpe")]
    [InlineData("windows")]
    public void JustDropUsesItsOwnPersistentProfile(string engine) => Run(shell =>
    {
        JustDropService.SetServerEnabledForTests(true);
        shell.ShowTab("justdrop");
        var web = Open()!.Web;
        var folder = Path.Combine(CorePaths.UserData, "browser_data_avalonia_justdrop");
        Assert.Equal(folder, web.PersistentUserDataFolder);
        Assert.Equal(folder, web.WindowsUserDataFolder);
        var type = engine switch
        {
            "gtk" => typeof(global::Avalonia.Platform.GtkWebViewEnvironmentRequestedEventArgs),
            "wpe" => typeof(global::Avalonia.Platform.LinuxWpeWebViewEnvironmentRequestedEventArgs),
            _ => typeof(global::Avalonia.Platform.WindowsWebView2EnvironmentRequestedEventArgs),
        };
        var args = (global::Avalonia.Controls.WebViewEnvironmentRequestedEventArgs)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(type);
        web.ApplyPersistentProfile(args);
        switch (args)
        {
            case global::Avalonia.Platform.GtkWebViewEnvironmentRequestedEventArgs gtk:
                Assert.Equal(folder, gtk.BaseDataDirectory);
                Assert.Equal(Path.Combine(folder, "cache"), gtk.BaseCacheDirectory);
                Assert.False(gtk.EphemeralDataManager);
                break;
            case global::Avalonia.Platform.LinuxWpeWebViewEnvironmentRequestedEventArgs wpe:
                Assert.Equal(folder, wpe.DataDirectory);
                Assert.Equal(Path.Combine(folder, "cache"), wpe.CacheDirectory);
                break;
            case global::Avalonia.Platform.WindowsWebView2EnvironmentRequestedEventArgs windows:
                Assert.Equal(folder, windows.UserDataFolder);
                break;
        }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FullscreenRestoresMovedFrameAndMaximizedState(bool maximized) => Run(shell =>
    {
        var old = ConditioningControlPanel.Avalonia.Views.Features.ScreenList.QueryOverride;
        ConditioningControlPanel.Avalonia.Views.Features.ScreenList.QueryOverride = _ => new[] { FrameScreen(new PixelRect(0, 0, 1600, 900), true) };
        try
        {
            JustDropService.SetServerEnabledForTests(true);
            shell.ShowTab("justdrop");
            var w = Open()!;
            w.Position = new PixelPoint(120, 80); w.Width = 800; w.Height = 600;
            Dispatcher.UIThread.RunJobs();
            if (maximized) { w.WindowState = global::Avalonia.Controls.WindowState.Maximized; w.Position = new PixelPoint(0, 0); }
            Fullscreen(w, true); Fullscreen(w, false);
            Assert.Equal(maximized ? global::Avalonia.Controls.WindowState.Maximized : global::Avalonia.Controls.WindowState.Normal, w.WindowState);
            if (maximized) w.WindowState = global::Avalonia.Controls.WindowState.Normal;
            Assert.Equal(new PixelPoint(120, 80), w.Position);
            Assert.Equal(800, w.Width); Assert.Equal(600, w.Height);
        }
        finally { ConditioningControlPanel.Avalonia.Views.Features.ScreenList.QueryOverride = old; }
    });

    [Theory]
    [InlineData(800, 600, 400, 150, 800, 600)]
    [InlineData(1800, 1000, 0, 0, 1600, 900)]
    public void RemovedScreenCentersRememberedFrame(int width, int height, int x, int y, int expectedWidth, int expectedHeight) => Run(shell =>
    {
        var old = ConditioningControlPanel.Avalonia.Views.Features.ScreenList.QueryOverride;
        var primary = FrameScreen(new PixelRect(0, 0, 1600, 900), true);
        var secondary = FrameScreen(new PixelRect(1600, 0, 1600, 900), false);
        var screens = new[] { primary, secondary };
        ConditioningControlPanel.Avalonia.Views.Features.ScreenList.QueryOverride = _ => screens;
        try
        {
            JustDropService.SetServerEnabledForTests(true); shell.ShowTab("justdrop");
            var w = Open()!; w.Position = new PixelPoint(2000, 100); w.Width = width; w.Height = height;
            Dispatcher.UIThread.RunJobs(); Fullscreen(w, true); screens = new[] { primary }; Fullscreen(w, false);
            Assert.Equal(new PixelPoint(x, y), w.Position); Assert.Equal(expectedWidth, w.Width); Assert.Equal(expectedHeight, w.Height);
        }
        finally { ConditioningControlPanel.Avalonia.Views.Features.ScreenList.QueryOverride = old; }
    });

    [Theory]
    [InlineData(1000, 700, 1000, 700, 1600, 0)]
    [InlineData(2000, 1200, 1360, 765, 1920, 217)]
    public void ShopDefaultUsesPrimarySizeClampedToPanelScreen(int screenWidth, int screenHeight,
        int expectedWidth, int expectedHeight, int expectedX, int expectedY) => Run(shell =>
    {
        var old = ConditioningControlPanel.Avalonia.Views.Features.ScreenList.QueryOverride;
        ConditioningControlPanel.Avalonia.Views.Features.ScreenList.QueryOverride = _ => new[] {
            FrameScreen(new PixelRect(0, 0, 1600, 900), true),
            FrameScreen(new PixelRect(1600, 0, screenWidth, screenHeight), false) };
        try
        {
            shell.Position = new PixelPoint(1700, 100);
            JustDropService.SetServerEnabledForTests(true); shell.ShowTab("justdrop");
            var w = Open()!;
            Assert.Equal(expectedWidth, w.Width); Assert.Equal(expectedHeight, w.Height);
            Assert.Equal(new PixelPoint(expectedX, expectedY), w.Position);
        }
        finally { ConditioningControlPanel.Avalonia.Views.Features.ScreenList.QueryOverride = old; }
    });

    [Fact]
    public void ReplayStartsOnPanelScreenAndExitsToDefault() => Run(shell =>
    {
        var old = ConditioningControlPanel.Avalonia.Views.Features.ScreenList.QueryOverride;
        ConditioningControlPanel.Avalonia.Views.Features.ScreenList.QueryOverride = _ => new[] {
            FrameScreen(new PixelRect(0, 0, 1600, 900), true), FrameScreen(new PixelRect(1600, 0, 1600, 900), false) };
        try
        {
            shell.Position = new PixelPoint(1800, 100);
            var w = GameWindow.LaunchJustDropReplay("order", shell)!;
            Assert.True(w.Position.X >= 1600);
            Fullscreen(w, false);
            Assert.Equal(new PixelPoint(1720, 67), w.Position); Assert.Equal(1360, w.Width); Assert.Equal(765, w.Height);
        }
        finally { ConditioningControlPanel.Avalonia.Views.Features.ScreenList.QueryOverride = old; }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void StraddlingPanelUsesScreenContainingMostOfWindow(bool replay) => Run(shell =>
    {
        var old = ConditioningControlPanel.Avalonia.Views.Features.ScreenList.QueryOverride;
        ConditioningControlPanel.Avalonia.Views.Features.ScreenList.QueryOverride = _ => new[] {
            FrameScreen(new PixelRect(0, 0, 1600, 900), true), FrameScreen(new PixelRect(1600, 0, 1600, 900), false) };
        try
        {
            shell.Position = new PixelPoint(1500, 100);
            shell.Width = 800; shell.Height = 600;
            Dispatcher.UIThread.RunJobs();
            JustDropService.SetServerEnabledForTests(true);
            GameWindow w;
            if (replay) w = GameWindow.LaunchJustDropReplay("order", shell)!;
            else { shell.ShowTab("justdrop"); w = Open()!; }
            Assert.True(w.Position.X >= 1600);
            if (replay) Fullscreen(w, false);
            Assert.Equal(new PixelPoint(1720, 67), w.Position);
        }
        finally { ConditioningControlPanel.Avalonia.Views.Features.ScreenList.QueryOverride = old; }
    });

    [Fact]
    public void ShopAndReplayStayIndependentWhenThePanelIsMinimizedOrHidden() => Run(shell =>
    {
        JustDropService.SetServerEnabledForTests(true);
        shell.ShowTab("justdrop");
        var shop = Open()!;
        Assert.Null(shop.Owner); // A plain native owner would hide the shop with the panel on Windows.
        Assert.True(shop.ShowInTaskbar);
        shell.WindowState = global::Avalonia.Controls.WindowState.Minimized;
        Dispatcher.UIThread.RunJobs();
        Assert.True(shop.IsVisible);
        Assert.NotEqual(global::Avalonia.Controls.WindowState.Minimized, shop.WindowState);
        shell.Hide();
        Dispatcher.UIThread.RunJobs();
        Assert.True(shop.IsVisible);
        shell.Show();
        shell.WindowState = global::Avalonia.Controls.WindowState.Normal;
        shop.Close();
        var replay = GameWindow.LaunchJustDropReplay("kept-order", shell)!;
        Assert.Null(replay.Owner); // Replay ducks the panel itself, so it must not inherit its minimize.
        Assert.True(replay.ShowInTaskbar);
        Assert.Equal(global::Avalonia.Controls.WindowState.Minimized, shell.WindowState);
        Assert.Equal(global::Avalonia.Controls.WindowState.FullScreen, replay.WindowState);
        Assert.True(replay.IsVisible);
        shell.Hide();
        Dispatcher.UIThread.RunJobs();
        Assert.True(replay.IsVisible);
    });

    // WPF JustDropHostService.cs:101,285 -> ChaosWebViewHost.FocusWeb (:877-883): the page gets the keyboard.
    [Fact]
    public void RefocusAndReplayDuckFocusThePage() => Run(shell =>
    {
        var focused = new System.Collections.Generic.List<GameWindow>();
        GameWindow.JustDropFocusPageForTests = focused.Add;
        try
        {
            JustDropService.SetServerEnabledForTests(true);
            shell.ShowTab("justdrop");
            var shop = Open()!;
            focused.Clear();
            shell.ShowTab("justdrop");
            Assert.Same(shop, Assert.Single(focused));
            focused.Clear();
            Assert.Same(shop, GameWindow.LaunchJustDropReplay("kept-order", shell));
            Assert.Same(shop, Assert.Single(focused));
            shop.Close();
            Dispatcher.UIThread.RunJobs();
            focused.Clear();
            var replay = GameWindow.LaunchJustDropReplay("kept-order", shell)!;
            Assert.Same(replay, Assert.Single(focused));
        }
        finally { GameWindow.JustDropFocusPageForTests = null; }
    });

    [Fact]
    public void BrowserFailureClosesShopAndReplayAndRestoresThePanel() => Run(shell =>
    {
        JustDropService.SetServerEnabledForTests(true);
        shell.ShowTab("justdrop");
        var shop = Open()!;
        shop.Web.OnBrowserProcessFailed();
        Dispatcher.UIThread.RunJobs();
        Assert.False(shop.IsVisible);
        Assert.Null(Open());

        var replay = GameWindow.LaunchJustDropReplay("kept-order", shell)!;
        Assert.Equal(global::Avalonia.Controls.WindowState.Minimized, shell.WindowState);
        replay.Web.OnBrowserProcessFailed();
        Dispatcher.UIThread.RunJobs();
        Assert.False(replay.IsVisible);
        Assert.Equal(global::Avalonia.Controls.WindowState.Normal, shell.WindowState);
    });

    [Theory]
    [InlineData(global::Avalonia.Controls.WindowState.Normal, global::Avalonia.Controls.WindowState.Normal)]
    [InlineData(global::Avalonia.Controls.WindowState.Maximized, global::Avalonia.Controls.WindowState.Maximized)]
    [InlineData(global::Avalonia.Controls.WindowState.FullScreen, global::Avalonia.Controls.WindowState.Normal)]
    public void ClosingReplayRestoresAndActivatesPanel(global::Avalonia.Controls.WindowState initial, global::Avalonia.Controls.WindowState expected) => Run(shell =>
    {
        shell.WindowState = initial;
        var replay = GameWindow.LaunchJustDropReplay("kept-order", shell)!;
        bool activated = false;
        replay.JustDropActivatePanelForTests = () => { activated = true; shell.Activate(); };
        replay.Close();
        Dispatcher.UIThread.RunJobs();
        Assert.True(activated);
        Assert.Equal(expected, shell.WindowState);
        Assert.True(shell.IsActive);
    });

    [Fact]
    public void ShopCountsEveryOpenOnceAndUsesItsOwnChromiumProfile() => Run(shell =>
    {
        var state = ConditioningControlPanel.Services.EmiDesk.EmiState.Current;
        state.OpenScore.Remove("justdrop");
        state.UsageAt.Remove("justdrop");
        JustDropService.SetServerEnabledForTests(false);
        shell.ShowTab("justdrop");
        Assert.False(state.OpenScore.ContainsKey("justdrop"));
        JustDropService.SetServerEnabledForTests(true);
        shell.ShowTab("justdrop");
        var w = Open()!;
        double first = state.OpenScore["justdrop"];
        Assert.Equal(1, first);
        Assert.Equal(GameWindow.JustDropBrowserArguments, w.Web.WindowsBrowserArguments);
        Assert.Equal(Path.Combine(CorePaths.UserData, "browser_data_avalonia_justdrop"), w.Web.WindowsUserDataFolder);
        shell.ShowTab("justdrop");
        Assert.Same(w, Open());
        Assert.InRange(state.OpenScore["justdrop"], first + 0.99, first + 1);
    });

    [Fact]
    public void ShowTab_OpensTheShopOnlyWhenTheDoorIsOpen_AndPanicClosesIt() => Run(shell =>
    {
        var tab = shell.CurrentTab;
        JustDropService.SetServerEnabledForTests(false);
        shell.ShowTab("justdrop");
        Dispatcher.UIThread.RunJobs();
        Assert.Null(Open());                              // a door nobody can see is a no-op
        Assert.Equal(tab, shell.CurrentTab);              // and never a redirect

        JustDropService.SetServerEnabledForTests(true);
        shell.ShowTab("justdrop");
        Dispatcher.UIThread.RunJobs();
        var w = Open();
        Assert.NotNull(w);
        Assert.Equal(tab, shell.CurrentTab);              // a window, not a tab
        Assert.Equal("https://app.cclabs.app/dashboard/express", w!.PageUrl!.ToString());   // signed out: no handoff
        Assert.True(w.Web.InjectCarrier);                 // the remote page gets the shared chrome.webview carrier
        Assert.Equal(GameWindow.JustDropEscapeScript, w.Web.WindowsDocumentStartScript);
        Assert.Contains("keydown", w.Web.WindowsDocumentStartScript);
        Assert.Contains("ccp-host-escape", w.Web.WindowsDocumentStartScript);
        Assert.False(w.Web.AllowNavigation!(new Uri("https://evil.example/")));
        Assert.True(w.Web.AllowNavigation!(new Uri("https://app.cclabs.app/express/play?order=A")));

        shell.ShowTab("justdrop");                        // a live window is refocused, never a second shop
        Dispatcher.UIThread.RunJobs();
        Assert.Single(GameWindow.OpenWindowsForTests(), x => x.Spec.Id == GameWindow.JustDropId);

        PanicSurfaces.All.Single(x => x.Id == "games").Stop(shell);
        Dispatcher.UIThread.RunJobs();
        Assert.Null(Open());
    });

    // WPF ChaosWebViewHost.cs:1570-1578: the Esc bridge is registered before the page's first script. On WebKitGTK it
    // rides the carrier's user-script seam, after the carrier it posts through, and before the held navigation.
    [Fact]
    public void EscapeHookIsRegisteredAtDocumentStartOnWebKitGtk() => Run(shell =>
    {
        if (!OperatingSystem.IsLinux()) return;   // WebView2 path: ShowTab_OpensTheShopOnlyWhenTheDoorIsOpen_AndPanicClosesIt
        JustDropService.SetServerEnabledForTests(true);
        shell.ShowTab("justdrop");
        Dispatcher.UIThread.RunJobs();
        var w = Open()!;
        var installed = new List<string>();
        var pending = new TaskCompletionSource<bool>();
        // NativeCarrierInvoker carries the document-start script as well as the carrier shim.
        w.Web.NativeCarrierInvoker = script => { installed.Add(script); return script == WebHost.CarrierShim ? Task.FromResult(true) : pending.Task; };
        w.Web.NewScrolllerEngine()(true);
        Assert.Equal(new[] { WebHost.CarrierShim, GameWindow.JustDropEscapeScript }, installed);
        Assert.Null(w.Web.ScrolllerGate);                 // the page waits for the hook
        pending.SetResult(true);
        Dispatcher.UIThread.RunJobs();
        Assert.True(w.Web.ScrolllerGate);
        // The hook only listens: it never cancels the key, so the app's own panic and Esc paths still get it.
        Assert.DoesNotContain("preventDefault", GameWindow.JustDropEscapeScript);
        Assert.DoesNotContain("stopPropagation", GameWindow.JustDropEscapeScript);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ShopTestRestoresEmiUsageAndStopsThePendingSave(bool hadEntries) => AvaloniaTestDispatcher.Run(() =>
        WithRestoredEmiUsage(() =>
        {
            var state = EmiState.Current;
            const string id = GameWindow.JustDropId;
            state.Usage.Remove(id); state.OpenScore.Remove(id); state.UsageAt.Remove(id);
            if (hadEntries) { state.Usage[id] = 12; state.OpenScore[id] = 3.5; state.UsageAt[id] = 1234; }
            Timer? scheduled = null;
            Assert.Throws<InvalidOperationException>(() => Run(shell =>
            {
                JustDropService.SetServerEnabledForTests(true);
                shell.ShowTab("justdrop");
                Assert.NotEqual(hadEntries ? 12 : 0, state.Usage[id]);
                scheduled = Assert.IsType<Timer>(EmiSaveTimer.GetValue(null));
                throw new InvalidOperationException(); // cleanup must run after a failed assertion too
            }));
            Assert.Equal(hadEntries, state.Usage.ContainsKey(id));
            Assert.Equal(hadEntries, state.OpenScore.ContainsKey(id));
            Assert.Equal(hadEntries, state.UsageAt.ContainsKey(id));
            if (hadEntries) { Assert.Equal(12, state.Usage[id]); Assert.Equal(3.5, state.OpenScore[id]); Assert.Equal(1234, state.UsageAt[id]); }
            Assert.Null(EmiSaveTimer.GetValue(null));
            Assert.False(scheduled!.Change(500, Timeout.Infinite));
        }));

    [Fact]
    public void PostedEmiSaveRunsAfterUsageIsRestored() => AvaloniaTestDispatcher.Run(() =>
        WithRestoredEmiUsage(() =>
        {
            var state = EmiState.Current;
            const string id = GameWindow.JustDropId;
            state.Usage[id] = 71;
            bool ran = false;
            int observed = 0;
            using var posted = new ManualResetEvent(false);
            var context = new SaveProbeContext(posted, () =>
            {
                ran = true;
                state.Usage.TryGetValue(id, out observed);
            });
            WithRestoredEmiUsage(() =>
            {
                EmiState.NoteUsage(id);
                Assert.True(posted.WaitOne(TimeSpan.FromSeconds(5))); // callback is queued, UI is still blocked here
                Assert.False(ran);
            }, context);
            Assert.True(ran);
            Assert.Equal(71, observed);
        }));

    [Fact]
    public void EmiSaveThatAlreadyRanIsRewrittenAfterUsageRestoration() => AvaloniaTestDispatcher.Run(() =>
        WithRestoredEmiUsage(() =>
        {
            var state = EmiState.Current;
            const string id = GameWindow.JustDropId;
            state.Usage[id] = 71;
            WithRestoredEmiUsage(() =>
            {
                EmiState.NoteUsage(id);
                EmiState.SaveNow(); // the timer may have fired before cleanup
            });
            var saved = Newtonsoft.Json.Linq.JObject.Parse(File.ReadAllText(EmiState.FilePath));
            Assert.Equal(71, (int?)saved["usage"]?[id]);
        }));

    private sealed class SaveProbeContext(ManualResetEvent posted, Action beforeSave) : SynchronizationContext
    {
        public override void Post(SendOrPostCallback callback, object? state)
        {
            Dispatcher.UIThread.Post(() => { beforeSave(); callback(state); });
            posted.Set();
        }
    }

    [Fact]
    public void EscapeDuringTheFirstAllowedNavigationRestoresTheWindow() => Run(shell =>
    {
        JustDropService.SetServerEnabledForTests(true);
        shell.ShowTab("justdrop");
        var w = Open()!;
        const string escape = "{\"type\":\"ccp-host-escape\"}";
        w.WindowState = global::Avalonia.Controls.WindowState.FullScreen;
        w.Web.OnWebMessage(escape); // no accepted navigation
        Assert.Equal(global::Avalonia.Controls.WindowState.FullScreen, w.WindowState);
        w.Web.RecordAllowedNavigation(new Uri("https://app.cclabs.app.evil.example/"));
        w.Web.OnWebMessage(escape);
        Assert.Equal(global::Avalonia.Controls.WindowState.FullScreen, w.WindowState);
        w.Web.RecordAllowedNavigation(new Uri(JustDropHandoff.SiteOrigin + JustDropHandoff.ShopPath));
        w.Web.OnWebMessage("{\"type\":\"ready\"}");
        Assert.Equal(global::Avalonia.Controls.WindowState.FullScreen, w.WindowState);
        Assert.Null(w.Web.CurrentUrl); // still loading, not a simulated completion
        w.Web.OnWebMessage(escape);
        Assert.Equal(global::Avalonia.Controls.WindowState.Normal, w.WindowState);
        w.WindowState = global::Avalonia.Controls.WindowState.FullScreen;
        w.Web.OnNavigationCompleted(null); // a completion without a URL clears the in-flight authority
        w.Web.OnWebMessage(escape);
        Assert.Equal(global::Avalonia.Controls.WindowState.FullScreen, w.WindowState);
    });

    [Fact]
    public void TheTokenRidesTheHandoffOnce_AndPageFramesReachCore() => Run(shell =>
    {
        JustDropService.SetServerEnabledForTests(true);
        shell.ShowTab("justdrop");
        Dispatcher.UIThread.RunJobs();
        var w = Open()!;
        var handoff = new Uri("https://app.cclabs.app/api/auth/desktop-session?unified_id=u1&next=%2Fdashboard%2Fexpress");
        var s = CoreSettings.Current;
        CoreSecrets.RetrieveProvider = n => n == CoreSecrets.AuthToken ? "tok" : null;   // AuthToken lives in CoreSecrets
        (s.PlayerLevel, s.JustDropXpDayKey, s.JustDropCreditedToday) = (1, null, 0);   // P02: the 40 below needs both
        (string, string)? sent = null;
        bool Take(string n, string v) { sent = (n, v); return true; }
        Assert.False(w.Web.Stamp(new Uri("https://app.cclabs.app/dashboard/express"), Take));
        Assert.False(w.Web.Stamp(handoff, (_, _) => false));   // the engine refused it: not spent
        Assert.True(w.Web.Stamp(handoff, Take));               // the window's own rule, as wired
        Assert.Equal(("X-CCP-Auth-Token", "tok"), sent);
        Assert.False(w.Web.Stamp(handoff, Take));              // spent: a reload or a frame never gets it again

        double paid = 0;
        int posted = 0;
        CoreProgression.AddXPProvider = (xp, _) => paid += xp;
        w.Posted += _ => posted++;
        w.HandleMessage("{\"source\":\"justdrop\",\"v\":1,\"type\":\"ready\",\"payload\":{}}");
        w.HandleMessage("{\"source\":\"justdrop\",\"v\":1,\"type\":\"session-complete\",\"payload\":{\"orderCode\":\"JD-" + Guid.NewGuid().ToString("N") + "\",\"sizeId\":\"S\"}}");
        Assert.Equal(40, paid);                           // untimed first play: a taste (Core settlement)
        Assert.Equal(0, posted);                          // the site never gets the local games' init
        Assert.True(w.IsVisible);                         // and no game frame closes it
    });

    /// <summary>WPF JustDropHostService.cs:268-321,422: an enveloped assets-request gets exactly one 'assets' answer of its
    /// kind (empty where this engine cannot serve the urls); a bare frame gets none; the map goes with the window.</summary>
    [Fact]
    public void AssetsRequestIsAnsweredOncePerAsk_AndTheMapGoesOnClose() => Run(shell =>
    {
        JustDropService.SetServerEnabledForTests(true);
        shell.ShowTab("justdrop");
        Dispatcher.UIThread.RunJobs();
        var w = Open()!;
        Assert.NotNull(w.JustDropAssets);
        var posted = new System.Collections.Generic.List<string>();
        w.Posted += posted.Add;
        // Base answers host asks only from the live site in the v1 envelope (JustDropBridge.IsSiteSource).
        w.Web.OnNavigationCompleted(new Uri(JustDropHandoff.SiteOrigin + JustDropHandoff.ShopPath));
        w.HandleMessage("{\"type\":\"assets-request\",\"payload\":{\"kind\":\"image\",\"max\":5}}");
        w.HandleMessage("{\"source\":\"justdrop\",\"v\":1,\"type\":\"assets-request\",\"payload\":{\"kind\":\"video\",\"max\":5}}");
        for (var i = 0; i < 200 && posted.Count == 0; i++) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(10); }
        Dispatcher.UIThread.RunJobs();
        var answer = Assert.Single(posted);
        var o = Newtonsoft.Json.Linq.JObject.Parse(answer);
        Assert.Equal(("ccp-host", "assets", "video"), ((string?)o["source"], (string?)o["type"], (string?)o["payload"]!["kind"]));
        Assert.IsType<Newtonsoft.Json.Linq.JArray>(o["payload"]!["items"]);
        if (!OperatingSystem.IsWindows()) Assert.Empty((Newtonsoft.Json.Linq.JArray)o["payload"]!["items"]!);
        w.Close();
        Dispatcher.UIThread.RunJobs();
        Assert.Null(w.JustDropAssets);
    });

    /// <summary>WPF JustDropAssetHost.cs:158-237 on WebKitGTK: the scheme twin of a listed url is answered from the map
    /// that handed it out (whole, ranged, CORS for the site); a foreign host or a closed window's id is a 404.</summary>
    [Fact]
    public void SchemeUrlsAreAnsweredByTheirOwnWindowOnly()
    {
        var file = Path.Combine(Path.GetTempPath(), $"jd-{Guid.NewGuid():N}.png");
        File.WriteAllBytes(file, new byte[] { 1, 2, 3, 4, 5 });
        var map = new JustDropAssetMap(video => video ? new() : new() { (file, new() { Ext = ".png", Video = false, DiskPath = file }) });
        try
        {
            var url = JustDropAssetTransport.ToScheme(Assert.Single(map.List(false, 5)));
            Assert.StartsWith("ccp-justdrop://justdrop-assets.ccp/", url);
            Assert.Equal(404, JustDropAssetTransport.Answer("GET", url, null).Status);   // not attached yet
            JustDropAssetTransport.Track(map);
            var whole = JustDropAssetTransport.Answer("GET", url, null);
            using (var body = new MemoryStream()) { whole.Body!.CopyTo(body); whole.Body.Dispose(); Assert.Equal(5, body.Length); }
            Assert.Equal((200, "image/png"), (whole.Status, JustDropAssetTransport.ContentTypeOf(whole.Headers)));
            Assert.Contains("Access-Control-Allow-Origin: " + JustDropBridge.SiteOrigin, whole.Headers);
            var part = JustDropAssetTransport.Answer("GET", url, "bytes=1-2");
            part.Body?.Dispose();
            Assert.Contains("Content-Range: bytes 1-2/5", part.Headers);
            Assert.Equal(404, JustDropAssetTransport.Answer("GET", url.Replace("justdrop-assets.ccp", "evil.test"), null).Status);
            Assert.Equal(404, JustDropAssetTransport.Answer("GET", url.Replace("ccp-justdrop:", "https:"), null).Status);
            JustDropAssetTransport.Detach(map);
            Assert.Equal(404, JustDropAssetTransport.Answer("GET", url, null).Status);
        }
        finally { JustDropAssetTransport.Detach(map); File.Delete(file); }
    }

    /// <summary>WPF JustDropHostService.cs:105-108,249-253 keeps the site bridge after auth redirects;
    /// ChaosWebViewHost.cs:238,1704 applies its document fence only to NavigatePage transfers.</summary>
    [Theory]
    [InlineData(JustDropHandoff.ShopPath)]
    [InlineData(JustDropHandoff.PlayerPath)]
    public void SignedInHandoffRedirect_StillDeliversSiteMessages(string destination) => AvaloniaTestDispatcher.Run(() =>
    {
        var settings = new SettingsService();
        CoreSettings.ServiceProvider = () => settings;
        CoreAccount.UnifiedUserId = "handoff-test-user";
        CoreSecrets.RetrieveProvider = name => name == CoreSecrets.AuthToken ? "test-token" : null;
        (settings.Current.PlayerLevel, settings.Current.JustDropXpDayKey, settings.Current.JustDropCreditedToday) = (1, "", 0);
        var root = Directory.CreateTempSubdirectory("jd-redirect-").FullName;
        CreditedOrders.FilePathOverride = Path.Combine(root, "credited.json");
        using var server = new WebAssetServer(root);
        var w = new GameWindow(GameWindow.Games[GameWindow.JustDropId] with { Query = destination });
        try
        {
            w.Load(server);
            Assert.Equal(JustDropHandoff.HandoffPath, w.PageUrl!.AbsolutePath);
            Assert.Contains(Uri.EscapeDataString(destination), w.PageUrl.Query);
            double paid = 0;
            CoreProgression.AddXPProvider = (xp, _) => paid += xp;
            var complete = "{\"source\":\"justdrop\",\"v\":1,\"type\":\"session-complete\",\"payload\":{\"orderCode\":\"JD-"
                + Guid.NewGuid().ToString("N") + "\",\"sizeId\":\"S\"}}";
            w.Web.OnWebMessage(complete);   // no completed navigation yet
            Assert.Equal(0, paid);
            w.Web.RecordAllowedNavigation(w.PageUrl);
            w.Web.OnWebMessage(complete);   // even an accepted in-flight page cannot send business frames yet
            Assert.Equal(0, paid);
            foreach (var foreign in new[]
            {
                "https://evil.example" + destination,
                "https://app.cclabs.app.evil.example" + destination,
                "http://app.cclabs.app" + destination,
                "https://app.cclabs.app:444" + destination,
            })
            {
                var url = new Uri(foreign);
                Assert.False(w.Web.AllowNavigation!(url));
                w.Web.OnNavigationCompleted(url);
                w.Web.OnWebMessage(complete);
                Assert.Equal(0, paid);
            }
            var redirected = new Uri(JustDropHandoff.SiteOrigin + destination);
            Assert.True(w.Web.AllowNavigation!(redirected));
            w.Web.OnNavigationCompleted(redirected);
            w.Web.OnWebMessage(complete);
            Assert.Equal(40, paid);   // Core's untimed first-play settlement proves completion reached it
            Assert.Equal(JustDropHandoff.HandoffPath, w.PageUrl.AbsolutePath);   // the requested URL stays the handoff
        }
        finally { w.Close(); Directory.Delete(root, true); }
    });

    /// <summary>Declutter wave 2 (2026-11-15): Just Drop left Studio's strip for the launcher's Tools door.
    /// No pill is drawn any more; the key still opens the shop and leaves the page on screen alone.</summary>
    [Fact]
    public void TheStripDrawsNoPillAndTheKeyStillOpensTheShop() => Run(shell =>
    {
        JustDropService.SetServerEnabledForTests(true);
        shell.ShowTab("presets");
        Dispatcher.UIThread.RunJobs();
        var strip = shell.PageStrip!;
        Assert.NotNull(strip.PillFor("presets"));
        Assert.Null(strip.PillFor("justdrop"));
        Assert.Null(Open());
        shell.ShowTab("justdrop");                        // ShowTab -> OpenJustDrop -> GameWindow.Launch
        Dispatcher.UIThread.RunJobs();
        Assert.NotNull(Open());
        Assert.Equal("presets", shell.CurrentTab);
    });

    [Fact]
    public void ThePremiumShelfCardReachesTheDoor() => Assert.True(ExclusivesTabView.IsOnThisBuild("justdrop"));
}
