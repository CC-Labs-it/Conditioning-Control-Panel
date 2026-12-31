using System;
using System.Collections.Generic;
using System.Collections.Concurrent;
using System.Linq;
using System.Threading;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using ConditioningControlPanel.Localization;
using Avalonia.Threading;
using ConditioningControlPanel.Avalonia.Views.Controls.Studio;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Services;
using Xunit;
using E = ConditioningControlPanel.Services.BrainDrainKeepClear.BandEntry;
namespace CCP.Avalonia.Tests;
public sealed class BrainDrainIntegrationTests
{
    private static Task Run(Func<Window, Task> test, bool supported = true) => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        var previous = global::ConditioningControlPanel.Avalonia.App.Notifications;
        global::ConditioningControlPanel.Avalonia.App.Notifications = new();
        Window? owner = null;
        var platform = (BrainDrainOverlay.FramesAvailable, BrainDrainOverlay.Unmanage, BrainDrainOverlay.PrepareInput, BrainDrainOverlay.CreatePump);
        try { owner = Setup(supported); await test(owner); }
        finally
        {
            try { BrainDrainOverlay.CloseAll(); owner?.Close(); }
            finally
            {
                global::ConditioningControlPanel.Avalonia.App.Notifications = previous;
                (BrainDrainOverlay.FramesAvailable, BrainDrainOverlay.Unmanage, BrainDrainOverlay.PrepareInput, BrainDrainOverlay.CreatePump) = platform;
            }
        }
    });
    private static Window Setup(bool supported = true)
    {
        // First setup owns process-wide fonts, including later card and panic tests.
        if (Application.Current is null)
            global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp().UseSkia()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        BrainDrainOverlay.CloseAll();
        BrainDrainOverlay.LastNoticeUtc = DateTime.MinValue;
        ConditioningControlPanel.Avalonia.Platform.OsNotifications.Sink = (_, _) => { };
        var notices = new StackPanel();
        global::ConditioningControlPanel.Avalonia.App.Notifications.AttachHost(notices);
        notices.Children.Clear();
        var owner = new Window { Content = notices, Tag = notices }; owner.Show();
        CoreSession.IsEngineRunningProvider = () => true; var settings = CoreSettings.Current; settings.BrainDrainEnabled = true; settings.BrainDrainBlurStrength = 100; settings.DualMonitorEnabled = true; settings.BrainDrainKeepPicturesClear = false;
        BrainDrainOverlay.Prepare = _ => supported; BrainDrainOverlay.Capture = (_, _) => true;
        // A desktop that gives frames, as on Windows: the stub pumps some tests hand in are frames, and a Linux runner
        // (no X11 composer, no portal) otherwise reads FramesAvailable false and every Reconcile tears those hosts down
        // (BrainDrainOverlay.cs:367); Unmanage would then ask an X server the runner does not have.
        BrainDrainOverlay.FramesAvailable = () => true;
        BrainDrainOverlay.PrepareInput = _ => true;
        BrainDrainOverlay.Unmanage = (_, _) => true;
        BrainDrainOverlay.Alpha = (w, a) => w.Opacity = a;
        BrainDrainOverlay.Screens = _ => new[] {
            (new PixelRect(0, 0, 800, 600), 1.0, true),
            (new PixelRect(800, 0, 800, 600), 2.0, false) };
        var handles = new Dictionary<Window, IntPtr>();
        BrainDrainOverlay.Handle = w => { if (!handles.ContainsKey(w)) handles[w] = new(handles.Count + 1); return handles[w]; };
        BrainDrainOverlay.OwnWindows = () => new[] { owner }; owner.Topmost = true;
        BrainDrainOverlay.ReadBand = ws => ws.Reverse().Select(w => new E(BrainDrainOverlay.Handle(w), true, false)).ToArray();
        BrainDrainOverlay.Raise = _ => { }; BrainDrainOverlay.Below = (_, _) => { }; return owner;
    }
    [Fact]
    public Task LiveToggleAnd500msTickSinkEveryMonitorAndOffRaisesAgain() => Run(async owner =>
    {
        var moves = new List<(Window, Window)>(); int raises = 0;
        BrainDrainOverlay.Below = (w, a) => moves.Add((w, a));
        BrainDrainOverlay.Raise = _ => raises++;
        BrainDrainOverlay.Start(owner);
        Assert.Equal(2, BrainDrainOverlay.Active.Count);
        Assert.True(BrainDrainOverlay.Polling);
        Assert.Equal(400, BrainDrainOverlay.Active[1].Width);
        Assert.Equal(new PixelRect(800, 0, 800, 600), BrainDrainOverlay.TargetBounds(BrainDrainOverlay.Active[1]));
        Assert.Empty(moves);
        CoreSettings.Current.BrainDrainKeepPicturesClear = true; // immediate, no timer pump
        Assert.Equal(2, moves.Count);
        Assert.Same(owner, moves[0].Item2);
        Assert.Same(moves[0].Item1, moves[1].Item2);
        moves.Clear();
        var deadline = DateTime.UtcNow.AddSeconds(3);
        while (moves.Count == 0 && DateTime.UtcNow < deadline) await Task.Delay(30);
        Assert.Equal(2, moves.Count); // actual dispatcher timer reclaims a drifted band
        int before = raises;
        CoreSettings.Current.BrainDrainKeepPicturesClear = false;
        Assert.Equal(before + 2, raises);
    });
    [Fact]
    public Task StrengthZeroSettingsReplacementAndOwnerCloseFollowTheLiveRun() => Run(owner =>
    {
        var service = new SettingsService(); CoreSettings.ServiceProvider = () => service;
        service.Current.BrainDrainEnabled = true; service.Current.BrainDrainBlurStrength = 1;
        BrainDrainOverlay.Start(owner);
        Assert.Equal(26 / 255.0, BrainDrainOverlay.Active[0].Opacity);
        service.Current.BrainDrainBlurStrength = 0;
        Assert.Empty(BrainDrainOverlay.Active);
        service.RestoreFrom(new() { BrainDrainEnabled = true, BrainDrainBlurStrength = 100 });
        Assert.NotEmpty(BrainDrainOverlay.Active);
        Assert.Equal(217 / 255.0, BrainDrainOverlay.Active[0].Opacity);
        owner.Close();
        Assert.Empty(BrainDrainOverlay.Active); Assert.False(BrainDrainOverlay.Polling);
        service.Current.BrainDrainBlurStrength = 90;
        Assert.Empty(BrainDrainOverlay.Active); return Task.CompletedTask;
    });
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task StopAndRegisteredPanicCloseHostsAndRetirePendingRefreshes(bool panic) => Run(owner =>
    {
        BrainDrainOverlay.Start(owner); Assert.NotEmpty(BrainDrainOverlay.Active);
        if (panic) PanicSurfaces.All.Single(x => x.Id == "brain-drain").Stop(null);
        else global::ConditioningControlPanel.Avalonia.App.StopDesktopOverlays(false);
        Assert.Empty(BrainDrainOverlay.Active); Assert.False(BrainDrainOverlay.Polling);
        CoreSettings.Current.BrainDrainKeepPicturesClear = true;
        BrainDrainOverlay.Reconcile();
        Assert.Empty(BrainDrainOverlay.Active);
        CoreSession.IsEngineRunningProvider = () => false;
        BrainDrainOverlay.Start(owner); Assert.False(BrainDrainOverlay.Polling); return Task.CompletedTask;
    });
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task ARefusedInputShapeNeverMapsTheDrainAndRetiresEarlierScreens(bool frames) => Run(owner =>
    {
        BrainDrainOverlay.FramesAvailable = () => frames;
        BrainDrainOverlay.CreatePump = (_, _, _) => null;
        var attempts = new List<bool>();
        int opened = 0;
        BrainDrainOverlay.PrepareInput = w =>
        {
            attempts.Add(w.IsVisible);
            w.Opened += (_, _) => opened++;
            return attempts.Count == 1;
        };
        BrainDrainOverlay.Start(owner);
        Assert.Equal(new[] { false, false }, attempts);
        Assert.Equal(1, opened);
        Assert.Empty(BrainDrainOverlay.Active);
        return Task.CompletedTask;
    });

    [Fact]
    public Task RefusedCompositorLeavesNoHostAndDoesNotRetryEveryTick() => Run(owner =>
    {
        int tries = 0; bool supported = false; BrainDrainOverlay.Prepare = _ => { tries++; return supported; }; BrainDrainOverlay.Start(owner); var now = DateTime.UtcNow; BrainDrainOverlay.Reconcile(DateTime.MinValue);
        Assert.Empty(BrainDrainOverlay.Active); Assert.Equal(1, tries); now = now.AddSeconds(5); BrainDrainOverlay.Reconcile(now); Assert.Equal(2, tries); int expected = 2;
        foreach (var delay in new[] { 10, 20, 40, 60, 60 }) { BrainDrainOverlay.Reconcile(now.AddSeconds(delay - 1)); Assert.Equal(expected, tries); now = now.AddSeconds(delay); BrainDrainOverlay.Reconcile(now); Assert.Equal(++expected, tries); }
        supported = true; BrainDrainOverlay.Reconcile(now.AddSeconds(60)); Assert.Equal(expected + 2, tries); Assert.Equal(2, BrainDrainOverlay.Active.Count); CoreSettings.Current.BrainDrainEnabled = false; supported = false; CoreSettings.Current.BrainDrainEnabled = true; Assert.Equal(expected + 3, tries);
        CoreSettings.Current.BrainDrainEnabled = false; supported = true; CoreSettings.Current.BrainDrainEnabled = true; Assert.Equal(expected + 5, tries); Assert.Equal(2, BrainDrainOverlay.Active.Count); return Task.CompletedTask;
    }, supported: false);
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task CaptureAffinityFollowsCreationToggleAndReplacement(bool allow) => Run(owner =>
    {
        var service = new SettingsService(); CoreSettings.ServiceProvider = () => service; service.Current.BrainDrainEnabled = true; service.Current.BrainDrainBlurStrength = 50; service.Current.AllowOverlayCapture = allow;
        var calls = new List<(uint Flag, bool Visible)>(); bool protectedCapture = true, failVisible = false; int shownUnprotected = 0; BrainDrainOverlay.Capture = (w, flag) => { calls.Add((flag, w.IsVisible)); if (flag != 0 && !protectedCapture && !w.IsVisible) w.Opened += (_, _) => shownUnprotected++; return flag == 0 || (protectedCapture && (!failVisible || !w.IsVisible)); };
        BrainDrainOverlay.Start(owner);
        Assert.NotEmpty(calls); Assert.All(calls, x => Assert.Equal(allow ? 0u : 0x11u, x.Flag)); Assert.Contains(calls, x => !x.Visible); Assert.Contains(calls, x => x.Visible);
        calls.Clear(); service.Current.AllowOverlayCapture = !allow; Assert.NotEmpty(calls); Assert.All(calls, x => Assert.Equal(allow ? 0x11u : 0u, x.Flag));
        calls.Clear(); service.RestoreFrom(new() { BrainDrainEnabled = true, BrainDrainBlurStrength = 50, AllowOverlayCapture = allow }); Assert.NotEmpty(calls); Assert.All(calls, x => Assert.Equal(allow ? 0u : 0x11u, x.Flag));
        protectedCapture = false; service.Current.AllowOverlayCapture = false; BrainDrainOverlay.Reconcile(); Assert.Empty(BrainDrainOverlay.Active); calls.Clear(); BrainDrainOverlay.Reconcile(DateTime.UtcNow.AddMinutes(2)); Assert.NotEmpty(calls); Assert.All(calls, x => Assert.False(x.Visible)); Assert.Equal(0, shownUnprotected);
        service.Current.AllowOverlayCapture = true; Assert.NotEmpty(BrainDrainOverlay.Active); service.Current.AllowOverlayCapture = false; Assert.Empty(BrainDrainOverlay.Active);
        protectedCapture = true; failVisible = true; int prepares = 0; BrainDrainOverlay.Prepare = _ => { prepares++; return true; }; calls.Clear(); BrainDrainOverlay.Reconcile(DateTime.UtcNow.AddMinutes(4)); Assert.Empty(BrainDrainOverlay.Active); Assert.Contains(calls, x => x.Flag != 0 && x.Visible); Assert.Equal(0, prepares);
        // X11 and Wayland have no exclusion call: as WPF on a Windows without SetWindowDisplayAffinity, the drain shows
        // either way and is visible in captures (BrainDrainOverlay.DefaultCapture).
        if (!OperatingSystem.IsWindows()) { BrainDrainOverlay.Capture = BrainDrainOverlay.DefaultCapture; service.Current.AllowOverlayCapture = true; Assert.NotEmpty(BrainDrainOverlay.Active); service.Current.AllowOverlayCapture = false; BrainDrainOverlay.Reconcile(DateTime.UtcNow.AddMinutes(6)); Assert.NotEmpty(BrainDrainOverlay.Active); } return Task.CompletedTask;
    });
    // WPF BrainDrainFeatureControl.xaml.cs:346-355 and OverlayService.cs:3749-3758.
    [Fact]
    public Task CaptureControlUpdatesRunningHostsAndSaves() => Run(owner =>
    {
        var service = new SettingsService(); CoreSettings.ServiceProvider = () => service;
        service.Current.BrainDrainEnabled = true; service.Current.BrainDrainBlurStrength = 50;
        service.Current.AllowOverlayCapture = true;
        var card = new BrainDrainFeatureControl(); owner.Content = card;
        var check = card.FindControl<CheckBox>("ChkAllowCapture")!;
        Assert.True(check.IsChecked); Assert.False(service.HasPendingSave);
        var calls = new List<uint>(); BrainDrainOverlay.Capture = (_, flag) => { calls.Add(flag); return true; };
        BrainDrainOverlay.Start(owner); calls.Clear();
        check.IsChecked = false;
        Assert.False(service.Current.AllowOverlayCapture); Assert.True(service.HasPendingSave);
        Assert.NotEmpty(calls); Assert.All(calls, flag => Assert.Equal(0x11u, flag));
        calls.Clear(); check.IsChecked = true;
        Assert.True(service.Current.AllowOverlayCapture);
        Assert.NotEmpty(calls); Assert.All(calls, flag => Assert.Equal(0u, flag));
        return Task.CompletedTask;
    });
    // WPF BrainDrainFeatureControl.xaml.cs:106,207-217: load and external edits repaint the card.
    [Fact]
    public Task CaptureControlTracksExternalEditsAndSettingsReplacement() => Run(owner =>
    {
        var service = new SettingsService(); CoreSettings.ServiceProvider = () => service;
        service.Current.AllowOverlayCapture = true;
        var card = new BrainDrainFeatureControl(); owner.Content = card;
        var check = card.FindControl<CheckBox>("ChkAllowCapture")!;
        Assert.True(check.IsChecked); Assert.False(service.HasPendingSave);
        service.Current.AllowOverlayCapture = false;
        global::Avalonia.Threading.Dispatcher.UIThread.RunJobs(); Assert.False(check.IsChecked);
        var old = service.Current;
        service.RestoreFrom(new() { AllowOverlayCapture = true });
        global::Avalonia.Threading.Dispatcher.UIThread.RunJobs(); Assert.True(check.IsChecked);
        old.AllowOverlayCapture = false;
        global::Avalonia.Threading.Dispatcher.UIThread.RunJobs(); Assert.True(check.IsChecked);
        owner.Content = null;
        service.Current.AllowOverlayCapture = false;
        global::Avalonia.Threading.Dispatcher.UIThread.RunJobs(); Assert.True(check.IsChecked);
        return Task.CompletedTask;
    });
    // WPF capture affinity is Windows-only: Compositor/OverlayCaptureAffinity.cs:48-55.
    [Fact]
    public Task CaptureControlIsHiddenWhereExclusionIsUnavailable() => Run(owner =>
    {
        var card = new BrainDrainFeatureControl(); owner.Content = card;
        Assert.Equal(OperatingSystem.IsWindows(), card.FindControl<Grid>("CaptureRow")!.IsVisible);
        return Task.CompletedTask;
    });
    // WPF BrainDrainLayer.cs:113-116: the tier caps both refresh requests.
    [Theory]
    [InlineData(false, false, 30)]
    [InlineData(true, false, 30)]
    [InlineData(false, true, 15)]
    [InlineData(true, true, 15)]
    public Task CaptureIntervalUsesRefreshRequestAndTier(bool high, bool performance, int fps) => Run(owner =>
    {
        var settings = CoreSettings.Current;
        var original = (settings.BrainDrainHighRefresh, settings.PerformanceMode, settings.AutoPerformanceMode);
        var factory = BrainDrainOverlay.CreatePump;
        try
        {
            settings.BrainDrainHighRefresh = high;
            settings.PerformanceMode = performance;
            settings.AutoPerformanceMode = false;
            var intervals = new List<TimeSpan>();
            BrainDrainOverlay.CreatePump = (_, interval, _) => {
                intervals.Add(interval);
                return new BrainDrainCapturePump(() => null, interval);
            };
            BrainDrainOverlay.Start(owner);
            Assert.Equal(2, intervals.Count);
            Assert.All(intervals, interval => Assert.Equal(TimeSpan.FromSeconds(1.0 / fps), interval));
        }
        finally
        {
            BrainDrainOverlay.CloseAll();
            (settings.BrainDrainHighRefresh, settings.PerformanceMode, settings.AutoPerformanceMode) = original;
            BrainDrainOverlay.CreatePump = factory;
        }
        return Task.CompletedTask;
    });

    [Fact]
    public Task AutomaticBalancedTierCapsCaptureAt20Fps() => Run(owner =>
    {
        var settings = CoreSettings.Current;
        var original = (settings.BrainDrainHighRefresh, settings.PerformanceMode, settings.AutoPerformanceMode);
        var factory = BrainDrainOverlay.CreatePump;
        var flashes = FlashOverlay.Active;
        int start = flashes.Count;
        try
        {
            settings.BrainDrainHighRefresh = true;
            settings.PerformanceMode = false;
            settings.AutoPerformanceMode = true;
            for (int i = 0; i < 8; i++) flashes.Add((null!, default));
            var intervals = new List<TimeSpan>();
            BrainDrainOverlay.CreatePump = (_, interval, _) => {
                intervals.Add(interval); return new BrainDrainCapturePump(() => null, interval);
            };
            BrainDrainOverlay.Start(owner);
            Assert.Equal(2, intervals.Count);
            Assert.All(intervals, interval => Assert.Equal(TimeSpan.FromSeconds(1.0 / 20), interval));
        }
        finally
        {
            BrainDrainOverlay.CloseAll();
            flashes.RemoveRange(start, flashes.Count - start);
            (settings.BrainDrainHighRefresh, settings.PerformanceMode, settings.AutoPerformanceMode) = original;
            BrainDrainOverlay.CreatePump = factory;
        }
        return Task.CompletedTask;
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CaptureRateCasesRestoreSettingsAndFactory(bool balanced)
    {
        var settings = CoreSettings.Current;
        var original = (settings.BrainDrainHighRefresh, settings.PerformanceMode, settings.AutoPerformanceMode);
        var originalFactory = BrainDrainOverlay.CreatePump;
        Func<PixelRect, TimeSpan, BrainDrainOverlay.PumpLook, BrainDrainCapturePump?> sentinel = (_, _, _) => null;
        try
        {
            AvaloniaTestDispatcher.Run(() => {
                settings.BrainDrainHighRefresh = false;
                settings.PerformanceMode = true;
                settings.AutoPerformanceMode = !balanced;
                BrainDrainOverlay.CreatePump = sentinel;
            });
            if (balanced) await AutomaticBalancedTierCapsCaptureAt20Fps();
            else await CaptureIntervalUsesRefreshRequestAndTier(true, false, 30);
            AvaloniaTestDispatcher.Run(() => {
                Assert.False(settings.BrainDrainHighRefresh);
                Assert.True(settings.PerformanceMode);
                Assert.Equal(!balanced, settings.AutoPerformanceMode);
                Assert.Same(sentinel, BrainDrainOverlay.CreatePump);
            });
        }
        finally
        {
            AvaloniaTestDispatcher.Run(() => {
                (settings.BrainDrainHighRefresh, settings.PerformanceMode, settings.AutoPerformanceMode) = original;
                BrainDrainOverlay.CreatePump = originalFactory;
            });
        }
    }

    [Fact]
    public Task CapturedPixelsArePresentedWithLiveBlur() => Run(async owner =>
    {
        BrainDrainOverlay.Screens = _ => new[] { (new PixelRect(0, 0, 8, 8), 1.0, true) };
        BrainDrainCapturePump? pump = null;
        BrainDrainOverlay.CreatePump = (_, _, _) => pump = new BrainDrainCapturePump(
            () => new BrainDrainCapturePump.Frame(2, 2, new byte[] { 7, 12, 200, 255, 7, 12, 200, 255, 7, 12, 200, 255, 7, 12, 200, 255 }), TimeSpan.FromSeconds(1));
        BrainDrainOverlay.Start(owner);
        // The host draws through an UndertowCanvas (WPF BrainDrainLayer.Render: plain blur, or the Super Undertow lens).
        var canvas = Assert.IsType<UndertowCanvas>(Assert.Single(BrainDrainOverlay.Active).Content);
        for (int i = 0; i < 100 && canvas.FirstFrameByte() == null; i++) await Task.Delay(20);
        Assert.Equal((byte)7, canvas.FirstFrameByte());
        Assert.Null(canvas.Effect);
        Assert.Equal(14.0 / 12, pump!.Sigma, 5);
        CoreSettings.Current.BrainDrainBlurStrength = 50;
        Assert.Equal(7.0 / 12, pump.Sigma, 5);
    });

    [Fact]
    public Task EachCapturedFrameInvalidatesAfterCopyAndReturnsItsBuffer() => Run(async owner =>
    {
        var pending = new ConcurrentQueue<BrainDrainCapturePump.Frame>();
        var pool = new BrainDrainCapturePumpTests.TrackingPool();
        var painted = new List<byte>();
        BrainDrainOverlay.Screens = _ => new[] { (new PixelRect(0, 0, 8, 8), 1.0, true) };
        BrainDrainOverlay.CreatePump = (_, _, _) => new BrainDrainCapturePump(() => pending.TryDequeue(out var f) ? f : null, TimeSpan.FromMilliseconds(10));
        var oldInvalidate = BrainDrainOverlay.InvalidateFrame;
        BrainDrainOverlay.InvalidateFrame = canvas => {
            painted.Add(Assert.IsType<UndertowCanvas>(canvas).FirstFrameByte()!.Value); canvas.InvalidateVisual();
        };
        try
        {
            // Strength 4 puts sigma under WPF's 0.05 floor (no blur), so the bytes arrive as queued: a blurred 2x2 frame
            // would thin at every edge, as WPF's Decal blur does.
            CoreSettings.Current.BrainDrainBlurStrength = 4;
            BrainDrainOverlay.Start(owner);
            // The host draws through an UndertowCanvas now; each frame is a fresh copy, so the pump's buffer returns.
            var canvas = Assert.IsType<UndertowCanvas>(Assert.Single(BrainDrainOverlay.Active).Content);
            void Queue(byte color) { var pixels = pool.Rent(16); Array.Fill(pixels, color); pending.Enqueue(new(2, 2, pixels, pool)); }
            Queue(7);
            for (int i = 0; i < 100 && pool.Returns < 1; i++) await Task.Delay(20);
            Assert.Equal(new byte[] { 7 }, painted); Assert.Equal(1, pool.Returns);
            Queue(42);
            for (int i = 0; i < 100 && pool.Returns < 2; i++) await Task.Delay(20);
            Assert.Equal((byte)42, canvas.FirstFrameByte()); Assert.Equal(new byte[] { 7, 42 }, painted); Assert.Equal(2, pool.Returns);
        }
        finally { BrainDrainOverlay.InvalidateFrame = oldInvalidate; }
    });

    [Fact]
    public Task CapturedBlurUsesEachMonitorScaleAndTracksDpiChanges() => Run(owner =>
    {
        var screens = new[] {
            (new PixelRect(0, 0, 800, 600), 1.0, true),
            (new PixelRect(800, 0, 800, 600), 1.5, false),
            (new PixelRect(1600, 0, 800, 600), 2.0, false),
            (new PixelRect(2400, 0, 800, 600), 0.0, false) };
        BrainDrainOverlay.Screens = _ => screens;
        var pumps = new List<BrainDrainCapturePump>();
        BrainDrainOverlay.CreatePump = (_, _, _) => { var pump = new BrainDrainCapturePump(() => null, TimeSpan.FromSeconds(1)); pumps.Add(pump); return pump; };
        BrainDrainOverlay.Start(owner);
        Assert.Equal(4, BrainDrainOverlay.Active.Count);
        double Radius(int index) => pumps[pumps.Count - screens.Length + index].Sigma * 12 / (screens[index].Item2 > 0 ? screens[index].Item2 : 1);
        Assert.Equal(14, Radius(0), 5);
        Assert.Equal(14 / 1.5, Radius(1), 5);
        Assert.Equal(7, Radius(2), 5);
        Assert.Equal(14, Radius(3), 5); // Invalid scaling uses the same 1x fallback as host sizing.
        CoreSettings.Current.BrainDrainBlurStrength = 50;
        Assert.Equal(7 / 1.5, Radius(1), 5);
        var old = BrainDrainOverlay.Active[1];
        screens[1] = (screens[1].Item1, 1.25, false);
        BrainDrainOverlay.Reconcile();
        Assert.False(old.IsVisible);
        Assert.NotSame(old, BrainDrainOverlay.Active[1]);
        Assert.Equal(7 / 1.25, Radius(1), 5);
        return Task.CompletedTask;
    });

    [Theory]
    [InlineData("stop")]
    [InlineData("panic")]
    [InlineData("owner")]
    [InlineData("monitor")]
    public Task BlockedCaptureDoesNotHoldLifecycleOrPublishAfterwards(string action) => Run(async owner =>
    {
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        using var finished = new ManualResetEventSlim();
        var pumps = new List<BrainDrainCapturePump>();
        var bounds = new PixelRect(0, 0, 8, 8);
        BrainDrainOverlay.Screens = _ => new[] { (bounds, 1.0, true) };
        BrainDrainOverlay.CreatePump = (_, _, _) => {
            if (pumps.Count > 0)
            {
                var replacement = new BrainDrainCapturePump(() => null, TimeSpan.FromMilliseconds(33));
                pumps.Add(replacement); return replacement;
            }
            var pump = new BrainDrainCapturePump(() => {
                entered.Set(); release.Wait(); finished.Set();
                return new BrainDrainCapturePump.Frame(2, 2, new byte[16]);
            }, TimeSpan.FromMilliseconds(33));
            pumps.Add(pump); return pump;
        };
        try
        {
            BrainDrainOverlay.Start(owner);
            Assert.True(entered.Wait(TimeSpan.FromSeconds(5)));
            var oldHost = Assert.Single(BrainDrainOverlay.Active);
            var oldImage = Assert.IsType<UndertowCanvas>(oldHost.Content);
            bool dispatched = false;
            global::Avalonia.Threading.Dispatcher.UIThread.Post(() => dispatched = true);
            for (int i = 0; i < 100 && !dispatched; i++) await Task.Delay(10);
            Assert.True(dispatched);
            var elapsed = Stopwatch.StartNew();
            switch (action)
            {
                case "stop": global::ConditioningControlPanel.Avalonia.App.StopDesktopOverlays(false); break;
                case "panic": PanicSurfaces.All.Single(x => x.Id == "brain-drain").Stop(null); break;
                case "owner": owner.Close(); break;
                default: bounds = new PixelRect(0, 0, 12, 12); BrainDrainOverlay.Reconcile(); break;
            }
            Assert.True(elapsed.Elapsed < TimeSpan.FromSeconds(1));
            Assert.False(oldHost.IsVisible);
            Assert.Null(oldImage.FirstFrameByte());
            release.Set();
            Assert.True(finished.Wait(TimeSpan.FromSeconds(5)));
            await Task.Delay(250);
            Assert.Null(pumps[0].Take());
            Assert.Null(oldImage.FirstFrameByte());
            if (action == "monitor") Assert.NotSame(oldHost, Assert.Single(BrainDrainOverlay.Active));
            else Assert.Empty(BrainDrainOverlay.Active);
        }
        finally { BrainDrainOverlay.CloseAll(); release.Set(); }
    });

    [Fact]
    public Task SameOriginResolutionAndDpiChangesRecreateFullMonitorHosts() => Run(owner =>
    {
        var bounds = new PixelRect(0, 0, 800, 600); double scale = 1;
        BrainDrainOverlay.Screens = _ => new[] { (bounds, scale, true) };
        BrainDrainOverlay.Start(owner);
        foreach (var next in new[] { (new PixelRect(0, 0, 1000, 800), 1.0), (new PixelRect(0, 0, 1000, 800), 2.0), (new PixelRect(0, 0, 2000, 1600), 4.0) })
        {
            var old = Assert.Single(BrainDrainOverlay.Active); (bounds, scale) = next; BrainDrainOverlay.Reconcile();
            var host = Assert.Single(BrainDrainOverlay.Active); Assert.NotSame(old, host); Assert.False(old.IsVisible);
            Assert.Equal(bounds.Position, host.Position); Assert.Equal(bounds.Width / scale, host.Width); Assert.Equal(bounds.Height / scale, host.Height);
        } return Task.CompletedTask;
    });
    [Fact]
    public Task ZeroFramesAndRefusedPreparationShareNoticeCooldown() => Run(async owner =>
    {
        var notices = ((StackPanel)owner.Tag!).Children;
        BrainDrainOverlay.Screens = _ => new[] { (new PixelRect(0, 0, 8, 8), 1.0, true) };
        BrainDrainOverlay.CreatePump = (_, _, _) => new BrainDrainCapturePump(() => null, TimeSpan.FromMilliseconds(20));
        BrainDrainOverlay.Start(owner);
        for (int i = 0; i < 250 && notices.Count == 0; i++) await Task.Delay(20);
        Assert.Single(notices);
        BrainDrainOverlay.CloseAll();
        BrainDrainOverlay.Prepare = _ => false;
        BrainDrainOverlay.Start(owner);
        BrainDrainOverlay.Reconcile();
        Assert.Single(notices);
        Assert.Empty(BrainDrainOverlay.Active);
    });

    [Fact]
    public Task RefusedPreparationRaisesNotice() => Run(owner =>
    {
        var notices = ((StackPanel)owner.Tag!).Children;
        BrainDrainOverlay.Prepare = _ => false;
        BrainDrainOverlay.Start(owner); BrainDrainOverlay.Reconcile();
        Assert.Single(notices);
        return Task.CompletedTask;
    });

    // A Linux desktop without KWin blur: the preflight skips the hosts, but says so once (rate-limited toast).
    [Fact]
    public Task NoDesktopBlurRaisesTheCaptureFailedNotice() => Run(owner =>
    {
        var notices = ((StackPanel)owner.Tag!).Children;
        var (prepare, canBlur) = (BrainDrainOverlay.Prepare, BrainDrainOverlay.CanUseDesktopBlur);
        try
        {
            BrainDrainOverlay.Prepare = (Func<Window, bool>)typeof(BrainDrainOverlay)
                .GetField("DefaultPrepare", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!.GetValue(null)!;
            BrainDrainOverlay.CanUseDesktopBlur = () => false;
            BrainDrainOverlay.Start(owner); BrainDrainOverlay.Reconcile();
            Assert.Empty(BrainDrainOverlay.Active);
            var toast = Assert.IsType<Border>(Assert.Single(notices));
            Assert.Equal(Loc.Get("brain_drain_capture_failed"), Assert.IsType<TextBlock>(Assert.IsType<Grid>(toast.Child).Children[0]).Text);
        }
        finally { (BrainDrainOverlay.Prepare, BrainDrainOverlay.CanUseDesktopBlur) = (prepare, canBlur); }
        return Task.CompletedTask;
    });

    [Fact]
    public Task FirstFrameDisarmsFailureNotice() => Run(async owner =>
    {
        var notices = ((StackPanel)owner.Tag!).Children;
        BrainDrainOverlay.Screens = _ => new[] { (new PixelRect(0, 0, 8, 8), 1.0, true) };
        BrainDrainOverlay.CreatePump = (_, _, _) => new BrainDrainCapturePump(
            () => new BrainDrainCapturePump.Frame(2, 2, new byte[16]), TimeSpan.FromMilliseconds(20));
        BrainDrainOverlay.Start(owner);
        await Task.Delay(3500);
        Assert.Empty(notices);
    });

    [Fact]
    public Task NoScreensShowsOneTwelveSecondWarningAndRecovers() => Run(owner =>
    {
        var notices = ((StackPanel)owner.Tag!).Children;
        BrainDrainOverlay.Screens = _ => Array.Empty<(PixelRect, double, bool)>();
        BrainDrainOverlay.Start(owner);
        BrainDrainOverlay.Reconcile();
        var toast = Assert.IsType<Border>(Assert.Single(notices));
        Assert.Empty(BrainDrainOverlay.Active);
        Assert.Equal(Loc.Get("brain_drain_capture_failed"), Assert.IsType<TextBlock>(Assert.IsType<Grid>(toast.Child).Children[0]).Text);
        Assert.Equal(Color.Parse("#FFB347"), Assert.IsType<SolidColorBrush>(toast.BorderBrush).Color);
        Assert.Equal(TimeSpan.FromSeconds(12), Assert.IsType<DispatcherTimer>(toast.Tag).Interval);
        BrainDrainOverlay.Screens = _ => new[] { (new PixelRect(0, 0, 8, 8), 1.0, true) };
        BrainDrainOverlay.Reconcile();
        Assert.Single(BrainDrainOverlay.Active);
        Assert.Single(notices);
        return Task.CompletedTask;
    });

    [Fact]
    public async Task FixtureRestoresNotificationHostAndQueuedStateEvenOnFailure()
    {
        var original = global::ConditioningControlPanel.Avalonia.App.Notifications;
        var previous = new ConditioningControlPanel.Avalonia.Helpers.NotificationService();
        var host = new StackPanel();
        try
        {
            await AvaloniaTestDispatcher.RunAsync(() => {
                global::ConditioningControlPanel.Avalonia.App.Notifications = previous;
                previous.Show("queued"); return Task.CompletedTask;
            });
            await Run(owner => { BrainDrainOverlay.Prepare = _ => false; BrainDrainOverlay.Start(owner); return Task.CompletedTask; });
            await AvaloniaTestDispatcher.RunAsync(() => {
                Assert.Same(previous, global::ConditioningControlPanel.Avalonia.App.Notifications);
                previous.AttachHost(host);
                Assert.Single(host.Children);
                return Task.CompletedTask;
            });
            await Assert.ThrowsAsync<InvalidOperationException>(() => Run(_ => throw new InvalidOperationException()));
            await AvaloniaTestDispatcher.RunAsync(() => {
                Assert.Same(previous, global::ConditioningControlPanel.Avalonia.App.Notifications);
                previous.Show("after"); Assert.Equal(2, host.Children.Count);
                return Task.CompletedTask;
            });
        }
        finally { global::ConditioningControlPanel.Avalonia.App.Notifications = original; }
    }

    [Fact]
    public Task OverlaySweepPinsThenSinksBlurBelowPictures() => Run(owner =>
    {
        BrainDrainOverlay.Start(owner);
        var blur = BrainDrainOverlay.Active.ToArray();
        var video = new Window(); var tint = new Window();
        var band = new List<Window> { video, tint, owner }; band.AddRange(blur);
        BrainDrainOverlay.OwnWindows = () => band;
        BrainDrainOverlay.ReadBand = _ => band.Select(w => new E(BrainDrainOverlay.Handle(w), true, false)).ToArray();
        void Below(Window w, Window anchor) { band.Remove(w); band.Insert(band.IndexOf(anchor) + 1, w); }
        BrainDrainOverlay.Below = Below;
        CoreSettings.Current.BrainDrainKeepPicturesClear = true;
        bool hadAnchor = false;
        OverlayZOrder.Reconcile(new[] { tint }.Concat(blur), new[] { video }, Array.Empty<Window>(),
            false, false, _ => 0, _ => true, Below, _ => { }, BrainDrainOverlay.SinkKeepClear, ref hadAnchor);
        Assert.True(band.IndexOf(video) < band.IndexOf(tint));
        Assert.All(blur, w => Assert.True(band.IndexOf(tint) < band.IndexOf(w)));
        Assert.All(blur, w => Assert.True(band.IndexOf(owner) < band.IndexOf(w)));
        return Task.CompletedTask;
    });
    /// <summary>WPF OverlayService.PulseOverlays (:675-688): the gaze reward's overlay pulse also doubles an active
    /// Brain Drain (strength x2, capped 200) for a second at full draw alpha, then the live setting comes back; under
    /// Gentle Visuals it eases along the envelope instead of slamming. The pulse never writes the setting.</summary>
    [Theory]
    [InlineData(40, false)]
    [InlineData(100, false)]
    [InlineData(40, true)]
    public Task OverlayPulseDoublesAnActiveBrainDrainForOneSecond(int strength, bool gentle) => Run(async owner =>
    {
        var provider = CoreSettings.ServiceProvider;
        var service = new SettingsService(); CoreSettings.ServiceProvider = () => service;   // GentleVisuals.On reads the service
        var s = service.Current;
        s.BrainDrainEnabled = true; s.DualMonitorEnabled = true; s.BrainDrainKeepPicturesClear = false;
        var old = (s.PinkFilterEnabled, s.SpiralEnabled, s.GentleVisuals, s.GentleFadeSeconds, OverlayPulse.Clock);
        var clock = new PulseClock();
        try
        {
            (s.PinkFilterEnabled, s.SpiralEnabled, s.GentleVisuals, s.GentleFadeSeconds) = (false, false, gentle, 0.3);
            s.BrainDrainBlurStrength = strength;
            OverlayPulse.Clock = clock;
            BrainDrainOverlay.Start(owner);
            var host = BrainDrainOverlay.Active[0];
            if (gentle)
            {
                // WPF BrainDrainLayer.GentleFades: a fresh drain rises from nothing over the fade.
                Assert.Equal(0, host.Opacity, 3);
                var deadline = DateTime.UtcNow.AddSeconds(3);
                while (BrainDrainOverlay.FadeAlpha < 1 && DateTime.UtcNow < deadline) { Dispatcher.UIThread.RunJobs(); await Task.Delay(15); }
            }
            Assert.Equal(BrainDrainOverlay.AlphaFor(strength), host.Opacity);

            OverlayPulse.PulseOverlays();
            Assert.True(OverlayPulse.IsPulsing);
            if (!gentle)
            {
                Assert.Equal(Math.Min(strength * 2, 200), BrainDrainOverlay.PulseIntensity);
                Assert.Equal(1.0, host.Opacity);
            }
            else
            {
                Assert.Equal(strength, BrainDrainOverlay.PulseIntensity);   // eases up from the steady value
                clock.Now += TimeSpan.FromMilliseconds(500);
                OverlayPulse.Tick();
                Assert.InRange(BrainDrainOverlay.PulseIntensity!.Value, strength + 1, strength * 2);
                Assert.True(host.Opacity < 1.0, "gentle never slams to full");
            }
            Assert.Equal(strength, s.BrainDrainBlurStrength);

            clock.Now += TimeSpan.FromSeconds(3);
            OverlayPulse.Tick();
            Assert.False(OverlayPulse.IsPulsing);
            Assert.Null(BrainDrainOverlay.PulseIntensity);
            Assert.Equal(BrainDrainOverlay.AlphaFor(strength), host.Opacity);
        }
        finally
        {
            OverlayPulse.Cancel();
            (s.PinkFilterEnabled, s.SpiralEnabled, s.GentleVisuals, s.GentleFadeSeconds, OverlayPulse.Clock) = old;
            BrainDrainOverlay.CloseAll();
            CoreSettings.ServiceProvider = provider;
        }
    });

    /// <summary>WPF OverlayService.cs:675-688, 708-727, 747-748 (lane y3): the pulse doubles the LIVE strength
    /// (_currentBrainDrainIntensity, which a Deeper band's ramp writes at :1345-1346), capped at 200, never only the
    /// saved setting; the slam is overwritten by the band's next ramp tick and the ramp is what stays after the second.
    /// The gentle envelope eases from the ramp's value too.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task OverlayPulseDoublesTheDeeperBandsRampNotTheSetting(bool gentle) => Run(owner =>
    {
        var provider = CoreSettings.ServiceProvider;
        var service = new SettingsService(); CoreSettings.ServiceProvider = () => service;
        var s = service.Current;
        s.BrainDrainEnabled = true; s.DualMonitorEnabled = true; s.BrainDrainKeepPicturesClear = false;
        var old = (s.PinkFilterEnabled, s.SpiralEnabled, s.GentleVisuals, s.GentleFadeSeconds, OverlayPulse.Clock);
        var clock = new PulseClock();
        try
        {
            (s.PinkFilterEnabled, s.SpiralEnabled, s.GentleVisuals, s.GentleFadeSeconds) = (false, false, gentle, 0.3);
            s.BrainDrainBlurStrength = 40;
            OverlayPulse.Clock = clock;
            BrainDrainOverlay.Start(owner);
            Assert.True(BrainDrainOverlay.HoldSustained(owner, 70, false));
            Assert.True(BrainDrainOverlay.RampSustained(70));
            Assert.Equal(70, BrainDrainOverlay.LiveIntensity);

            OverlayPulse.PulseOverlays();
            if (!gentle)
            {
                Assert.Equal(140, BrainDrainOverlay.PulseIntensity);
                // The band's next ramp tick replaces the slam, and the slam does not come back.
                Assert.True(BrainDrainOverlay.RampSustained(80));
                Assert.Null(BrainDrainOverlay.PulseIntensity);
                clock.Now += TimeSpan.FromMilliseconds(500);
                OverlayPulse.Tick();
                Assert.Null(BrainDrainOverlay.PulseIntensity);
                Assert.Equal(80, BrainDrainOverlay.LiveIntensity);
            }
            else
            {
                Assert.Equal(70, BrainDrainOverlay.PulseIntensity);   // eases up from the ramp's value
                clock.Now += TimeSpan.FromMilliseconds(500);
                OverlayPulse.Tick();
                Assert.InRange(BrainDrainOverlay.PulseIntensity!.Value, 71, 140);
            }
            clock.Now += TimeSpan.FromSeconds(3);
            OverlayPulse.Tick();
            Assert.False(OverlayPulse.IsPulsing);
            Assert.Null(BrainDrainOverlay.PulseIntensity);
            Assert.Equal(gentle ? 70 : 80, BrainDrainOverlay.LiveIntensity);   // back to the ramp, never the setting
            Assert.Equal(40, s.BrainDrainBlurStrength);

            // Capped at 200.
            Assert.True(BrainDrainOverlay.RampSustained(150));
            OverlayPulse.PulseOverlays();
            if (!gentle) Assert.Equal(200, BrainDrainOverlay.PulseIntensity);
        }
        finally
        {
            OverlayPulse.Cancel();
            BrainDrainOverlay.ReleaseSustained();
            (s.PinkFilterEnabled, s.SpiralEnabled, s.GentleVisuals, s.GentleFadeSeconds, OverlayPulse.Clock) = old;
            BrainDrainOverlay.CloseAll();
            CoreSettings.ServiceProvider = provider;
        }
        return Task.CompletedTask;
    });

    private sealed class PulseClock : TimeProvider
    {
        public DateTimeOffset Now = new(2026, 12, 9, 12, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }
}
