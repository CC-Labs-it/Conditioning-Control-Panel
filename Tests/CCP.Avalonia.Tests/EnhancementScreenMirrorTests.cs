using System;
using System.Linq;
using System.Collections.Generic;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Platform;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Controls;
using ConditioningControlPanel.Avalonia.Views.Features;
using ConditioningControlPanel.Avalonia.Views.Deeper;
using ConditioningControlPanel.Services;
using Xunit;
namespace CCP.Avalonia.Tests;
public sealed class EnhancementScreenMirrorTests {
    private sealed class FakeTopology : IDisplayTopology {
        public int ActiveScreenCount => 2;
        public List<bool> Calls { get; } = new();
        public int Result { get; set; }
        public Action<bool>? OnApply { get; set; }
        public int Apply(bool clone) { Calls.Add(clone); OnApply?.Invoke(clone); return Result; }
    }
    internal static Screen MakeScreen(int x, bool primary) {
        var screen = (Screen)Activator.CreateInstance(typeof(PlatformScreen),
            new object[] { new PlatformHandle(new IntPtr(x + 1), "headless-test") })!;
        var bounds = new PixelRect(x, 0, 1920, 1080);
        typeof(Screen).GetProperty(nameof(Screen.Scaling))!.SetValue(screen, 1.0); typeof(Screen).GetProperty(nameof(Screen.Bounds))!.SetValue(screen, bounds);
        typeof(Screen).GetProperty(nameof(Screen.WorkingArea))!.SetValue(screen, bounds); typeof(Screen).GetProperty(nameof(Screen.IsPrimary))!.SetValue(screen, primary);
        return screen;
    }
    private static Task Run(bool dualMonitor, Action<EnhancementPlayerWindow, WebHost, FakeTopology, DisplayMirror> check) => RunAsync(dualMonitor, (p, h, t, m) => { check(p, h, t, m); return Task.CompletedTask; });
    private static Task RunAsync(bool dualMonitor, Func<EnhancementPlayerWindow, WebHost, FakeTopology, DisplayMirror, Task> check) =>
        AvaloniaTestDispatcher.RunAsync(async () => {
            if (Application.Current is null)
                AppBuilder.Configure<ConditioningControlPanel.Avalonia.App>().UseSkia().WithInterFont()
                    .With(AppFonts.Options(systemEmoji: false))
                    .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                    .SetupWithoutStarting();
            var s = CoreSettings.Current; var old = (ScreenList.QueryOverride, s.DualMonitorEnabled, s.OfflineMode, s.StrictLockEnabled, CoreEngine.Video, ScreenMirrorHead.Override); s.OfflineMode = false; s.DualMonitorEnabled = dualMonitor;
            var screens = new[] { MakeScreen(0, true), MakeScreen(1920, false) }; ScreenList.QueryOverride = _ => screens;
            var topo = new FakeTopology(); var mirror = new DisplayMirror(topo);
            ScreenMirrorHead.Override = mirror; EnhancementPlayerWindow? shell = null;
            try {
                shell = new EnhancementPlayerWindow(null, null); shell.Show(); Dispatcher.UIThread.RunJobs();
                await check(shell, shell.FindControl<WebHost>("VideoBrowser")!, topo, mirror);
            }
            finally {
                try { shell?.Close(); Dispatcher.UIThread.RunJobs(); }
                finally { (ScreenList.QueryOverride, s.DualMonitorEnabled, s.OfflineMode, s.StrictLockEnabled, CoreEngine.Video, ScreenMirrorHead.Override) = old; }
            }
        });
    private static Window? Fullscreen(EnhancementPlayerWindow player) => player.VideoFullscreenWindow;
    [Theory]
    [InlineData(-3840, -180, 3840, 2160, 1.5, 2560, 1440)]
    [InlineData(1920, 240, 2560, 1440, 1.25, 2048, 1152)]
    [InlineData(0, 0, 1920, 1080, 1.0, 1920, 1080)]
    public Task FullscreenPlacementUsesThePlayerDisplay(int x, int y, int width, int height, double scale, int dipW, int dipH) =>
        Run(false, (_, _, _, _) => {
            var target = MakeScreen(x, x == 0);
            typeof(Screen).GetProperty(nameof(Screen.Bounds))!.SetValue(target, new PixelRect(x, y, width, height));
            typeof(Screen).GetProperty(nameof(Screen.Scaling))!.SetValue(target, scale);
            var host = new Window { Width = 400, Height = 300, WindowStartupLocation = WindowStartupLocation.Manual };
            try {
                EnhancementPlayerWindow.PlaceVideoHost(host, target);
                Assert.Equal(new PixelPoint(x, y), host.Position);
                Assert.Equal((double)dipW, host.Width);
                Assert.Equal((double)dipH, host.Height);
            } finally { host.Close(); }
        });

    [Fact]
    public Task FullscreenWebViewCanResyncWithoutAnotherLayoutChange() => Run(false, (player, browser, _, _) => {
        browser.RetryFailedConstruction = true;
        browser.NativeViewFactory = () => new NativeWebView();
        browser.OnNativeFullscreenEntered();
        Assert.Same(browser, Fullscreen(player)!.Content);
        var url = new Uri("http://127.0.0.1/video");
        Assert.True(browser.Navigate(url));
        browser.OnNavigationCompleted(url);
        Dispatcher.UIThread.RunJobs();
        var calls = 0;
        browser.NativeBoundsResyncForTests = _ => calls++;
        browser.ResyncAfterFullscreenMove();
        browser.ResyncAfterFullscreenMove();
        Assert.Equal(0, calls);
        Dispatcher.UIThread.RunJobs();
        Assert.True(calls > 0);
        const string exit = EnhancementPlayerWindow.BrowserExitFullscreenMessage;
        browser.OnWebMessage(browser.TopFrameToken is { } token
            ? System.Text.Json.JsonSerializer.Serialize(new { ccpTop = token, m = exit })
            : exit);
        Assert.Null(Fullscreen(player));
    });
    [Theory]
    [InlineData("page")]
    [InlineData("escape")]
    [InlineData("f11")]
    [InlineData("outside")]
    [InlineData("player")]
    [InlineData("panic")]
    [InlineData("audio")]
    public Task EveryExitRestoresExtendAndReturnsTheSameHost(string exit) => Run(true, (player, host, topo, mirror) => {
        topo.OnApply = clone => { if (clone) host.OnWebMessage(EnhancementPlayerWindow.BrowserFullscreenOffMessage); };
        host.OnNativeFullscreenEntered();
        var window = Fullscreen(player);
        Assert.NotNull(window); Assert.Same(host, window.Content); Assert.True(mirror.IsMirroring);
        host.OnNativeFullscreenEntered(); // duplicate signal must not clone twice
        Assert.Equal(new[] { true }, topo.Calls);
        switch (exit) {
            case "audio":
                typeof(EnhancementPlayerWindow).GetMethod("ShowMediaPaneFor",
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                    .Invoke(player, new object[] { "audio" });
                break;
            case "page": host.OnWebMessage(EnhancementPlayerWindow.BrowserFullscreenOffMessage); break;
            case "escape":
            case "f11": window.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent,
                Key = exit == "escape" ? Key.Escape : Key.F11 }); break;
            case "outside": window.Close(); break;
            case "player": player.Close(); break;
            case "panic":
                Assert.Single(ConditioningControlPanel.Avalonia.Views.Windows.PanicSurfaces.All, s => s.Id == "deeper-player-fullscreen").Stop(null);
                break;
        }
        Assert.Null(Fullscreen(player)); Assert.False(mirror.IsMirroring); Assert.Equal(new[] { true, false }, topo.Calls);
        Assert.Contains(host, ((Grid)player.FindControl<Border>("VideoPane")!.Child!).Children); });
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public Task F11ExitsOnlyWhenItReachesTheFullscreenHost(bool fromPlayer, bool handledByChild) =>
        Run(true, (player, host, topo, mirror) =>
        {
            host.OnNativeFullscreenEntered();
            var window = Fullscreen(player);
            Assert.NotNull(window);

            var childSawKey = false;
            host.KeyDown += (_, e) =>
            {
                childSawKey = true;
                e.Handled = handledByChild;
            };
            var key = new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.F11 };
            if (fromPlayer)
                player.RaiseEvent(key);
            else
                host.RaiseEvent(key);

            Assert.Equal(!fromPlayer, childSawKey);
            Assert.Equal(!fromPlayer, key.Handled);
            if (fromPlayer || handledByChild)
            {
                Assert.Same(window, Fullscreen(player));
                Assert.True(mirror.IsMirroring);
            }
            else
            {
                Assert.Null(Fullscreen(player));
                Assert.False(mirror.IsMirroring);
            }
        });

    [Fact]
    public Task NavigationKeepsTheHostAndTheClone() => Run(true, (player, host, topo, mirror) => {
        var scripts = new List<string>();
        host.ScriptInvoker = js => { scripts.Add(js); return Task.FromResult<string?>(null); };
        host.OnNativeFullscreenEntered();
        var window = Fullscreen(player);
        host.OnNavigationCompleted(new Uri("http://127.0.0.1:9/video"));
        Assert.Contains("fullscreenchange", host.AllFramesDocumentStartScript);
        Assert.Contains("dblclick", host.AllFramesDocumentStartScript);
        Assert.Contains("F11", host.AllFramesDocumentStartScript);
        Assert.Contains("if(!e.isTrusted)return", host.AllFramesDocumentStartScript);
        Assert.DoesNotContain(scripts, js => js.Contains(player.VideoKeyPrefix)); Assert.Contains("window._ccpForcedFs = true;", scripts);
        Assert.Same(window, Fullscreen(player)); Assert.Same(host, window!.Content); Assert.True(mirror.IsMirroring); Assert.Equal(new[] { true }, topo.Calls); });
    [Fact]
    public Task HostDropsTopmostWhileAnotherWindowHasFocus() => Run(true, (player, host, topo, mirror) => {
        host.OnNativeFullscreenEntered();
        var window = Fullscreen(player)!;
        Assert.True(window.Topmost);
        static void Raise(Window w, string name) => typeof(WindowBase).GetMethod(name,
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.Invoke(w, null);
        Raise(window, "HandleDeactivated");
        Assert.False(window.Topmost);
        Raise(window, "HandleActivated");
        Assert.True(window.Topmost); });
    [Fact]
    public Task SingleScreenSelectionStillFullscreensWithoutCloning() => Run(false, (player, host, topo, mirror) => {
        host.OnNativeFullscreenEntered();
        Assert.NotNull(Fullscreen(player));
        host.OnWebMessage(EnhancementPlayerWindow.BrowserExitFullscreenMessage);
        Assert.Null(Fullscreen(player)); Assert.Empty(topo.Calls); });
    [Fact]
    public Task CloneFailureStillAllowsFullscreenAndNeverRestoresAnUnchangedTopology() => Run(true, (player, host, topo, mirror) => {
        topo.Result = 50;
        host.OnNativeFullscreenEntered();
        Assert.NotNull(Fullscreen(player)); Assert.False(mirror.IsMirroring);
        host.OnWebMessage(EnhancementPlayerWindow.BrowserFullscreenOffMessage);
        Assert.Equal(new[] { true }, topo.Calls); });
    [Fact]
    public Task OnePhysicalScreenNeverRequestsClone() => Run(true, (player, host, topo, mirror) => {
        ScreenList.QueryOverride = _ => new[] { MakeScreen(0, true) };
        host.OnNativeFullscreenEntered();
        Assert.NotNull(Fullscreen(player)); Assert.Empty(topo.Calls); });
    [Fact]
    public Task PanicRetriesAFailedRestore() => Run(true, (player, host, topo, mirror) => {
        host.OnNativeFullscreenEntered();
        topo.Result = 31;
        host.OnWebMessage(EnhancementPlayerWindow.BrowserFullscreenOffMessage);
        Assert.True(mirror.IsMirroring);
        topo.Result = 0;
        ConditioningControlPanel.Avalonia.Views.Windows.PanicSurfaces.All.Single(s => s.Id == "deeper-player-fullscreen").Stop(null);
        Assert.False(mirror.IsMirroring); });
    [Theory]
    [InlineData("reparent")]
    [InlineData("close")]
    [InlineData("cancel")]
    public Task FailedTeardownHidesAndRemainsRetryable(string failure) => Run(true, (player, host, topo, mirror) => {
        host.OnNativeFullscreenEntered(); var window = Fullscreen(player)!;
        EventHandler<WindowClosingEventArgs> broken = (_, e) => e.Cancel = true;
        if (failure == "reparent") player.VideoMoveOverride = () => throw new InvalidOperationException("move");
        else if (failure == "close") player.CloseVideoHost = _ => throw new InvalidOperationException("close"); else window.Closing += broken;
        host.OnWebMessage(EnhancementPlayerWindow.BrowserExitFullscreenMessage);
        Assert.False(window.IsVisible); Assert.False(window.Topmost); Assert.Same(window, Fullscreen(player)); Assert.False(mirror.IsMirroring);
        player.VideoMoveOverride = null; player.CloseVideoHost = w => w.Close(); window.Closing -= broken; EnhancementPlayerWindow.ForceExitFullscreenAll();
        Assert.Null(Fullscreen(player)); Assert.Contains(host, ((Grid)player.FindControl<Border>("VideoPane")!.Child!).Children); });
    [Fact]
    public Task KeysRelayTransportRepeatAndEmergencyHold() => Run(true, (player, host, topo, mirror) => {
        var scripts = new List<string>(); host.ScriptInvoker = js => { scripts.Add(js); return Task.FromResult<string?>("\"ok\""); };
        var now = DateTimeOffset.UtcNow; player.InputNow = () => now;
        typeof(EnhancementPlayerWindow).GetField("_isVideoMode", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.SetValue(player, true);
        typeof(EnhancementPlayerWindow).GetField("_videoNavigated", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.SetValue(player, true);
        typeof(EnhancementPlayerWindow).GetField("_durationSec", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.SetValue(player, 100d);
        var oldVolume = CoreSettings.Current.DeeperPlayerVolume; player.FindControl<Slider>("SliderVolume")!.Value = 50;
        var beforeForgery = scripts.Count;
        host.OnWebMessage("ccp_key:Right:0:0");
        host.OnWebMessage("forged:ccp_key:Right:0:0");
        Assert.Equal(beforeForgery, scripts.Count);
        foreach (var key in new[] { "Space", "Left", "Right", "Up", "Down", "M", "F" }) host.OnWebMessage(player.VideoKeyPrefix + "ccp_key:" + key + ":1:0");
        Assert.Null(Fullscreen(player)); Assert.Empty(topo.Calls); // a page-relayed F never enters
        player.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.F }); player.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyUpEvent, Key = Key.F });
        Assert.NotNull(Fullscreen(player)); Assert.Contains(scripts, x => x.Contains("l.play()")); Assert.Contains(scripts, x => x.Contains("(-30)")); Assert.Contains(scripts, x => x.Contains("(30)"));
        // WPF player:2811-2889: video keys move the slider, and the slider drives the page volume.
        Assert.Contains(scripts, x => x.Contains("l.volume=0.55;")); Assert.Contains(scripts, x => x.Contains("l.volume=0.5;")); Assert.Contains(scripts, x => x.Contains("l.volume=0;"));
        Assert.Equal(0, player.FindControl<Slider>("SliderVolume")!.Value); Assert.Equal(50, CoreSettings.Current.DeeperPlayerVolume);
        host.OnWebMessage(player.VideoKeyPrefix + "ccp_key:Right:0:0"); Assert.Contains(scripts, x => x.Contains("(5)"));
        var nativeCount = scripts.Count; player.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Space }); Assert.Equal(nativeCount + 1, scripts.Count); Assert.Contains(scripts, x => x.Contains("l.pause()"));
        typeof(WindowBase).GetMethod("HandleDeactivated", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.Invoke(player, null); player.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Space }); Assert.Equal(nativeCount + 2, scripts.Count);
        var count = scripts.Count; host.OnWebMessage(player.VideoKeyPrefix + "ccp_key:M:0:1"); Assert.Equal(count, scripts.Count);
        host.OnWebMessage(player.VideoKeyPrefix + "ccp_key:Escape:0:0"); Assert.Null(Fullscreen(player)); now += TimeSpan.FromSeconds(2); host.OnWebMessage(player.VideoKeyPrefix + "ccp_key:Escape:0:1");
        player.TickPlayerInput(); Assert.DoesNotContain(scripts, x => x.Contains("l.pause(); l.currentTime=0"));
        now += TimeSpan.FromSeconds(1); player.TickPlayerInput(); Assert.Contains(scripts, x => x.Contains("l.pause(); l.currentTime=0"));
        Assert.Equal(ConditioningControlPanel.Localization.Loc.Get("deeper_player_status_escape_stopped"), player.FindControl<TextBlock>("TxtStatus")!.Text);
        scripts.Clear(); host.OnWebMessage(player.VideoKeyPrefix + "ccp_key:Escape:0:0"); host.OnWebMessage(player.VideoKeyPrefix + "ccp_keyup:Escape"); now += TimeSpan.FromSeconds(2); host.OnWebMessage(player.VideoKeyPrefix + "ccp_key:Escape:0:1"); now += TimeSpan.FromSeconds(1); player.TickPlayerInput(); Assert.Empty(scripts);
        CoreSettings.Current.StrictLockEnabled = true; host.OnWebMessage(player.VideoKeyPrefix + "ccp_key:Escape:0:0"); now += TimeSpan.FromSeconds(3); host.OnWebMessage(player.VideoKeyPrefix + "ccp_key:Escape:0:1"); player.TickPlayerInput(); Assert.Empty(scripts);
        CoreSettings.Current.StrictLockEnabled = false; host.OnWebMessage(player.VideoKeyPrefix + "ccp_key:Escape:0:0"); now += TimeSpan.FromSeconds(3); player.TickPlayerInput(); Assert.Empty(scripts); // lost key-up silence cancels
        typeof(EnhancementPlayerWindow).GetField("_isVideoMode", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.SetValue(player, false);
        var volume = player.FindControl<Slider>("SliderVolume")!; volume.Value = 50; player.PlayerKey(Key.Up); Assert.Equal(55, volume.Value); player.PlayerKey(Key.Down); Assert.Equal(50, volume.Value);
        player.PlayerKey(Key.M); Assert.Equal(0, volume.Value); player.PlayerKey(Key.M); Assert.Equal(50, volume.Value);
        player.PlayerKey(Key.M); volume.Value = 60; player.PlayerKey(Key.M); Assert.Equal(0, volume.Value); player.PlayerKey(Key.M); Assert.Equal(60, volume.Value);
        player.PlayerKey(Key.Right); Assert.Equal(5d, typeof(EnhancementPlayerWindow).GetField("_currentSec", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(player));
        CoreSettings.Current.DeeperPlayerVolume = oldVolume; });
    [Fact]
    public Task VideoVolumeFollowsTheSliderAndAMuteIsNeverSaved() => RunAsync(false, async (player, host, topo, mirror) => {
        // WPF EnhancementPlayerWindow.xaml.cs:1017-1029, 1361-1364, 1431, 1841.
        var scripts = new List<string>(); host.ScriptInvoker = js => { scripts.Add(js); return Task.FromResult<string?>("\"1|10|1\""); };
        var flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        var oldVolume = CoreSettings.Current.DeeperPlayerVolume;
        try {
            typeof(EnhancementPlayerWindow).GetMethod("ShowMediaPaneFor", flags)!.Invoke(player, new object?[] { "video" });
            Assert.True(player.FindControl<StackPanel>("VolumePanel")!.IsVisible);
            typeof(EnhancementPlayerWindow).GetField("_isVideoMode", flags)!.SetValue(player, true);
            typeof(EnhancementPlayerWindow).GetField("_videoNavigated", flags)!.SetValue(player, true);
            var volume = player.FindControl<Slider>("SliderVolume")!;
            volume.Value = 40; Assert.Contains(scripts, x => x.Contains("l.volume=0.4;l._ccpVol=0.4;")); Assert.Equal(40, CoreSettings.Current.DeeperPlayerVolume);
            player.PlayerKey(Key.M); Assert.Equal(0, volume.Value); Assert.Contains(scripts, x => x.Contains("l.volume=0;")); Assert.Equal(40, CoreSettings.Current.DeeperPlayerVolume);
            // A new page (or a player that mounts late) starts without the stamp, so the poll re-applies the slider.
            scripts.Clear(); await (Task)typeof(EnhancementPlayerWindow).GetMethod("PollVideoTimeAsync", flags)!.Invoke(player, null)!;
            Assert.Contains(scripts, x => x.Contains("if(l._ccpVol!==0){l.volume=0;l._ccpVol=0;}") && x.Contains("l.currentTime+"));
            player.PlayerKey(Key.M); Assert.Equal(40, volume.Value);
            player.PlayerKey(Key.M); volume.Value = 30; Assert.Equal(30, CoreSettings.Current.DeeperPlayerVolume); // a hand-moved slider ends the mute
            player.PlayerKey(Key.M); Assert.Equal(0, volume.Value); player.PlayerKey(Key.M); Assert.Equal(30, volume.Value);
        }
        finally { CoreSettings.Current.DeeperPlayerVolume = oldVolume; }
    });
    [Fact]
    public Task PageMessagesCannotEnterFullscreenButCanLeaveIt() => Run(true, (player, host, topo, mirror) => {
        typeof(EnhancementPlayerWindow).GetField("_isVideoMode", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.SetValue(player, true);
        typeof(EnhancementPlayerWindow).GetField("_videoNavigated", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.SetValue(player, true);
        foreach (var forged in new[] { "ccp_fullscreen_on", "\"ccp_fullscreen_on\"", "ccp_key:F:0:0", "ccp_key:F:1:0" }) host.OnWebMessage(forged);
        Assert.Null(Fullscreen(player)); Assert.Empty(topo.Calls); Assert.False(mirror.IsMirroring);
        Assert.DoesNotContain("ccp_fullscreen_on", EnhancementPlayerWindow.BrowserFullscreenScript);
        // WPF xaml.cs:1663, 2903-2908: an F inside a page with no video still reaches the forced fullscreen. Here the
        // page itself asks the engine (inside the key's own gesture), and the native signal below does the entering.
        Assert.Contains("k==='F'&&!e.repeat&&!any()&&(enter()||page())", EnhancementPlayerWindow.BrowserFullscreenScript);
        Assert.Contains("function page(){var d=document.documentElement;", EnhancementPlayerWindow.BrowserFullscreenScript);
        host.OnNativeFullscreenEntered(); Assert.NotNull(Fullscreen(player)); Assert.True(mirror.IsMirroring);
        host.OnWebMessage(player.VideoKeyPrefix + "ccp_key:F:0:0"); Assert.Null(Fullscreen(player)); Assert.False(mirror.IsMirroring); });
    [Fact]
    public Task ReassertRaisesOnlyTheEffectWindowsWpfSweeps() => Run(false, (player, host, topo, mirror) => {
        var tint = new ConditioningControlPanel.Avalonia.Views.Overlays.TintOverlayWindow();
        var spiral = new ConditioningControlPanel.Avalonia.Views.Overlays.SpiralOverlayWindow();
        // Only a pinned (topmost) stage is reasserted since d0c77305d7 (WPF ChaosBubbleHostOverlay.cs:127-146).
        var stage = new ConditioningControlPanel.Avalonia.Views.Overlays.SharedOverlayStageWindow { Topmost = true };
        var notices = new ConditioningControlPanel.Avalonia.Views.Overlays.FriendNotices(); var hidden = new ConditioningControlPanel.Avalonia.Views.Overlays.TintOverlayWindow();
        var all = new Window[] { notices, stage, spiral, tint }; foreach (var w in all) w.Show();
        var raised = new List<Window>(); player.EffectWindows = () => all.Append(hidden); player.RaiseEffect = raised.Add;
        try { host.OnNativeFullscreenEntered(); Assert.Equal(new Window[] { tint, spiral, stage }, raised); }
        finally { foreach (var w in all) w.Close(); hidden.Close(); } });
    [Fact]
    public Task EffectsAndCursorFollowFullscreenLifecycle() => Run(true, (player, host, topo, mirror) => {
        var tint = new ConditioningControlPanel.Avalonia.Views.Overlays.TintOverlayWindow(); tint.Show();
        var spiral = new ConditioningControlPanel.Avalonia.Views.Overlays.SpiralOverlayWindow(); spiral.Show();
        var other = new Window(); other.Show(); var raised = new List<Window>(); var scripts = new List<string>();
        player.EffectWindows = () => new[] { other, spiral, tint }; player.RaiseEffect = raised.Add;
        host.ScriptInvoker = js => { scripts.Add(js); return Task.FromResult<string?>(null); };
        var now = DateTimeOffset.UtcNow; player.InputNow = () => now;
        try {
            host.OnNativeFullscreenEntered(); Assert.Equal(new Window[] { tint, spiral }, raised); raised.Clear();
            typeof(WindowBase).GetMethod("HandleActivated", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.Invoke(Fullscreen(player), null); Assert.Equal(new Window[] { tint, spiral }, raised);
            now += TimeSpan.FromMilliseconds(1999); player.TickPlayerInput(); Assert.DoesNotContain(scripts, x => x.Contains("cursor='none'"));
            now += TimeSpan.FromMilliseconds(1); player.TickPlayerInput(); Assert.Contains(scripts, x => x.Contains("cursor='none'")); scripts.Clear();
            host.OnWebMessage("ccp_pointer"); Assert.Contains(scripts, x => x.Contains("cursor=''")); scripts.Clear();
            now += TimeSpan.FromMilliseconds(1999); player.TickPlayerInput(); Assert.Empty(scripts);
            now += TimeSpan.FromMilliseconds(1); player.TickPlayerInput(); Assert.Contains(scripts, x => x.Contains("cursor='none'")); raised.Clear();
            var video = CoreEngine.Video; try { CoreEngine.Video = new MandatoryVideoScheduler(null!);
            typeof(MandatoryVideoScheduler).GetField("_playing", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.SetValue(CoreEngine.Video, true);
            player.TickPlayerInput(); Assert.Empty(raised); } finally { CoreEngine.Video = video; }
            host.OnWebMessage(EnhancementPlayerWindow.BrowserExitFullscreenMessage); Assert.Equal(new Window[] { tint, spiral }, raised); Assert.Contains(scripts, x => x.Contains("cursor=''"));
            scripts.Clear(); now += TimeSpan.FromSeconds(3); player.TickPlayerInput(); Assert.Empty(scripts);
        } finally { tint.Close(); spiral.Close(); other.Close(); } });
    [Fact]
    public Task EscapeDownAndUpCloseOnlyTheChangePopup() => Run(false, (player, host, topo, mirror) => {
        CoreSettings.Current.StrictLockEnabled = false; var popup = player.FindControl<global::Avalonia.Controls.Primitives.Popup>("ChangePopup")!; popup.IsOpen = true; Assert.True(popup.IsOpen); Assert.True(player.IsVisible);
        player.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
        player.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyUpEvent, Key = Key.Escape });
        // WPF EnhancementPlayerWindow.xaml:304-306 PopupAnimation="Fade": the popup is a FadePopup (lane j9), held open
        // through its 150 ms fade-out; settle the fade before reading IsOpen.
        global::ConditioningControlPanel.Avalonia.Controls.FadePopup.SettleAll();
        Assert.False(popup.IsOpen); Assert.True(player.IsVisible); });
    [Fact]
    public Task RunRestoresItsStateAfterAFailedCheck() => Run(false, (player, host, topo, mirror) => {
        var s = CoreSettings.Current; var before = (ScreenList.QueryOverride, s.DualMonitorEnabled, s.OfflineMode, s.StrictLockEnabled, CoreEngine.Video, ScreenMirrorHead.Override);
        Assert.Throws<InvalidOperationException>(() => Run(true, (_, _, _, _) => { ScreenList.QueryOverride = _ => Array.Empty<Screen>(); s.StrictLockEnabled = !before.Item4; s.OfflineMode = !before.Item3; CoreEngine.Video = new MandatoryVideoScheduler(null!); throw new InvalidOperationException("probe"); }).GetAwaiter().GetResult());
        Assert.Equal(before, (ScreenList.QueryOverride, s.DualMonitorEnabled, s.OfflineMode, s.StrictLockEnabled, CoreEngine.Video, ScreenMirrorHead.Override)); });
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static WeakReference<Window> CacheClosedHost() { var host = new Window(); ScreenMirrorHead.CachedFor(host); host.Show(); host.Close(); return new(host); }
    [Fact]
    public Task CachedMirrorDoesNotRetainAClosedHost() => RunAsync(false, async (player, host, topo, mirror) => {
        ScreenMirrorHead.Shutdown();
        try { var dead = CacheClosedHost(); await Task.Yield();
            for (var pass = 0; pass < 3; pass++) { AvaloniaHeadlessPlatform.ForceRenderTimerTick(); Dispatcher.UIThread.RunJobs(); GC.Collect(); GC.WaitForPendingFinalizers(); } GC.Collect(); Assert.False(dead.TryGetTarget(out _)); Assert.Equal(0, ScreenMirrorHead.ActiveScreenCount());
            ScreenList.QueryOverride = w => ReferenceEquals(w, player) ? new[] { MakeScreen(0, true), MakeScreen(1920, false) } : Array.Empty<Screen>();
            ScreenMirrorHead.CachedFor(player); Assert.Equal(2, ScreenMirrorHead.ActiveScreenCount());
        } finally { ScreenMirrorHead.Shutdown(); } });
    [Fact]
    public Task HoldHintShowsProgressAndHidesOnEveryCancellation() => Run(false, (player, host, topo, mirror) => {
        var now = DateTimeOffset.UtcNow; player.InputNow = () => now; CoreSettings.Current.StrictLockEnabled = false; typeof(EnhancementPlayerWindow).GetField("_videoNavigated", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.SetValue(player, true);
        var hint = player.FindControl<StackPanel>("HoldEscHint")!; var progress = player.FindControl<ProgressBar>("HoldEscProgress")!; Assert.NotNull(hint); Assert.NotNull(progress); Assert.False(hint.IsVisible);
        host.OnWebMessage(player.VideoKeyPrefix + "ccp_key:Escape:0:0"); Assert.True(hint.IsVisible); Assert.Equal(0, progress.Value); Assert.Equal(ConditioningControlPanel.Localization.Loc.Get("deeper_player_hold_esc_hint"), hint.Children.OfType<TextBlock>().Single().Text);
        now += TimeSpan.FromSeconds(1.5); host.OnWebMessage(player.VideoKeyPrefix + "ccp_key:Escape:0:1"); player.TickPlayerInput(); Assert.Equal(0.5, progress.Value); host.OnWebMessage(player.VideoKeyPrefix + "ccp_keyup:Escape"); Assert.False(hint.IsVisible);
        host.OnWebMessage(player.VideoKeyPrefix + "ccp_key:Escape:0:0"); now += TimeSpan.FromSeconds(3); player.TickPlayerInput(); Assert.False(hint.IsVisible);
        host.OnWebMessage(player.VideoKeyPrefix + "ccp_key:Escape:0:0"); CoreSettings.Current.StrictLockEnabled = true; player.TickPlayerInput(); Assert.False(hint.IsVisible); host.OnWebMessage(player.VideoKeyPrefix + "ccp_key:Escape:0:0"); Assert.False(hint.IsVisible); CoreSettings.Current.StrictLockEnabled = false;
        host.OnWebMessage(player.VideoKeyPrefix + "ccp_key:Escape:0:0"); now += TimeSpan.FromSeconds(1.5); host.OnWebMessage(player.VideoKeyPrefix + "ccp_key:Escape:0:1"); player.TickPlayerInput(); now += TimeSpan.FromSeconds(1.5); host.OnWebMessage(player.VideoKeyPrefix + "ccp_key:Escape:0:1"); player.TickPlayerInput(); Assert.False(hint.IsVisible);
        host.OnWebMessage(player.VideoKeyPrefix + "ccp_key:Escape:0:0"); Assert.True(hint.IsVisible); player.Close(); Assert.False(hint.IsVisible); });
}
