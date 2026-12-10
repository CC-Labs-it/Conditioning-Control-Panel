using System;
using System.IO;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using Avalonia.Skia;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Games;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Services;
using Newtonsoft.Json.Linq;
using Xunit;

namespace CCP.Avalonia.Tests;

public sealed class FypPanicLadderTests
{
    // WPF MainWindow.xaml.cs:1776: in ladder mode the feed consumes the panic key.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PanicKeyHonoursFeedLadderAndOverride(bool overridesAll) => AvaloniaTestDispatcher.Run(() =>
    {
        if (Application.Current is null)
            AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>()
                .WithInterFont()
                .With(global::ConditioningControlPanel.Avalonia.Platform.AppFonts.Options())
                .ConfigureFonts(global::ConditioningControlPanel.Avalonia.Platform.AppFonts.Register)
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
        var oldProvider = CoreSettings.ServiceProvider;
        var oldSurfaces = PanicSurfaces.All;
        var service = new SettingsService();
        CoreSettings.ServiceProvider = () => service;
        service.Current.PanicKeyEnabled = true;
        service.Current.PanicKey = "F8";
        service.Current.PanicOverridesAll = overridesAll;
        var stops = new List<string>();
        PanicSurfaces.All = new[] { new PanicSurfaces.Surface("probe", _ => stops.Add("stop")) };
        var shell = new MainShellWindow();
        var feed = new GameWindow(GameWindow.Games[GameWindow.FypId]);
        try
        {
            feed.Show();
            Assert.True(GameWindow.IsForYouOnScreen());
            shell.HandlePanicKeyPress(new DateTime(2026, 1, 1));
            Assert.Equal(overridesAll, feed.IsVisible);
            Assert.Equal(overridesAll ? 1 : 0, stops.Count);
        }
        finally
        {
            feed.Close();
            shell.Close();
            PanicSurfaces.All = oldSurfaces;
            CoreSettings.ServiceProvider = oldProvider;
        }
    });
    // WPF FypGhostOverlay.Diagnose order: no X11 = unsupported, no compositor = composition-disabled. Windows
    // runs the DWM mirror, which checks composition itself (Win32GhostMirror.Diagnose).
    [Theory]
    [InlineData(true, false, false, null)]
    [InlineData(false, false, true, "unsupported")]
    [InlineData(false, true, false, "composition-disabled")]
    [InlineData(false, true, true, null)]
    public void GhostRefusalFollowsThePlatform(bool windows, bool x11, bool compositing, string? expected)
        => Assert.Equal(expected, GameWindow.FypGhostRefusal(windows, x11, compositing));

    // WPF FypGhostOverlay.Diagnose (:142): composition, then colour key, then registration, then source size.
    [Theory]
    [InlineData(false, false, 1, 0, 0, "composition-disabled")]
    [InlineData(true, false, 1, 0, 0, "colorkey-rejected")]
    [InlineData(true, true, unchecked((int)0x80070006), 0, 0, "thumbnail-register-failed-0x80070006")]
    [InlineData(true, true, 0, 0, 720, "thumbnail-source-empty")]
    [InlineData(true, true, 0, 1280, 720, null)]
    public void WindowsMirrorDiagnoseFollowsWpfOrder(bool composed, bool key, int hr, int w, int h, string? expected)
        => Assert.Equal(expected, global::ConditioningControlPanel.Avalonia.Platform.Win32GhostMirror.Diagnose(composed, key, hr, w, h));

    /// <summary>WPF EnterGhost (FypHostService.cs:458-591) on Windows: the feed parks off every monitor, still shown,
    /// and a DWM mirror (FypGhostOverlay.cs:286) covers its home monitor at the user's opacity. The feed window never
    /// gets alpha or click-through (WebView2 goes black, :14). Panic rung 1, the games panic and a refusing mirror
    /// all close the mirror and give the window back where it was.</summary>
    [Fact]
    public void WindowsGhostParksTheFeedBehindAMirrorAndPanicClosesIt() => AvaloniaTestDispatcher.Run(() =>
    {
        if (Application.Current is null)
            AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>().WithInterFont()
                .With(global::ConditioningControlPanel.Avalonia.Platform.AppFonts.Options())
                .ConfigureFonts(global::ConditioningControlPanel.Avalonia.Platform.AppFonts.Register)
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        var oldProvider = CoreSettings.ServiceProvider;
        var old = (GameWindow.FypGhostSupport, GameWindow.FypGhostClickThrough, GameWindow.FypGhostOpacity, GameWindow.FypGhostButtonConfigure,
            GameWindow.FypGhostMirror, GameWindow.FypGhostMirrorOpacity, GameWindow.FypGhostNow);
        var service = new SettingsService();
        CoreSettings.ServiceProvider = () => service;
        var s = service.Current;
        (s.PanicKeyEnabled, s.PanicKey, s.PanicOverridesAll, s.FypWindowOpacity) = (true, "F8", false, 0.5);
        int feedStyleCalls = 0, opened = 0, closed = 0;
        int resyncs = 0, resyncsAtOpen = -1;
        double mirrorAlpha = -1;
        string? refuse = null;
        var home = default(PixelRect);
        var now = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);
        GameWindow.FypGhostNow = () => now;
        GameWindow.FypGhostSupport = () => GameWindow.FypGhostRefusal(true, false, false);
        GameWindow.FypGhostButtonConfigure = (_, _, passive) => passive;
        GameWindow.FypGhostClickThrough = (_, _) => { feedStyleCalls++; return true; };
        GameWindow.FypGhostOpacity = (_, _) => { feedStyleCalls++; return true; };
        GameWindow.FypGhostMirror = (_, bounds, alpha) =>
        {
            opened++;
            (home, mirrorAlpha, resyncsAtOpen) = (bounds, alpha, resyncs);
            return refuse == null ? (new Disposer(() => closed++), null) : (null, refuse);
        };
        GameWindow.FypGhostMirrorOpacity = (_, a) => mirrorAlpha = a;
        var shell = new MainShellWindow();
        var feed = new GameWindow(GameWindow.Games[GameWindow.FypId]);
        var sent = new List<JObject>();
        feed.Posted += json => sent.Add(JObject.Parse(json));
        feed.RenderVisibilityResyncForTests = () => resyncs++;
        void Ghost() => feed.HandleMessage("{\"type\":\"settings-changed\",\"key\":\"clickThrough\",\"value\":true}");
        try
        {
            feed.Show();
            var position = feed.Position;
            Ghost();
            Assert.True(feed.IsFypGhosted);
            Assert.Equal((1, 0.5), (opened, mirrorAlpha));
            Assert.Equal(1, resyncsAtOpen);   // WPF FypHostService.cs:543: the parked feed is woken before the mirror opens
            Assert.True(feed.IsVisible);   // parked, never hidden or minimized: DWM must keep composing it
            Assert.True(feed.Position.X >= home.Right + 200);
            Assert.Equal(2, feed.FypGhostButtons.Count);
            feed.HandleMessage("{\"type\":\"settings-changed\",\"key\":\"windowOpacity\",\"value\":0.3}");
            Assert.Equal(0.3, mirrorAlpha);
            Assert.Equal(0, feedStyleCalls);

            shell.HandlePanicKeyPress(now.ToLocalTime());   // rung 1: mirror gone, window back
            Assert.False(feed.IsFypGhosted);
            Assert.Equal(1, closed);
            Assert.Equal(position, feed.Position);
            Assert.Empty(feed.FypGhostButtons);

            Ghost();
            var buttons = feed.FypGhostButtons.ToArray();
            GameWindow.CloseAllForPanic();   // the "games" panic surface
            Assert.Equal(2, closed);
            Assert.False(feed.IsVisible);
            Assert.All(buttons, b => Assert.False(b.IsVisible));

            feed = new GameWindow(GameWindow.Games[GameWindow.FypId]);
            feed.Posted += json => sent.Add(JObject.Parse(json));
            feed.Show();
            position = feed.Position;
            refuse = "thumbnail-source-empty";   // a mirror that cannot compose: stay solid, say why
            Ghost();
            Assert.False(feed.IsFypGhosted);
            Assert.Equal("thumbnail-source-empty", (string?)sent.Last()["reason"]);
            Assert.Equal(position, feed.Position);
            Assert.Empty(feed.FypGhostButtons);
            Assert.Equal(0, feedStyleCalls);
        }
        finally
        {
            feed.Close();
            shell.Close();
            (GameWindow.FypGhostSupport, GameWindow.FypGhostClickThrough, GameWindow.FypGhostOpacity, GameWindow.FypGhostButtonConfigure,
                GameWindow.FypGhostMirror, GameWindow.FypGhostMirrorOpacity, GameWindow.FypGhostNow) = old;
            CoreSettings.ServiceProvider = oldProvider;
        }
    });

    private static void WithWindowsGhostFeed(Action<GameWindow, MainShellWindow, DateTime> body) => AvaloniaTestDispatcher.Run(() =>
    {
        if (Application.Current is null)
            AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>().WithInterFont()
                .With(AppFonts.Options()).ConfigureFonts(AppFonts.Register)
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        var oldProvider = CoreSettings.ServiceProvider;
        var old = (GameWindow.FypGhostSupport, GameWindow.FypGhostButtonConfigure, GameWindow.FypGhostMirror,
            GameWindow.FypGhostNow, GameWindow.FypGhostStartTick, GameWindow.FypGhostRaise, GameWindow.FypGhostPark, GameWindow.FypGhostMove);
        var settingsDir = Directory.CreateTempSubdirectory("ccp-fyp-ghost-win-");
        var service = new SettingsService(Path.Combine(settingsDir.FullName, "settings.json"));
        CoreSettings.ServiceProvider = () => service;
        (service.Current.PanicKeyEnabled, service.Current.PanicKey, service.Current.PanicOverridesAll, service.Current.FypWindowOpacity) = (true, "F8", false, 0.5);
        var now = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);
        (GameWindow.FypGhostNow, GameWindow.FypGhostSupport, GameWindow.FypGhostButtonConfigure, GameWindow.FypGhostRaise) =
            (() => now, () => GameWindow.FypGhostRefusal(true, false, false), (_, _, passive) => passive, _ => true);
        var shell = new MainShellWindow();
        var feed = new GameWindow(GameWindow.Games[GameWindow.FypId]);
        try { feed.Show(); body(feed, shell, now); }
        finally
        {
            feed.Close();
            shell.Close();
            (GameWindow.FypGhostSupport, GameWindow.FypGhostButtonConfigure, GameWindow.FypGhostMirror,
                GameWindow.FypGhostNow, GameWindow.FypGhostStartTick, GameWindow.FypGhostRaise, GameWindow.FypGhostPark, GameWindow.FypGhostMove) = old;
            CoreSettings.ServiceProvider = oldProvider;
            settingsDir.Delete(true);
        }
    });

    /// <summary>WPF FypHostService.cs:776-824,957-970: on Windows the parked feed keeps its window chrome
    /// (DWM clips to client area) and never flashes monitor-sized on the home screen before moving off-screen.</summary>
    [Fact]
    public void WindowsGhostParksOffScreenWithoutFullscreenFlashOrChromeStrip() => WithWindowsGhostFeed((feed, _, _) =>
    {
        var home = default(PixelRect);
        int closed = 0;
        GameWindow.FypGhostMirror = (_, bounds, _) => { home = bounds; return (new Disposer(() => closed++), null); };
        var (startPos, startDeco, startTop) = (feed.Position, feed.WindowDecorations, feed.Topmost);
        var seenPositions = new List<PixelPoint>();
        var seenDecos = new List<WindowDecorations>();
        var seenTopmost = new List<bool>();
        feed.PositionChanged += (_, e) => seenPositions.Add(e.Point);
        feed.PropertyChanged += (_, e) =>
        {
            if (e.Property == Window.WindowDecorationsProperty) seenDecos.Add(feed.WindowDecorations);
            else if (e.Property == Window.TopmostProperty) seenTopmost.Add(feed.Topmost);
        };
        feed.HandleMessage("{\"type\":\"settings-changed\",\"key\":\"clickThrough\",\"value\":true}");
        Assert.True(feed.IsFypGhosted);
        Assert.Equal((startDeco, startTop), (feed.WindowDecorations, feed.Topmost));
        Assert.DoesNotContain(WindowDecorations.None, seenDecos);
        Assert.DoesNotContain(true, seenTopmost);
        Assert.True(feed.Position.X >= home.Right + 200);
        Assert.DoesNotContain(home.Position, seenPositions);
        feed.ExitFypGhost();
        Assert.False(feed.IsFypGhosted);
        Assert.Equal((1, startPos, startDeco, startTop), (closed, feed.Position, feed.WindowDecorations, feed.Topmost));

        var winRect = new PixelRect(100, 120, 1296, 839);
        Assert.Equal(new PixelRect(2120, 0, 1936, 1119),
            Win32GhostMirror.ComputeParkRect(new PixelRect(0, 0, 1920, 1080), 1920, winRect, new PixelSize(1280, 800)));
        var moves = new List<PixelRect>();
        PixelRect parkedRect = default;
        GameWindow.FypGhostPark = (_, h, vr) => (winRect, parkedRect = Win32GhostMirror.ComputeParkRect(h, vr, winRect, new PixelSize(1280, 800)));
        GameWindow.FypGhostMove = (_, r) => { moves.Add(r); return true; };
        feed.WindowState = WindowState.Maximized;
        feed.HandleMessage("{\"type\":\"settings-changed\",\"key\":\"clickThrough\",\"value\":true}");
        Assert.True(feed.IsFypGhosted);
        Assert.Equal((WindowState.Normal, startDeco), (feed.WindowState, feed.WindowDecorations));
        feed.WindowState = WindowState.Minimized;
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(parkedRect, Assert.Single(moves));
        feed.ExitFypGhost();
        Assert.Equal((winRect, WindowState.Maximized), (moves[^1], feed.WindowState));
    });

    /// <summary>WPF FypHostService.cs:1105-1110 and Win32GhostMirror.Tick: 5 s tick logs native visible/iconic/cloaked/rect
    /// diagnostics, keeps re-asserting topmost if a diag query fails, and emits nothing after mirror close, exit, or panic.</summary>
    [Fact]
    public void WindowsGhostLogsNativeDiagnosticsAndStopsOnExitCloseAndPanic() => WithWindowsGhostFeed((feed, shell, now) =>
    {
        var oldMirror = (Win32GhostMirror.ColorKeyCheck, Win32GhostMirror.SourceDiagProbe,
            Win32GhostMirror.SourceDiagLog, Win32GhostMirror.TopmostReassert);
        Action? tick = null;
        int ticksStopped = 0, topmostCalls = 0;
        bool colorKeyOk = true, throwDiag = false;
        var logged = new List<Win32GhostMirror.SourceDiag>();
        var sample = new Win32GhostMirror.SourceDiag(true, false, 0, new PixelRect(2120, 0, 1936, 1119));
        Win32GhostMirror? liveMirror = null;
        GameWindow.FypGhostStartTick = a => { tick = a; return new Disposer(() => ticksStopped++); };
        GameWindow.FypGhostMirror = (_, _, _) => (liveMirror = Win32GhostMirror.CreateForTests(new IntPtr(0x100), new IntPtr(0x200)), null);
        Win32GhostMirror.ColorKeyCheck = _ => colorKeyOk;
        Win32GhostMirror.SourceDiagProbe = _ => throwDiag ? throw new InvalidOperationException("probe boom") : sample;
        Win32GhostMirror.SourceDiagLog = logged.Add;
        Win32GhostMirror.TopmostReassert = _ => topmostCalls++;
        void Ghost() => feed.HandleMessage("{\"type\":\"settings-changed\",\"key\":\"clickThrough\",\"value\":true}");
        try
        {
            Ghost();
            var activeTick = tick!;
            activeTick();
            Assert.Equal(sample, Assert.Single(logged));
            Assert.Equal(1, topmostCalls);
            throwDiag = true;
            activeTick(); // failed diag still re-asserts topmost (WPF FypHostService.cs:1112-1113)
            Assert.Equal((1, 2), (logged.Count, topmostCalls));
            throwDiag = false;
            liveMirror!.Dispose();
            Assert.True(liveMirror.Tick()); // closed mirror emits no post-close diagnostics
            Assert.Equal((1, 2), (logged.Count, topmostCalls));
            feed.ExitFypGhost();
            activeTick();
            Assert.Equal((1, 1), (ticksStopped, logged.Count));
            Ghost();
            var lostTick = tick!;
            colorKeyOk = false;
            lostTick(); // colour key loss drops ghost without healthy diag (WPF FypHostService.cs:1096-1104)
            Assert.False(feed.IsFypGhosted);
            Assert.Equal((2, 1), (ticksStopped, logged.Count));
            colorKeyOk = true;
            Ghost();
            var panicTick = tick!;
            shell.HandlePanicKeyPress(now.ToLocalTime());
            panicTick();
            Assert.False(feed.IsFypGhosted);
            Assert.Equal((3, 1), (ticksStopped, logged.Count));
            Ghost();
            var closeTick = tick!;
            GameWindow.CloseAllForPanic();
            closeTick();
            Assert.False(feed.IsFypGhosted);
            Assert.Equal((4, 1), (ticksStopped, logged.Count));
        }
        finally
        {
            (Win32GhostMirror.ColorKeyCheck, Win32GhostMirror.SourceDiagProbe,
                Win32GhostMirror.SourceDiagLog, Win32GhostMirror.TopmostReassert) = oldMirror;
        }
    });

    private sealed class Disposer(Action dispose) : IDisposable { public void Dispose() => dispose(); }

    /// <summary>WPF FypHostService.cs:779 (5 s tick on the mirror path), :797-803 (colour key lost = drop ghost,
    /// ghost-unavailable colorkey-lost), :828 (re-assert topmost), :695/:748 (veto SC_MINIMIZE and the cascade
    /// hide, heal a minimized parked source). Panic stops the tick.</summary>
    [Fact]
    public void WindowsGhostTickWatchesColourKeyAndSurvivesShowDesktop() => AvaloniaTestDispatcher.Run(() =>
    {
        if (Application.Current is null)
            AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>().WithInterFont()
                .With(global::ConditioningControlPanel.Avalonia.Platform.AppFonts.Options())
                .ConfigureFonts(global::ConditioningControlPanel.Avalonia.Platform.AppFonts.Register)
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        var oldProvider = CoreSettings.ServiceProvider;
        var old = (GameWindow.FypGhostSupport, GameWindow.FypGhostButtonConfigure, GameWindow.FypGhostMirror, GameWindow.FypGhostNow,
            GameWindow.FypGhostStartTick, GameWindow.FypGhostMirrorTick, GameWindow.FypGhostMirrorRefresh, GameWindow.FypGhostRaise);
        var service = new SettingsService();
        CoreSettings.ServiceProvider = () => service;
        (service.Current.PanicKeyEnabled, service.Current.PanicKey, service.Current.PanicOverridesAll) = (true, "F8", false);
        Action? tick = null;
        int ticksStopped = 0, refreshes = 0, raises = 0;
        bool keyOk = true;
        var now = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);
        GameWindow.FypGhostNow = () => now;
        GameWindow.FypGhostSupport = () => GameWindow.FypGhostRefusal(true, false, false);
        GameWindow.FypGhostButtonConfigure = (_, _, passive) => passive;
        GameWindow.FypGhostMirror = (_, _, _) => (new Disposer(() => { }), null);
        GameWindow.FypGhostStartTick = a => { tick = a; return new Disposer(() => { ticksStopped++; tick = null; }); };
        GameWindow.FypGhostMirrorTick = _ => keyOk;
        GameWindow.FypGhostMirrorRefresh = _ => refreshes++;
        GameWindow.FypGhostRaise = _ => { raises++; return true; };
        var shell = new MainShellWindow();
        var feed = new GameWindow(GameWindow.Games[GameWindow.FypId]);
        var sent = new List<JObject>();
        feed.Posted += json => sent.Add(JObject.Parse(json));
        void Ghost() => feed.HandleMessage("{\"type\":\"settings-changed\",\"key\":\"clickThrough\",\"value\":true}");
        try
        {
            feed.Show();
            Ghost();
            Assert.True(feed.IsFypGhosted);
            Assert.NotNull(tick);   // the mirror path runs the 5 s tick
            var park = feed.Position;
            tick!();
            Assert.True(feed.IsFypGhosted);
            Assert.Equal(2, raises);   // gear and speaker back on top

            bool handled = false;
            feed.FypGhostWndProc(IntPtr.Zero, 0x0112, new IntPtr(0xF020), IntPtr.Zero, ref handled);
            Assert.True(handled);   // SC_MINIMIZE vetoed
            handled = false;
            feed.FypGhostWndProc(IntPtr.Zero, 0x0018, IntPtr.Zero, new IntPtr(1), ref handled);
            Assert.True(handled);   // cascade hide vetoed
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(1, refreshes);

            feed.WindowState = WindowState.Minimized;   // a minimize that got through anyway
            Dispatcher.UIThread.RunJobs();
            Assert.True(feed.IsFypGhosted);
            Assert.Equal(WindowState.Normal, feed.WindowState);
            Assert.Equal(park, feed.Position);
            Assert.Equal(2, refreshes);

            keyOk = false;   // the mirror lost its colour key: no black sheet
            tick!();
            Assert.False(feed.IsFypGhosted);
            Assert.Equal(1, ticksStopped);
            Assert.Equal("colorkey-lost", (string?)sent.Last()["reason"]);

            keyOk = true;
            Ghost();
            Assert.NotNull(tick);
            shell.HandlePanicKeyPress(now.ToLocalTime());   // panic rung 1 stops the tick
            Assert.False(feed.IsFypGhosted);
            Assert.Equal(2, ticksStopped);
            handled = false;
            feed.FypGhostWndProc(IntPtr.Zero, 0x0112, new IntPtr(0xF020), IntPtr.Zero, ref handled);
            Assert.False(handled);   // never swallows when not ghosted
        }
        finally
        {
            feed.Close();
            shell.Close();
            (GameWindow.FypGhostSupport, GameWindow.FypGhostButtonConfigure, GameWindow.FypGhostMirror, GameWindow.FypGhostNow,
                GameWindow.FypGhostStartTick, GameWindow.FypGhostMirrorTick, GameWindow.FypGhostMirrorRefresh, GameWindow.FypGhostRaise) = old;
            CoreSettings.ServiceProvider = oldProvider;
        }
    });

    /// <summary>WPF EnterGhost/ExitGhost (FypHostService.cs:458, :630), the ghost buttons (:604, :618) and the
    /// two-rung panic ladder (MainWindow.xaml.cs:1776-1795): every rung leaves no button, no click-through and
    /// full alpha behind, and a failed X11 call refuses instead of leaving a half ghost.</summary>
    [Fact]
    public void GhostModeEntersRestoresAndRunsThePanicLadder() => AvaloniaTestDispatcher.Run(() =>
    {
        if (Application.Current is null)
            AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>()
                .WithInterFont()
                .With(global::ConditioningControlPanel.Avalonia.Platform.AppFonts.Options())
                .ConfigureFonts(global::ConditioningControlPanel.Avalonia.Platform.AppFonts.Register)
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
        var oldProvider = CoreSettings.ServiceProvider;
        var old = (GameWindow.FypGhostSupport, GameWindow.FypGhostClickThrough, GameWindow.FypGhostOpacity, GameWindow.FypGhostNow, GameWindow.FypGhostButtonConfigure, GameWindow.FypGhostMirror);
        var oldAssets = CorePaths.EffectiveAssetsProvider;
        var lib = System.IO.Directory.CreateTempSubdirectory("fyp-ghost-").FullName;
        CorePaths.EffectiveAssetsProvider = () => lib;   // the page-reboot rung builds a manifest
        var service = new SettingsService();
        CoreSettings.ServiceProvider = () => service;
        var s = service.Current;
        s.PanicKeyEnabled = true;
        s.PanicKey = "F8";
        s.PanicOverridesAll = false;
        s.FypWindowOpacity = 0.5;
        s.FypMuted = false;
        bool clickThrough = false, opacityOk = true;
        double alpha = 1;
        var now = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);
        GameWindow.FypGhostButtonConfigure = (_, _, passive) => passive; // headless has no native window
        GameWindow.FypGhostSupport = () => null;
        GameWindow.FypGhostMirror = null;   // pin the X11 path: on Windows the default is the DWM mirror
        GameWindow.FypGhostClickThrough = (_, on) => { clickThrough = on; return true; };
        GameWindow.FypGhostOpacity = (_, a) => { alpha = a; return opacityOk; };
        GameWindow.FypGhostNow = () => now;
        var shell = new MainShellWindow();
        var feed = new GameWindow(GameWindow.Games[GameWindow.FypId]);
        var sent = new List<JObject>();
        feed.Posted += json => sent.Add(JObject.Parse(json));
        void Ghost(bool on) => feed.HandleMessage("{\"type\":\"settings-changed\",\"key\":\"clickThrough\",\"value\":" + (on ? "true" : "false") + "}");
        void AssertSolid()
        {
            Assert.False(feed.IsFypGhosted);
            Assert.False(clickThrough);
            Assert.Equal(1.0, alpha);
            Assert.Empty(feed.FypGhostButtons);
            Assert.False((bool)sent.Last(o => (string?)o["type"] == "clickThrough")["on"]!);
        }
        try
        {
            feed.Show();
            var (deco, top) = (feed.WindowDecorations, feed.Topmost);
            s.FypWindowOpacity = double.NaN;
            Ghost(true);
            Assert.True(feed.IsFypGhosted);
            Assert.True(clickThrough);
            Assert.Equal(1.0, alpha); // WPF non-finite fallback on entry
            feed.HandleMessage("{\"type\":\"settings-changed\",\"key\":\"windowOpacity\",\"value\":\"NaN\"}");
            Assert.True(double.IsNaN(s.FypWindowOpacity));
            Assert.Equal(1.0, alpha); // and on a live update
            feed.ExitFypGhost();
            typeof(ConditioningControlPanel.Models.AppSettings).GetField("_fypWindowOpacity", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.SetValue(s, 0.0);
            Ghost(true);
            Assert.Equal(0.01, alpha); // a corrupted persisted value
            feed.HandleMessage("{\"type\":\"settings-changed\",\"key\":\"windowOpacity\",\"value\":0.5}");
            Assert.Equal(0.5, alpha);
            Assert.True(feed.Topmost);
            Assert.Equal(2, feed.FypGhostButtons.Count);
            Assert.All(feed.FypGhostButtons, b => Assert.True(b.IsVisible));
            Assert.False(GameWindow.IsForYouOnScreen());   // a ghost does not own the screen (WPF BubbleCountService.cs:225)
            feed.HandleMessage("{\"type\":\"settings-changed\",\"key\":\"windowOpacity\",\"value\":0.3}");
            Assert.Equal(0.3, alpha);
            feed.FypGhostMute();
            Assert.True(s.FypMuted);
            Assert.True((bool)sent.Last()["on"]!);
            Assert.Equal("setMuted", (string?)sent.Last()["type"]);
            Assert.True(feed.IsFypGhosted);   // mute stays a ghost

            shell.HandlePanicKeyPress(now.ToLocalTime());   // rung 1: ghost off
            AssertSolid();
            Assert.Equal((deco, top), (feed.WindowDecorations, feed.Topmost));
            Assert.True(feed.IsVisible && GameWindow.IsForYouOnScreen());
            shell.HandlePanicKeyPress(now.ToLocalTime());   // the reflexive double-tap is swallowed
            Assert.True(feed.IsVisible);

            Ghost(true);
            feed.FypGhostGear();   // gear: solid again, options up
            AssertSolid();
            Assert.Equal("openOptions", (string?)sent.Last()["type"]);

            GameWindow.FypGhostButtonConfigure = (_, _, _) => false;
            Ghost(true); // no passive buttons: fail closed and restore the feed
            Assert.Equal("mirror-threw", (string?)sent.Last()["reason"]);
            AssertSolid();
            GameWindow.FypGhostButtonConfigure = (_, _, passive) => passive;

            opacityOk = false;   // an X11 call that fails refuses, never a half ghost
            Ghost(true);
            Assert.Equal("mirror-failed", (string?)sent.Last()["reason"]);
            AssertSolid();
            opacityOk = true;

            Ghost(true);
            feed.HandleMessage("{\"type\":\"ready\"}");   // a page reboot under the ghost gives the window back
            AssertSolid();

            Ghost(true);
            var buttons = feed.FypGhostButtons.ToArray();
            now = now.AddSeconds(5);
            shell.HandlePanicKeyPress(now.ToLocalTime());   // rung 1 again
            now = now.AddSeconds(5);
            shell.HandlePanicKeyPress(now.ToLocalTime());   // rung 2: close
            Assert.False(feed.IsVisible);
            Assert.All(buttons, b => Assert.False(b.IsVisible));
        }
        finally
        {
            feed.Close();
            shell.Close();
            (GameWindow.FypGhostSupport, GameWindow.FypGhostClickThrough, GameWindow.FypGhostOpacity, GameWindow.FypGhostNow, GameWindow.FypGhostButtonConfigure, GameWindow.FypGhostMirror) = old;
            CorePaths.EffectiveAssetsProvider = oldAssets;
            CoreSettings.ServiceProvider = oldProvider;
            System.IO.Directory.Delete(lib, true);
        }
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void GhostMinimizeOrHideRestoresInputAndClosesControls(bool minimize) => AvaloniaTestDispatcher.Run(() =>
    {
        if (Application.Current is null)
            AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>().WithInterFont()
                .With(global::ConditioningControlPanel.Avalonia.Platform.AppFonts.Options())
                .ConfigureFonts(global::ConditioningControlPanel.Avalonia.Platform.AppFonts.Register)
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        var old = (GameWindow.FypGhostSupport, GameWindow.FypGhostClickThrough, GameWindow.FypGhostOpacity, GameWindow.FypGhostButtonConfigure, GameWindow.FypGhostMirror);
        bool through = false;
        double alpha = 1;
        GameWindow.FypGhostSupport = () => null;
        GameWindow.FypGhostMirror = null;   // pin the X11 path: on Windows the default is the DWM mirror
        GameWindow.FypGhostButtonConfigure = (_, _, passive) => passive;
        GameWindow.FypGhostClickThrough = (_, on) => { through = on; return true; };
        GameWindow.FypGhostOpacity = (_, value) => { alpha = value; return true; };
        var feed = new GameWindow(GameWindow.Games[GameWindow.FypId]);
        try
        {
            feed.Show();
            var position = feed.Position;
            feed.HandleMessage("{\"type\":\"settings-changed\",\"key\":\"clickThrough\",\"value\":true}");
            var buttons = feed.FypGhostButtons.ToArray();
            Assert.True(feed.IsFypGhosted);
            if (minimize) feed.WindowState = global::Avalonia.Controls.WindowState.Minimized;
            else feed.Hide();
            global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.False(feed.IsFypGhosted);
            Assert.False(through);
            Assert.Equal(1, alpha);
            Assert.Empty(feed.FypGhostButtons);
            Assert.All(buttons, button => Assert.False(button.IsVisible));
            Assert.Equal(position, feed.Position);
            if (minimize) Assert.Equal(global::Avalonia.Controls.WindowState.Normal, feed.WindowState);
            else
            {
                Assert.Same(feed, GameWindow.Launch(GameWindow.FypId));
                Assert.True(feed.IsVisible);
                feed.Close();
                Assert.DoesNotContain(feed, GameWindow.OpenWindowsForTests());
            }
        }
        finally
        {
            feed.Close();
            (GameWindow.FypGhostSupport, GameWindow.FypGhostClickThrough, GameWindow.FypGhostOpacity, GameWindow.FypGhostButtonConfigure, GameWindow.FypGhostMirror) = old;
        }
    });

    /// <summary>WPF Close (:138): a feed closed while ghosted (override panic, the games surface) leaves nothing.</summary>
    [Fact]
    public void ClosingAGhostedFeedRestoresEverything() => AvaloniaTestDispatcher.Run(() =>
    {
        if (Application.Current is null)
            AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>()
                .WithInterFont()
                .With(global::ConditioningControlPanel.Avalonia.Platform.AppFonts.Options())
                .ConfigureFonts(global::ConditioningControlPanel.Avalonia.Platform.AppFonts.Register)
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
        var oldProvider = CoreSettings.ServiceProvider;
        var old = (GameWindow.FypGhostSupport, GameWindow.FypGhostClickThrough, GameWindow.FypGhostOpacity, GameWindow.FypGhostButtonConfigure, GameWindow.FypGhostMirror);
        var service = new SettingsService();
        CoreSettings.ServiceProvider = () => service;
        bool clickThrough = false;
        GameWindow.FypGhostButtonConfigure = (_, _, passive) => passive; // headless has no native window
        GameWindow.FypGhostSupport = () => null;
        GameWindow.FypGhostMirror = null;   // pin the X11 path: on Windows the default is the DWM mirror
        GameWindow.FypGhostClickThrough = (_, on) => { clickThrough = on; return true; };
        GameWindow.FypGhostOpacity = (_, _) => true;
        var feed = new GameWindow(GameWindow.Games[GameWindow.FypId]);
        try
        {
            feed.Show();
            feed.HandleMessage("{\"type\":\"settings-changed\",\"key\":\"clickThrough\",\"value\":true}");
            var buttons = feed.FypGhostButtons.ToArray();
            Assert.Equal(2, buttons.Length);
            GameWindow.CloseAllForPanic();   // the "games" panic surface (PanicSurfaces.cs:44)
            Assert.False(feed.IsVisible);
            Assert.False(feed.IsFypGhosted);
            Assert.False(clickThrough);
            Assert.All(buttons, b => Assert.False(b.IsVisible));
        }
        finally
        {
            feed.Close();
            (GameWindow.FypGhostSupport, GameWindow.FypGhostClickThrough, GameWindow.FypGhostOpacity, GameWindow.FypGhostButtonConfigure, GameWindow.FypGhostMirror) = old;
            CoreSettings.ServiceProvider = oldProvider;
        }
    });
    [Theory]
    [InlineData("exit")]
    [InlineData("minimize")]
    [InlineData("hide")]
    [InlineData("close")]
    [InlineData("start-failure")]
    [InlineData("repair-start-failure")]
    public void GhostReassertsAndStops(string exit) => AvaloniaTestDispatcher.Run(() =>
    {
        if (Application.Current is null)
            AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>().WithInterFont()
                .With(global::ConditioningControlPanel.Avalonia.Platform.AppFonts.Options())
                .ConfigureFonts(global::ConditioningControlPanel.Avalonia.Platform.AppFonts.Register)
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        var old = (GameWindow.FypGhostSupport, GameWindow.FypGhostClickThrough, GameWindow.FypGhostOpacity,
            GameWindow.FypGhostButtonConfigure, GameWindow.FypGhostRaise, GameWindow.FypGhostRaiseManaged, GameWindow.FypGhostStartTick, GameWindow.FypGhostStartButtonRepair, GameWindow.FypGhostMirror);
        Action? tick = null, repair = null;
        bool stopped = false, repairStopped = false, through = false;
        var raised = new List<(string operation, global::Avalonia.Controls.TopLevel window)>();
        GameWindow.FypGhostSupport = () => null;
        GameWindow.FypGhostMirror = null;   // pin the X11 path: on Windows the default is the DWM mirror
        GameWindow.FypGhostClickThrough = (_, on) => { through = on; return true; };
        GameWindow.FypGhostOpacity = (_, _) => true;
        GameWindow.FypGhostButtonConfigure = (_, _, passive) => passive;
        GameWindow.FypGhostRaise = w => { raised.Add(("direct", w)); return true; };
        GameWindow.FypGhostRaiseManaged = w => { raised.Add(("managed", w)); return true; };
        GameWindow.FypGhostStartTick = action =>
        {
            if (exit == "start-failure") throw new InvalidOperationException();
            tick = action;
            return new TickDisposal(() => stopped = true);
        };
        GameWindow.FypGhostStartButtonRepair = action =>
        {
            if (exit == "repair-start-failure") throw new InvalidOperationException();
            repair = action;
            return new TickDisposal(() => repairStopped = true);
        };
        var feed = new GameWindow(GameWindow.Games[GameWindow.FypId]);
        var sent = new List<JObject>();
        feed.Posted += json => sent.Add(JObject.Parse(json));
        try
        {
            feed.Show();
            feed.HandleMessage("{\"type\":\"settings-changed\",\"key\":\"clickThrough\",\"value\":true}");
            if (exit == "start-failure" || exit == "repair-start-failure")
            {
                Assert.False(feed.IsFypGhosted);
                Assert.False(through);
                Assert.Empty(feed.FypGhostButtons);
                Assert.Contains(sent, o => (string?)o["type"] == "ghost-unavailable");
                if (exit == "repair-start-failure") Assert.True(stopped);
                return;
            }
            Assert.True(feed.IsFypGhosted);
            var buttons = feed.FypGhostButtons.ToArray();
            tick!();
            Assert.Equal(new[] { ("managed", (global::Avalonia.Controls.TopLevel)feed), ("direct", buttons[0]), ("direct", buttons[1]) }, raised);
            raised.Clear();
            repair!(); // The WM may finish raising the feed after the five second tick.
            Assert.Equal(new[] { ("direct", (global::Avalonia.Controls.TopLevel)buttons[0]), ("direct", buttons[1]) }, raised);
            if (exit == "exit") feed.ExitFypGhost();
            else if (exit == "minimize") feed.WindowState = global::Avalonia.Controls.WindowState.Minimized;
            else if (exit == "hide") feed.Hide();
            else feed.Close();
            global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.True(stopped);
            Assert.True(repairStopped);
            raised.Clear();
            tick();
            repair();
            Assert.Empty(raised);
        }
        finally
        {
            feed.Close();
            (GameWindow.FypGhostSupport, GameWindow.FypGhostClickThrough, GameWindow.FypGhostOpacity,
                GameWindow.FypGhostButtonConfigure, GameWindow.FypGhostRaise, GameWindow.FypGhostRaiseManaged, GameWindow.FypGhostStartTick, GameWindow.FypGhostStartButtonRepair, GameWindow.FypGhostMirror) = old;
        }
    });

    private static void WithWindowsGhostTest(Action<MainShellWindow, GameWindow, List<string>, Func<int>, DateTime> body) =>
        AvaloniaTestDispatcher.Run(() =>
        {
            if (Application.Current is null)
                AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>().WithInterFont()
                    .With(global::ConditioningControlPanel.Avalonia.Platform.AppFonts.Options())
                    .ConfigureFonts(global::ConditioningControlPanel.Avalonia.Platform.AppFonts.Register)
                    .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
            var oldProvider = CoreSettings.ServiceProvider;
            var old = (GameWindow.FypGhostSupport, GameWindow.FypGhostButtonConfigure, GameWindow.FypGhostMirror,
                GameWindow.FypGhostNow, GameWindow.FypGhostStartTick, GameWindow.FypGhostMirrorRefresh);
            var settingsDir = Directory.CreateTempSubdirectory("ccp-fyp-ghost-").FullName;
            var service = new SettingsService(Path.Combine(settingsDir, "settings.json"));
            CoreSettings.ServiceProvider = () => service;
            (service.Current.PanicKeyEnabled, service.Current.PanicKey, service.Current.PanicOverridesAll) = (true, "F8", false);
            int mirrorClosed = 0;
            var events = new List<string>();
            var now = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);
            GameWindow.FypGhostNow = () => now;
            GameWindow.FypGhostSupport = () => GameWindow.FypGhostRefusal(true, false, false);
            GameWindow.FypGhostButtonConfigure = (_, _, passive) => passive;
            GameWindow.FypGhostMirror = (_, _, _) => (new Disposer(() => mirrorClosed++), null);
            GameWindow.FypGhostStartTick = _ => new Disposer(() => { });
            GameWindow.FypGhostMirrorRefresh = _ => events.Add("refresh");
            var shell = new MainShellWindow();
            var feed = new GameWindow(GameWindow.Games[GameWindow.FypId]);
            feed.RenderVisibilityResyncForTests = () => events.Add("resync");
            try { body(shell, feed, events, () => mirrorClosed, now); }
            finally
            {
                feed.Close();
                shell.Close();
                (GameWindow.FypGhostSupport, GameWindow.FypGhostButtonConfigure, GameWindow.FypGhostMirror,
                    GameWindow.FypGhostNow, GameWindow.FypGhostStartTick, GameWindow.FypGhostMirrorRefresh) = old;
                CoreSettings.ServiceProvider = oldProvider;
                // The shell's close (and the panic it ran) leave a debounced save armed on this private service; its
                // thread-pool write held settings.json.<guid>.tmp open while the folder was deleted (CI IOException).
                // Sealing disarms the debounce and waits out a write already in flight, so no writer is left.
                service.SealForReset();
                for (int attempt = 0; ; attempt++)
                {
                    try { Directory.Delete(settingsDir, true); break; }
                    catch (IOException) when (attempt < 20) { System.Threading.Thread.Sleep(50); }   // a scanner's brief handle
                }
            }
        });

    /// <summary>WPF FypHostService.cs:963-969,978-979: un-minimize before restoring bounds so the rect does not
    /// land on a minimized window, then kick WebView2 render visibility once on exit.</summary>
    [Theory]
    [InlineData(WindowState.Normal)]
    [InlineData(WindowState.Maximized)]
    public void WindowsGhostUnminimizesBeforeRestoreAndKicksRenderOnExit(WindowState initialState) =>
        WithWindowsGhostTest((shell, feed, events, _, now) =>
        {
            feed.WindowState = initialState;
            feed.Show();
            var homePos = feed.Position;
            feed.HandleMessage("{\"type\":\"settings-changed\",\"key\":\"clickThrough\",\"value\":true}");
            Assert.True(feed.IsFypGhosted);
            // #5960 (WPF FypHostService.cs:543): ghost entry wakes the parked feed once before the mirror opens.
            Assert.Equal(new[] { "resync" }, events);
            events.Clear();

            // Simulate a minimize slipping through right before exit (WPF FypHostService.cs:959-963).
            feed.WindowState = WindowState.Minimized;
            WindowState? stateAtBoundsRestore = null;
            feed.PropertyChanged += (_, e) =>
            {
                if (e.Property == Window.WindowDecorationsProperty && feed.WindowDecorations != WindowDecorations.None)
                    stateAtBoundsRestore = feed.WindowState;
            };
            // #6160 keeps the chrome while parked (WPF FypHostService.cs:776-824), so the bounds restore shows as a move.
            feed.PositionChanged += (_, _) => stateAtBoundsRestore ??= feed.WindowState;

            shell.HandlePanicKeyPress(now.ToLocalTime());
            Assert.False(feed.IsFypGhosted);
            Assert.Equal(WindowState.Normal, stateAtBoundsRestore);
            Assert.Equal(homePos, feed.Position);
            Assert.Equal(initialState, feed.WindowState);
            Assert.Equal(new[] { "resync" }, events);

            Dispatcher.UIThread.RunJobs();
            Assert.Equal(new[] { "resync" }, events);
            Assert.Equal(homePos, feed.Position);
            Assert.Equal(initialState, feed.WindowState);
        });

    /// <summary>WPF FypHostService.cs:1029-1038: healing a hidden or minimized parked ghost source kicks render
    /// visibility before refreshing the DWM thumbnail.</summary>
    [Fact]
    public void WindowsGhostHealKicksRenderBeforeThumbnailRefresh() =>
        WithWindowsGhostTest((_, feed, events, _, _) =>
        {
            feed.Show();
            feed.HandleMessage("{\"type\":\"settings-changed\",\"key\":\"clickThrough\",\"value\":true}");
            Assert.True(feed.IsFypGhosted);
            // #5960 (WPF FypHostService.cs:543): ghost entry wakes the parked feed once before the mirror opens.
            Assert.Equal(new[] { "resync" }, events);
            events.Clear();
            var park = feed.Position;

            bool handled = false;
            feed.FypGhostWndProc(IntPtr.Zero, 0x0018, IntPtr.Zero, new IntPtr(1), ref handled);
            Assert.True(handled);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(new[] { "resync", "refresh" }, events);

            events.Clear();
            feed.WindowState = WindowState.Minimized;
            Dispatcher.UIThread.RunJobs();
            Assert.True(feed.IsFypGhosted);
            Assert.Equal(WindowState.Normal, feed.WindowState);
            Assert.Equal(park, feed.Position);
            Assert.Equal(new[] { "resync", "refresh" }, events);
        });

    /// <summary>Safety path: panic close must win over queued heals and closing WM_SHOWWINDOW without kicking
    /// render visibility or resurrecting the closed feed.</summary>
    [Fact]
    public void PanicCloseWinsOverQueuedGhostHealAndSkipsRenderKick() =>
        WithWindowsGhostTest((_, feed, events, mirrorClosed, _) =>
        {
            bool vetoedDuringClose = false;
            feed.Closing += (_, _) =>
            {
                bool h = false;
                feed.FypGhostWndProc(IntPtr.Zero, 0x0018, IntPtr.Zero, new IntPtr(1), ref h);
                vetoedDuringClose = h;
            };
            feed.Show();
            feed.HandleMessage("{\"type\":\"settings-changed\",\"key\":\"clickThrough\",\"value\":true}");
            Assert.True(feed.IsFypGhosted);
            // #5960 (WPF FypHostService.cs:543): ghost entry wakes the parked feed once before the mirror opens.
            Assert.Equal(new[] { "resync" }, events);
            events.Clear();
            var buttons = feed.FypGhostButtons.ToArray();

            // Queue both hide-heal and minimize-heal, then panic-close before the dispatcher drains them.
            bool handled = false;
            feed.FypGhostWndProc(IntPtr.Zero, 0x0018, IntPtr.Zero, new IntPtr(1), ref handled);
            Assert.True(handled);
            feed.WindowState = WindowState.Minimized;
            GameWindow.CloseAllForPanic();
            Dispatcher.UIThread.RunJobs();

            Assert.False(vetoedDuringClose);
            Assert.False(feed.IsVisible);
            Assert.False(feed.IsFypGhosted);
            Assert.Equal(1, mirrorClosed());
            Assert.All(buttons, b => Assert.False(b.IsVisible));
            Assert.Empty(events);
        });
    // WPF FypHostService.cs:105,833,974 and ChaosWebViewHost.cs:970-1005: ghost mode suspends native
    // main-window glue, holds it off across owner state changes, resumes on exit/refusal, and never re-links on panic close.
    [Fact]
    public void GhostModeSuspendsMainWindowOwnerAndPanicCloseLeavesNoStaleHook() => AvaloniaTestDispatcher.Run(() =>
    {
        if (Application.Current is null)
            AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>().WithInterFont()
                .With(global::ConditioningControlPanel.Avalonia.Platform.AppFonts.Options())
                .ConfigureFonts(global::ConditioningControlPanel.Avalonia.Platform.AppFonts.Register)
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        var oldProvider = CoreSettings.ServiceProvider;
        var old = (GameWindow.FypGhostSupport, GameWindow.FypGhostButtonConfigure, GameWindow.FypGhostMirror, GameWindow.FypGhostNow);
        var oldOwner = (global::ConditioningControlPanel.Avalonia.Platform.NativeWindowOwner.HandleForTests,
            global::ConditioningControlPanel.Avalonia.Platform.NativeWindowOwner.SetForTests);
        var service = new SettingsService();
        CoreSettings.ServiceProvider = () => service;
        (service.Current.PanicKeyEnabled, service.Current.PanicKey, service.Current.PanicOverridesAll) = (true, "F8", false);
        string? refuse = null;
        int linkCalls = 0, unlinkCalls = 0;
        var now = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);
        GameWindow.FypGhostNow = () => now;
        GameWindow.FypGhostSupport = () => GameWindow.FypGhostRefusal(true, false, false);
        GameWindow.FypGhostButtonConfigure = (_, _, passive) => passive;
        GameWindow.FypGhostMirror = (_, _, _) => refuse == null ? (new Disposer(() => { }), null) : (null, refuse);
        global::ConditioningControlPanel.Avalonia.Platform.NativeWindowOwner.HandleForTests = _ => new global::Avalonia.Platform.PlatformHandle(new IntPtr(42), "HWND");
        global::ConditioningControlPanel.Avalonia.Platform.NativeWindowOwner.SetForTests = (_, target) => { if (target is null) unlinkCalls++; else linkCalls++; return true; };
        var shell = new MainShellWindow();
        var feed = new GameWindow(GameWindow.Games[GameWindow.FypId]);
        void Ghost() => feed.HandleMessage("{\"type\":\"settings-changed\",\"key\":\"clickThrough\",\"value\":true}");
        try
        {
            shell.Show(); feed.Show();
            feed.AttachEligibleGameOwner(shell);
            Assert.True(feed.JustDropOwnerLinked);
            int linksBeforeGhost = linkCalls;

            Ghost();
            Assert.True(feed.IsFypGhosted);
            Assert.False(feed.JustDropOwnerLinked);
            shell.WindowState = WindowState.Minimized; shell.WindowState = WindowState.Normal; Dispatcher.UIThread.RunJobs();
            Assert.False(feed.JustDropOwnerLinked);
            Assert.Equal(linksBeforeGhost, linkCalls);

            shell.HandlePanicKeyPress(now.ToLocalTime());
            Assert.False(feed.IsFypGhosted);
            Assert.True(feed.JustDropOwnerLinked);
            Assert.True(linkCalls > linksBeforeGhost);

            refuse = "thumbnail-source-empty";
            Ghost();
            Assert.False(feed.IsFypGhosted);
            Assert.True(feed.JustDropOwnerLinked);
            refuse = null;

            Ghost();
            Assert.False(feed.JustDropOwnerLinked);
            int linksBeforePanic = linkCalls;
            GameWindow.CloseAllForPanic();
            Assert.False(feed.IsVisible || feed.IsFypGhosted || feed.JustDropOwnerLinked);
            Assert.Equal(linksBeforePanic, linkCalls);
            int linksAfterClose = linkCalls, unlinksAfterClose = unlinkCalls;
            shell.WindowState = WindowState.Minimized; shell.WindowState = WindowState.Normal; Dispatcher.UIThread.RunJobs();
            Assert.Equal((linksAfterClose, unlinksAfterClose), (linkCalls, unlinkCalls));
        }
        finally
        {
            feed.Close(); shell.Close(); Dispatcher.UIThread.RunJobs();
            (GameWindow.FypGhostSupport, GameWindow.FypGhostButtonConfigure, GameWindow.FypGhostMirror, GameWindow.FypGhostNow) = old;
            (global::ConditioningControlPanel.Avalonia.Platform.NativeWindowOwner.HandleForTests,
                global::ConditioningControlPanel.Avalonia.Platform.NativeWindowOwner.SetForTests) = oldOwner;
            CoreSettings.ServiceProvider = oldProvider;
        }
    });

    private sealed class TickDisposal(Action stop) : IDisposable
    {
        public void Dispose() => stop();
    }

}
