using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Chaos;
using ConditioningControlPanel.Services.Super;
using ConditioningControlPanel.Services.UI;
using Xunit;
using Deeper = ConditioningControlPanel.Models.Deeper;

namespace CCP.Avalonia.Tests;

/// <summary>
/// Brain Drain's "Melting" switch and the lent drains on this head, against WPF 7.4.5:
/// the switch picks the pump's melt flag and a live flip bounces the drain (OverlayService.cs:3842-3855);
/// the tier picks the downscale (PerformanceProfile.cs:122-126); timed holds (bubble pop, keyword trigger,
/// Deeper timed effect) and a Deeper band run the real drain with or without the player's feature
/// (ShowOverlayTimed :1009-1010,1101-1106,1178-1188, ShowOverlaySustained :1213-1251, HideOverlaySustained :1291-1296,
/// SetSustainedOverlayOpacity :1340-1346); Gentle Visuals fades it (BrainDrainLayer.GentleFades) and panic ends it at once.
/// </summary>
public sealed class BrainDrainMeltWiringTests
{
    private sealed record State(bool Enabled, int Strength, bool Melt, bool Dual, int Global, bool Perf, bool AutoPerf, bool Gentle, bool High,
        Func<bool> Engine, Func<bool> Blur, Func<bool> UserUp, Func<MotionLevel> Motion, Func<Window?> HostProvider);

    private static Task Run(Func<Window, List<BrainDrainCapturePump>, Task> test, bool useSource = false) => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        if (Application.Current is null)
            global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp().UseSkia()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        var notifications = global::ConditioningControlPanel.Avalonia.App.Notifications;
        global::ConditioningControlPanel.Avalonia.App.Notifications = new();
        var provider = CoreSettings.ServiceProvider;
        var service = new SettingsService();
        CoreSettings.ServiceProvider = () => service;   // GentleVisuals.On reads the service
        var s = service.Current;
        var saved = new State(s.BrainDrainEnabled, s.BrainDrainBlurStrength, s.BrainDrainMeltEnabled, s.DualMonitorEnabled, s.GlobalTargetMonitor,
            s.PerformanceMode, s.AutoPerformanceMode, s.GentleVisuals, s.BrainDrainHighRefresh, CoreSession.IsEngineRunningProvider,
            BubblePayloadHost.DrainBlur, BubblePayloadHost.UserDrainUp, BubblePayloadHost.MotionLevelNow, BubblePayloadHost.HostProvider);
        var hooks = (BrainDrainOverlay.Prepare, BrainDrainOverlay.Capture, BrainDrainOverlay.Alpha, BrainDrainOverlay.Screens,
            BrainDrainOverlay.CreatePump, BrainDrainOverlay.OwnWindows, BrainDrainOverlay.Raise, BrainDrainOverlay.Below, BrainDrainOverlay.Handle,
            BrainDrainOverlay.ReadBand, BrainDrainOverlay.InvalidateFrame);
        var platform = (BrainDrainOverlay.FramesAvailable, BrainDrainOverlay.Unmanage, BrainDrainOverlay.PrepareInput);
        var owner = new Window();
        var pumps = new List<BrainDrainCapturePump>();
        try
        {
            BrainDrainOverlay.CloseAll();
            BrainDrainOverlay.LastNoticeUtc = DateTime.MinValue;
            owner.Show();
            CoreSession.IsEngineRunningProvider = () => true;
            (s.BrainDrainEnabled, s.BrainDrainBlurStrength, s.BrainDrainMeltEnabled, s.DualMonitorEnabled, s.GlobalTargetMonitor) = (true, 100, true, true, MonitorTarget.FollowGlobal);
            (s.PerformanceMode, s.AutoPerformanceMode, s.GentleVisuals, s.GentleFadeSeconds, s.BrainDrainHighRefresh, s.BrainDrainKeepPicturesClear) = (false, false, false, 0.3, false, false);
            BrainDrainOverlay.Prepare = _ => true; BrainDrainOverlay.Capture = (_, _) => true;
            BrainDrainOverlay.Alpha = (w, a) => w.Opacity = a;
            BrainDrainOverlay.Screens = _ => new[] { (new PixelRect(0, 0, 800, 600), 1.0, true), (new PixelRect(800, 0, 800, 600), 1.0, false) };
            if (!useSource)
                BrainDrainOverlay.CreatePump = (b, interval, look) => { var p = new BrainDrainCapturePump(() => null, interval, look.Downscale, look.Melt); pumps.Add(p); return p; };
            BrainDrainOverlay.OwnWindows = () => new[] { owner };
            BrainDrainOverlay.Raise = _ => { }; BrainDrainOverlay.Below = (_, _) => { };
            BrainDrainOverlay.InvalidateFrame = _ => { };
            // The stub pumps are a desktop that gives frames (Windows, or Linux with a frame source). Unstubbed, a Linux
            // runner (no X11 composer, no portal) reads FramesAvailable false and every Reconcile tore the hosts down as
            // after a cancelled share dialog (BrainDrainOverlay.cs:367), so each run bounced on the Linux shard only.
            if (!useSource) BrainDrainOverlay.FramesAvailable = () => true;
            BrainDrainOverlay.PrepareInput = _ => true;
            BrainDrainOverlay.Unmanage = (_, _) => true;   // no X server to take override-redirect on a runner
            BubblePayloadHost.HostProvider = () => owner;
            await test(owner, pumps);
        }
        finally
        {
            BrainDrainOverlay.CloseAll();
            BubblePayloadHost.Stop();
            CoreSettings.ServiceProvider = provider;
            service.SealForReset();
            CoreSession.IsEngineRunningProvider = saved.Engine;
            (BubblePayloadHost.DrainBlur, BubblePayloadHost.UserDrainUp, BubblePayloadHost.MotionLevelNow, BubblePayloadHost.HostProvider) = (saved.Blur, saved.UserUp, saved.Motion, saved.HostProvider);
            (BrainDrainOverlay.Prepare, BrainDrainOverlay.Capture, BrainDrainOverlay.Alpha, BrainDrainOverlay.Screens,
                BrainDrainOverlay.CreatePump, BrainDrainOverlay.OwnWindows, BrainDrainOverlay.Raise, BrainDrainOverlay.Below, BrainDrainOverlay.Handle,
                BrainDrainOverlay.ReadBand, BrainDrainOverlay.InvalidateFrame) = hooks;
            (BrainDrainOverlay.FramesAvailable, BrainDrainOverlay.Unmanage, BrainDrainOverlay.PrepareInput) = platform;
            foreach (var p in pumps) p.Shutdown();
            owner.Close();
            global::ConditioningControlPanel.Avalonia.App.Notifications = notifications;
            Dispatcher.UIThread.RunJobs();
        }
    });

    private static async Task Until(Func<bool> done, int ms = 3000)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(ms);
        while (!done() && DateTime.UtcNow < deadline) { Dispatcher.UIThread.RunJobs(); await Task.Delay(15); }
        Dispatcher.UIThread.RunJobs();
    }

    private sealed class PartialShare : IDesktopFrameSource
    {
        public string Name => "portal";
        public bool Usable { get; set; } = true;
        public FrameStart Left = FrameStart.Waiting;
        public readonly List<bool> Retries = new();
        public int Stops;
        public void StopCapture() => Stops++;
        public FrameStart Startup(PixelRect monitor) => monitor.X == 0 ? Left : FrameStart.Granted;
        public void RetryCapture(bool chooseScreens) { Usable = true; Retries.Add(chooseScreens); }
        public BrainDrainCapturePump.Frame? Capture(PixelRect monitor, int downscale) =>
            monitor.X == 1920 ? new BrainDrainCapturePump.Frame(32, 18, new byte[32 * 18 * 4]) : null;
    }

    [Theory]
    [InlineData(true, true, true, true, false)]
    [InlineData(true, true, true, false, false)]
    [InlineData(false, true, true, false, false)]
    [InlineData(false, false, true, true, false)]
    [InlineData(true, false, false, false, false)]
    [InlineData(true, true, true, false, true)]
    public Task Wayland_first_frame_is_checked_per_display_and_retries_only_on_a_switch(
        bool melt, bool mismatch, bool nativeBlur, bool primaryOnly, bool rejectNative) => Run(async (owner, _) =>
    {
        var savedDesktop = (DesktopFrames.OnWindows, DesktopFrames.GetEnv, DesktopFrames.Factory);
        var savedHooks = (BrainDrainOverlay.KwinBlurAvailable, BrainDrainOverlay.UndertowNeedsFrames);
        try
        {
            DesktopFrames.Reset();
            DesktopFrames.OnWindows = () => false;
            DesktopFrames.GetEnv = name => name == "XDG_SESSION_TYPE" ? "wayland" : null;
            var source = new PartialShare();
            DesktopFrames.Factory = _ => source;
            BrainDrainOverlay.KwinBlurAvailable = () => nativeBlur;
            BrainDrainOverlay.UndertowNeedsFrames = () => SuperAccess.IsSwitchedOn(SuperEffect.Undertow);
            BrainDrainOverlay.Screens = _ => new[] {
                (new PixelRect(0, 0, 1920, 1080), 1.0, true),
                (new PixelRect(1920, 0, 1920, 1080), 1.0, false) };
            var settings = CoreSettings.Current;
            settings.UnifiedOverlayHost = true;
            settings.BrainDrainMeltEnabled = melt;
            if (primaryOnly) settings.GlobalTargetMonitor = 0;
            int targets = primaryOnly ? 1 : 2;
            SuperAccess.Set(SuperEffect.Undertow, !melt);
            BrainDrainOverlay.Start(owner);
            var left = Assert.IsType<UndertowCanvas>(BrainDrainOverlay.Active[0].Content);
            if (!primaryOnly)
            {
                var right = Assert.IsType<UndertowCanvas>(BrainDrainOverlay.Active[1].Content);
                await Until(() => { BrainDrainOverlay.PresentFrames(); return right.FirstFrameByte() != null; });
                Assert.NotNull(right.FirstFrameByte());
            }
            Assert.Null(left.FirstFrameByte());
            BrainDrainOverlay.CheckFirstFrames();
            Assert.Equal(DateTime.MinValue, BrainDrainOverlay.LastNoticeUtc);
            Assert.Equal(targets, BrainDrainOverlay.Canvases.Count());

            source.Left = mismatch ? FrameStart.Unshared : FrameStart.Failed;
            if (rejectNative) BrainDrainOverlay.Prepare = w => BrainDrainOverlay.TargetBounds(w).X != 0;
            BrainDrainOverlay.CheckFirstFrames();
            Assert.True(BrainDrainOverlay.LastNoticeUtc > DateTime.MinValue);
            if (rejectNative)
            {
                Assert.Empty(BrainDrainOverlay.Active);
                BrainDrainOverlay.Reconcile();
                BrainDrainOverlay.Prepare = _ => true;
            }
            Assert.Equal(nativeBlur && !rejectNative ? targets : targets - 1, BrainDrainOverlay.Active.Count);
            if (nativeBlur && !rejectNative) Assert.Null(BrainDrainOverlay.Active[0].Content);
            if (!primaryOnly)
            {
                var survivor = Assert.Single(BrainDrainOverlay.Canvases);
                Assert.Same(survivor, BrainDrainOverlay.Active[^1].Content);
                Assert.Equal(1920, BrainDrainOverlay.TargetBounds(BrainDrainOverlay.Active[^1]).X);
                await Until(() => { BrainDrainOverlay.PresentFrames(); return survivor.FirstFrameByte() != null; });
                Assert.NotNull(survivor.FirstFrameByte());
            }
            BrainDrainOverlay.CheckFirstFrames();
            BrainDrainOverlay.Reconcile();
            settings.BrainDrainMeltEnabled = melt;
            SuperAccess.Set(SuperEffect.Creep, false);
            Assert.Empty(source.Retries);
            Assert.Equal(targets - 1, BrainDrainOverlay.Canvases.Count());

            if (melt)
            {
                settings.BrainDrainMeltEnabled = false;
                settings.BrainDrainMeltEnabled = true;
            }
            else
            {
                SuperAccess.Set(SuperEffect.Undertow, false);
                SuperAccess.Set(SuperEffect.Undertow, true);
            }
            BrainDrainOverlay.Reconcile();
            Assert.Equal(mismatch, Assert.Single(source.Retries));
            Assert.Equal(targets, BrainDrainOverlay.Canvases.Count());

            if (nativeBlur)
            {
                source.Usable = false;
                BrainDrainOverlay.LastNoticeUtc = DateTime.MinValue;
                BrainDrainOverlay.CheckFirstFrames();
                BrainDrainOverlay.Reconcile();
                Assert.Single(source.Retries);
                Assert.Equal(DateTime.MinValue, BrainDrainOverlay.LastNoticeUtc);
                Assert.Empty(BrainDrainOverlay.Canvases);
                Assert.Equal(targets, BrainDrainOverlay.Active.Count);

                // Explicit OFF->ON toggle retries a cancelled share while passive Reconcile stays silent.
                if (melt)
                {
                    settings.BrainDrainMeltEnabled = false;
                    settings.BrainDrainMeltEnabled = true;
                }
                else
                {
                    SuperAccess.Set(SuperEffect.Undertow, false);
                    SuperAccess.Set(SuperEffect.Undertow, true);
                }
                BrainDrainOverlay.Reconcile();
                Assert.Equal(2, source.Retries.Count);
                Assert.False(source.Retries[^1]);
                Assert.True(source.Usable);
                Assert.Equal(targets, BrainDrainOverlay.Canvases.Count());

                // Toggling another switch while the portal is healthy does not tear it down.
                if (melt)
                {
                    SuperAccess.Set(SuperEffect.Undertow, false);
                    SuperAccess.Set(SuperEffect.Undertow, true);
                }
                else
                {
                    settings.BrainDrainMeltEnabled = false;
                    settings.BrainDrainMeltEnabled = true;
                }
                Assert.Equal(2, source.Retries.Count);
            }
        }
        finally
        {
            BrainDrainOverlay.CloseAll();
            DesktopFrames.Reset();
            (DesktopFrames.OnWindows, DesktopFrames.GetEnv, DesktopFrames.Factory) = savedDesktop;
            (BrainDrainOverlay.KwinBlurAvailable, BrainDrainOverlay.UndertowNeedsFrames) = savedHooks;
        }
    }, useSource: true);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task Pending_share_survives_host_rebuild_but_stops_on_panic_or_blur_opt_out(bool panic)
        => Run((owner, _) =>
    {
        var savedDesktop = (DesktopFrames.OnWindows, DesktopFrames.GetEnv, DesktopFrames.Factory);
        var kwin = BrainDrainOverlay.KwinBlurAvailable;
        try
        {
            DesktopFrames.Reset();
            DesktopFrames.OnWindows = () => false;
            DesktopFrames.GetEnv = name => name == "XDG_SESSION_TYPE" ? "wayland" : null;
            var source = new PartialShare();
            DesktopFrames.Factory = _ => source;
            BrainDrainOverlay.KwinBlurAvailable = () => true;
            CoreSettings.Current.UnifiedOverlayHost = true;
            CoreSettings.Current.GlobalTargetMonitor = 0;
            BrainDrainOverlay.Start(owner);
            BrainDrainOverlay.RecreateHosts();
            BrainDrainOverlay.CheckFirstFrames();
            Assert.Single(BrainDrainOverlay.Canvases);
            Assert.Equal(0, source.Stops);
            if (panic) BrainDrainOverlay.CloseAll();
            else CoreSettings.Current.BrainDrainDisableVisualBlur = true;
            BrainDrainOverlay.Reconcile();
            Assert.Equal(1, source.Stops);
            Assert.Empty(BrainDrainOverlay.Active);
            return Task.CompletedTask;
        }
        finally
        {
            BrainDrainOverlay.CloseAll();
            DesktopFrames.Reset();
            (DesktopFrames.OnWindows, DesktopFrames.GetEnv, DesktopFrames.Factory) = savedDesktop;
            BrainDrainOverlay.KwinBlurAvailable = kwin;
        }
    }, useSource: true);

    [Fact]
    public Task MeltingSwitchSetsThePumpsAndALiveFlipBouncesTheDrain() => Run((owner, pumps) =>
    {
        BrainDrainOverlay.Start(owner);
        Assert.Equal(2, BrainDrainOverlay.Active.Count);
        Assert.True(BrainDrainOverlay.RunMelt);
        Assert.All(pumps, p => Assert.True(p.Melt));
        Assert.All(pumps, p => Assert.Equal(4, p.Downscale));
        Assert.Equal(BrainDrainLook.MeltAmplitude(100, 4), pumps[0].MeltAmplitude, 5);   // 5.5 source px: "clearly melting"
        CoreSettings.Current.BrainDrainBlurStrength = 30;
        Assert.Equal(2.35f, pumps[0].MeltAmplitude, 4);   // "a whisper of shimmer"
        var first = BrainDrainOverlay.Active.ToArray();

        CoreSettings.Current.BrainDrainMeltEnabled = false;   // fixed per run: the drain is bounced
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(2, BrainDrainOverlay.Active.Count);
        Assert.False(BrainDrainOverlay.RunMelt);
        Assert.DoesNotContain(BrainDrainOverlay.Active, first.Contains);
        Assert.All(pumps.Skip(2), p => Assert.False(p.Melt));
        Assert.Equal(4, pumps.Count);
        return Task.CompletedTask;
    });

    [Fact]
    public Task PerformanceTierShrinksTheCaptureEightTimes() => Run((owner, pumps) =>
    {
        CoreSettings.Current.PerformanceMode = true;
        BrainDrainOverlay.Start(owner);
        Assert.All(pumps, p => Assert.Equal(8, p.Downscale));
        Assert.Equal(BrainDrainLook.Sigma(100, 8), pumps[0].Sigma, 5);
        Assert.Equal(2.75f, pumps[0].MeltAmplitude, 4);   // the same warp on screen as 5.5 at /4
        return Task.CompletedTask;
    });

    [Fact]
    public Task TimedDrainRunsWithTheFeatureOffRidesAndEnds() => Run(async (owner, pumps) =>
    {
        CoreSession.IsEngineRunningProvider = () => false;
        CoreSettings.Current.BrainDrainEnabled = false;
        Assert.True(BrainDrainOverlay.ShowTimed(owner, 70, melt: true, durationMs: 250));
        Assert.Equal(2, BrainDrainOverlay.Active.Count);
        Assert.True(BrainDrainOverlay.RunMelt);
        Assert.True(BrainDrainOverlay.LentActive && BrainDrainOverlay.TimedActive);
        Assert.True(UndertowOverlay.TimedDrain());   // Super Undertow rides a lent drain (WPF LentBrainDrainActive)
        Assert.Equal(70, BrainDrainOverlay.LiveIntensity);
        Assert.Equal(BrainDrainLook.AlphaFor(70), BrainDrainOverlay.Active[0].Opacity, 6);
        Assert.All(pumps, p => Assert.True(p.Melt));
        Assert.Equal(BrainDrainLook.MeltAmplitude(70, 4), pumps[0].MeltAmplitude, 5);

        Assert.True(BrainDrainOverlay.ShowTimed(owner, 20, melt: false, durationMs: 600));   // rides: same run, same melt
        Assert.True(BrainDrainOverlay.RunMelt);
        Assert.Equal(70, BrainDrainOverlay.LiveIntensity);
        Assert.Equal(2, pumps.Count);

        await Until(() => BrainDrainOverlay.Active.Count == 0);
        Assert.Empty(BrainDrainOverlay.Active);
        Assert.False(BrainDrainOverlay.LentActive);
        Assert.False(UndertowOverlay.TimedDrain());
    });

    // WPF OverlayService.cs:2362 (brainDrainOn on every start request past the silent gate, a ride included) and
    // :2672-2679 (brainDrainOff once per run, gated on the run stamp, with its minutes).
    [Fact]
    public Task EmiHearsTheDrainStartRideAndStopOncePerRun() => Run(async (owner, pumps) =>
    {
        var fired = new List<(string Moment, object? Ctx)>();
        var oldFire = BrainDrainOverlay.EmiFire;
        var oldNow = BrainDrainOverlay.EmiUtcNow;
        var now = new DateTime(2026, 12, 9, 12, 0, 0, DateTimeKind.Utc);
        BrainDrainOverlay.EmiFire = (m, c) => fired.Add((m, c));
        BrainDrainOverlay.EmiUtcNow = () => now;
        object? Get(object? ctx, string name) => ctx?.GetType().GetProperty(name)?.GetValue(ctx);
        try
        {
            CoreSettings.Current.BrainDrainBlurStrength = 60;
            BrainDrainOverlay.Start(owner);
            var on = Assert.Single(fired);
            Assert.Equal("brainDrainOn", on.Moment);
            Assert.Equal(60, Get(on.Ctx, "n"));
            Assert.Equal(true, Get(on.Ctx, "melt"));
            BrainDrainOverlay.Reconcile();
            Assert.Single(fired);   // a reconcile of a live drain is not a start
            Assert.True(BrainDrainOverlay.ShowTimed(owner, 30, melt: false, durationMs: 100));
            Assert.Equal(("brainDrainOn", (object?)30, (object?)false), (fired[1].Moment, Get(fired[1].Ctx, "n"), Get(fired[1].Ctx, "melt")));
            await Until(() => !BrainDrainOverlay.TimedActive);
            Assert.Equal(2, fired.Count);   // the timed hold letting go of a drain the feature owns is no stop
            now = now.AddMinutes(7.5);
            CoreSettings.Current.BrainDrainEnabled = false;
            Dispatcher.UIThread.RunJobs();
            BrainDrainOverlay.Reconcile();
            Assert.Empty(BrainDrainOverlay.Active);
            var off = fired[2];
            Assert.Equal("brainDrainOff", off.Moment);
            Assert.Equal(7, Get(off.Ctx, "minutes"));
            BrainDrainOverlay.CloseAll();
            Assert.Equal(3, fired.Count);   // a stop with no run is silent
            EmiDeskParityMomentsTests.AssertShippedLine("brainDrainOn", on.Ctx);
            EmiDeskParityMomentsTests.AssertShippedLine("brainDrainOff", off.Ctx);
        }
        finally
        {
            BrainDrainOverlay.EmiFire = oldFire;
            BrainDrainOverlay.EmiUtcNow = oldNow;
        }
    });

    [Fact]
    public Task TimedDrainOverThePlayersDrainKeepsItWhenItEnds() => Run(async (owner, pumps) =>
    {
        CoreSettings.Current.BrainDrainMeltEnabled = false;
        BrainDrainOverlay.Start(owner);
        Assert.False(BrainDrainOverlay.RunMelt);
        Assert.True(BrainDrainOverlay.ShowTimed(owner, 40, melt: true, durationMs: 100));
        Assert.False(BrainDrainOverlay.RunMelt);   // WPF StartBrainDrainBlur early-returns: the live drain is kept
        Assert.Equal(100, BrainDrainOverlay.LiveIntensity);
        await Until(() => !BrainDrainOverlay.TimedActive);
        Assert.Equal(2, BrainDrainOverlay.Active.Count);   // the player's feature still owns it
        CoreSettings.Current.BrainDrainMeltEnabled = true;   // and now a flip bounces it
        Dispatcher.UIThread.RunJobs();
        Assert.True(BrainDrainOverlay.RunMelt);
    });

    [Fact]
    public Task MeltingChangedDuringATimedHoldAppliesWhenThePlayerOwnsTheDrainAgain() => Run(async (owner, pumps) =>
    {
        CoreSettings.Current.BrainDrainMeltEnabled = false;
        BrainDrainOverlay.Start(owner);
        Assert.True(BrainDrainOverlay.ShowTimed(owner, 40, melt: false, durationMs: 100));
        CoreSettings.Current.BrainDrainMeltEnabled = true;
        Assert.False(BrainDrainOverlay.RunMelt);
        await Until(() => !BrainDrainOverlay.TimedActive);
        Assert.True(BrainDrainOverlay.RunMelt);
        Assert.True(pumps.Last().Melt);
    });

    [Fact]
    public Task PanicEndsALentDrainAtOnceEvenUnderGentleVisuals() => Run(async (owner, pumps) =>
    {
        CoreSession.IsEngineRunningProvider = () => false;
        CoreSettings.Current.GentleVisuals = true;
        Assert.True(BrainDrainOverlay.ShowTimed(owner, 80, melt: true, durationMs: 60_000));
        Assert.Equal(0, BrainDrainOverlay.FadeAlpha, 3);   // rises from nothing
        Assert.Equal(0, BrainDrainOverlay.Active[0].Opacity, 3);
        await Until(() => BrainDrainOverlay.FadeAlpha > 0.2);
        Assert.InRange(BrainDrainOverlay.Active[0].Opacity, 0.01, BrainDrainLook.AlphaFor(80));
        PanicSurfaces.All.Single(x => x.Id == "brain-drain").Stop(null);
        Assert.Empty(BrainDrainOverlay.Active);
        Assert.False(BrainDrainOverlay.LentActive);
        Assert.False(BrainDrainOverlay.FadingOut);
    });

    [Fact]
    public Task GentleVisualsFadesAnOrdinaryEndBeforeTheHostsClose() => Run(async (owner, pumps) =>
    {
        CoreSession.IsEngineRunningProvider = () => false;
        CoreSettings.Current.GentleVisuals = true;
        Assert.True(BrainDrainOverlay.ShowTimed(owner, 80, melt: false, durationMs: 120));
        await Until(() => BrainDrainOverlay.FadingOut);
        Assert.True(BrainDrainOverlay.FadingOut);
        Assert.NotEmpty(BrainDrainOverlay.Active);   // still on screen, fading
        await Until(() => BrainDrainOverlay.Active.Count == 0, 5000);
        Assert.Empty(BrainDrainOverlay.Active);
    });

    /// <summary>WPF BaseLayer.SetActive (CCP.Core BaseLayer.cs:71-73): a layer re-shown during its gentle fade-out
    /// climbs back from the alpha it stands at; BrainDrainLayer.Start re-arms the pump with the new run's variant. A
    /// timed drain arriving while the last one fades away keeps the hosts and the fade level, on new pumps.</summary>
    [Fact]
    public Task ADrainCalledBackMidFadeOutClimbsFromWhereItStands() => Run(async (owner, pumps) =>
    {
        CoreSession.IsEngineRunningProvider = () => false;
        CoreSettings.Current.GentleVisuals = true;
        CoreSettings.Current.GentleFadeSeconds = 2;
        Assert.True(BrainDrainOverlay.ShowTimed(owner, 80, melt: false, durationMs: 1200));
        await Until(() => BrainDrainOverlay.FadingOut, 5000);
        await Until(() => BrainDrainOverlay.FadeAlpha < 0.9, 5000);   // a gentle rise then a fall: well under the top
        Assert.True(BrainDrainOverlay.FadingOut);
        var hosts = BrainDrainOverlay.Active.ToArray();
        double before = BrainDrainOverlay.FadeAlpha;
        Assert.InRange(before, 0.02, 0.9);
        int pumpsBefore = pumps.Count;

        Assert.True(BrainDrainOverlay.ShowTimed(owner, 50, melt: true, durationMs: 60_000));
        Assert.False(BrainDrainOverlay.FadingOut);
        Assert.Equal(hosts, BrainDrainOverlay.Active);   // the same hosts, never torn down
        Assert.InRange(BrainDrainOverlay.FadeAlpha, before - 0.05, before + 0.05);   // not from 0
        Assert.True(BrainDrainOverlay.RunMelt);   // the new run's variant
        Assert.Equal(pumpsBefore + hosts.Length, pumps.Count);   // re-armed pumps
        Assert.All(pumps.Skip(pumpsBefore), p => Assert.True(p.Melt));
        Assert.Equal(50, BrainDrainOverlay.LiveIntensity);
        await Until(() => BrainDrainOverlay.FadeAlpha >= 1, 5000);
        Assert.Equal(1, BrainDrainOverlay.FadeAlpha, 3);   // climbs back up
        Assert.Equal(hosts, BrainDrainOverlay.Active);
    });

    // WPF RecreateOverlays (OverlayService.cs:3519-3546) after 3 s of topmost loss: new host windows, same run.
    [Fact]
    public Task RecreatingTheHostsKeepsTheRunAndItsHolds() => Run((owner, pumps) =>
    {
        CoreSession.IsEngineRunningProvider = () => false;
        Assert.True(BrainDrainOverlay.ShowTimed(owner, 70, melt: true, durationMs: 60_000));
        var before = BrainDrainOverlay.Active.ToArray();
        int pumpsBefore = pumps.Count;
        BrainDrainOverlay.RecreateHosts();
        Assert.Equal(before.Length, BrainDrainOverlay.Active.Count);
        Assert.All(BrainDrainOverlay.Active, w => Assert.DoesNotContain(w, before));   // rebuilt
        Assert.All(before, w => Assert.False(w.IsVisible));
        Assert.True(BrainDrainOverlay.TimedActive);                                    // the hold survives
        Assert.True(BrainDrainOverlay.RunMelt);
        Assert.Equal(70, BrainDrainOverlay.LiveIntensity);
        Assert.Equal(pumpsBefore + before.Length, pumps.Count);
        Assert.All(pumps.Skip(pumpsBefore), p => Assert.True(p.Melt));
        return Task.CompletedTask;
    });

    [Fact]
    public Task DeeperBandHoldsRampsAndReleases() => Run((owner, pumps) =>
    {
        CoreSession.IsEngineRunningProvider = () => false;
        var dispatcher = new ConditioningControlPanel.Avalonia.Platform.Deeper.BrowserEnhancementDispatcher { OverlayHost = owner };
        using var source = new ConditioningControlPanel.Avalonia.Platform.Deeper.WebHostVideoTimeSource(new ConditioningControlPanel.Avalonia.Views.Controls.WebHost());
        var ctx = new ConditioningControlPanel.Services.Deeper.EnhancementDispatchContext(new Deeper.Enhancement(), source, 0, null);
        BubblePayloadHost.DrainBlur = () => true;
        void Send(string kind, Deeper.EffectPhase phase, double opacity, string id = "band", int ms = 60_000)
        {
            dispatcher.DispatchAsync(new Deeper.TriggerEffectAction
            { EffectType = Deeper.EffectTypes.Overlay, OverlayKind = kind, Phase = phase, Opacity = opacity, EffectId = id, DurationMs = ms }, ctx).GetAwaiter().GetResult();
            Dispatcher.UIThread.RunJobs();
        }
        Send(Deeper.OverlayKinds.BrainDrainMelt, Deeper.EffectPhase.Start, 0.5);
        Assert.Equal(2, BrainDrainOverlay.Active.Count);
        Assert.True(BrainDrainOverlay.RunMelt);
        Assert.True(BrainDrainOverlay.SustainedHeld);
        Assert.False(BubblePayloadHost.MeltActive);   // the real drain, not the veil
        Assert.Equal(50, BrainDrainOverlay.LiveIntensity);
        Send(Deeper.OverlayKinds.BrainDrainMelt, Deeper.EffectPhase.Update, 0.9);
        Assert.Equal(90, BrainDrainOverlay.LiveIntensity);
        Send(Deeper.OverlayKinds.BrainDrainMelt, Deeper.EffectPhase.Stop, 0);
        Assert.Empty(BrainDrainOverlay.Active);
        Assert.False(BrainDrainOverlay.SustainedHeld);
        Assert.False(BubblePayloadHost.DeeperDrainRamp(0.3));   // a ramp never reopens a released band

        Send(Deeper.OverlayKinds.BrainDrain, Deeper.EffectPhase.OneShot, 0.6, "shot", 5000);   // a timed effect, plain
        Assert.Equal(2, BrainDrainOverlay.Active.Count);
        Assert.False(BrainDrainOverlay.RunMelt);
        Assert.Equal(60, BrainDrainOverlay.LiveIntensity);
        return Task.CompletedTask;
    });

    private sealed class StillClock : ConditioningControlPanel.Services.BackRoom.IFxScheduler
    {
        public long NowMs => 0;
        public IDisposable After(int delayMs, Action action) => new System.Threading.CancellationTokenSource();
    }

    // WPF BackRoomFxServices.BrainDrain (:284-301) hands "braindrain_melt" to ShowOverlaySustained, which is
    // StartBrainDrainBlur(melt: true) (OverlayService.cs:1214): the Back Room melt step runs the melting drain.
    [Fact]
    public Task BackRoomMeltStepRunsTheMeltingDrainAndTheHazeThePlainOne() => Run((owner, pumps) =>
    {
        CoreSession.IsEngineRunningProvider = () => false;
        CoreSettings.Current.BrainDrainEnabled = false;
        BubblePayloadHost.DrainBlur = () => true;
        var fx = new ConditioningControlPanel.Avalonia.Views.BackRoom.RoomDesktopFx(owner, _ => null, () => null,
            new StillClock());
        fx.BrainDrain(60_000, ConditioningControlPanel.Services.BackRoom.BackRoomFxPlan.HazeLevel, melt: false);
        Assert.Equal(2, BrainDrainOverlay.Active.Count);
        Assert.False(BrainDrainOverlay.RunMelt);
        fx.BrainDrain(60_000, ConditioningControlPanel.Services.BackRoom.BackRoomFxPlan.MeltAlpha, melt: true);
        Dispatcher.UIThread.RunJobs();
        Assert.True(BrainDrainOverlay.SustainedHeld);
        Assert.True(BrainDrainOverlay.RunMelt);
        Assert.True(pumps.Last().Melt);
        fx.ReleaseBrainDrain();
        Assert.Empty(BrainDrainOverlay.Active);
        return Task.CompletedTask;
    });

    [Theory]
    [InlineData(MotionLevel.Full, true)]
    [InlineData(MotionLevel.Reduced, false)]
    [InlineData(MotionLevel.Off, false)]
    public Task BubblePopAndKeywordTriggerRunTheRealDrain(MotionLevel level, bool melt) => Run((owner, pumps) =>
    {
        CoreSession.IsEngineRunningProvider = () => false;
        CoreSettings.Current.BrainDrainEnabled = false;
        CoreSettings.Current.BrainDrainBlurStrength = 70;
        BubblePayloadHost.DrainBlur = () => true;
        BubblePayloadHost.MotionLevelNow = () => level;
        BubblePayloadHost.UserDrainUp = () => BrainDrainOverlay.IsShowing;
        BubblePayloadHost.Fire(new BrainDrainMeltPayload());   // the bubble pop and the keyword trigger's payload
        Assert.Equal(2, BrainDrainOverlay.Active.Count);
        Assert.Equal(melt, BrainDrainOverlay.RunMelt);
        Assert.True(BrainDrainOverlay.TimedActive);
        Assert.Equal(70, BrainDrainOverlay.LiveIntensity);
        Assert.False(BubblePayloadHost.MeltActive);
        Assert.All(pumps, p => Assert.Equal(melt, p.Melt));
        BubblePayloadHost.Fire(new BrainDrainMeltPayload());   // one at a time
        Assert.Equal(2, pumps.Count);

        BrainDrainOverlay.CloseAll();
        CoreSettings.Current.BrainDrainBlurStrength = 0;   // dial at 0: XP only
        BubblePayloadHost.Fire(new BrainDrainMeltPayload());
        Assert.Empty(BrainDrainOverlay.Active);
        return Task.CompletedTask;
    });

    /// <summary>WPF BrainDrainLayer.Pulse (:296-302): the slam moves the blur radius and the draw alpha only, and the
    /// pump keeps the melt amplitude SetIntensity last set (<c>_pump?.SetBlur(Sigma, _meltAmplitude)</c>); the gentle
    /// pulse goes through SetIntensity, so there the warp follows the eased strength.</summary>
    [Fact]
    public Task APulseSlamKeepsTheMeltAmplitude() => Run((owner, pumps) =>
    {
        CoreSettings.Current.BrainDrainBlurStrength = 40;
        BrainDrainOverlay.Start(owner);
        Assert.All(pumps, p => Assert.True(p.Melt));
        BrainDrainOverlay.SetPulse(1, slam: true);
        Assert.Equal(80, BrainDrainOverlay.PulseIntensity);
        Assert.All(pumps, p => Assert.Equal(BrainDrainLook.Sigma(80, 4), p.Sigma, 5));
        Assert.All(pumps, p => Assert.Equal(BrainDrainLook.MeltAmplitude(40, 4), p.MeltAmplitude, 5));
        Assert.Equal(1.0, BrainDrainOverlay.Active[0].Opacity, 6);
        BrainDrainOverlay.SetPulse(1, slam: false);   // gentle peak: SetIntensity(80) moves the warp too
        Assert.All(pumps, p => Assert.Equal(BrainDrainLook.MeltAmplitude(80, 4), p.MeltAmplitude, 5));
        BrainDrainOverlay.SetPulse(null, slam: false);
        Assert.All(pumps, p => Assert.Equal(BrainDrainLook.Sigma(40, 4), p.Sigma, 5));
        Assert.All(pumps, p => Assert.Equal(BrainDrainLook.MeltAmplitude(40, 4), p.MeltAmplitude, 5));
        return Task.CompletedTask;
    });

    /// <summary>WPF OverlayService.cs:675-688, 708-727, 747-748: the pulse doubles <c>_currentBrainDrainIntensity</c>,
    /// the strength whichever owner set it (StartBrainDrainBlur :2396, UpdateBrainDrainBlurOpacity :2727: a timed or
    /// Chaos drain's start strength, a Deeper band's ramp), capped at 200, and restores to that live value.</summary>
    [Fact]
    public Task APulseDoublesTheLiveStrengthOfEveryOwner() => Run((owner, pumps) =>
    {
        CoreSettings.Current.BrainDrainBlurStrength = 40;
        // A Deeper band at 60 over the player's own 40: the band owns the strength.
        BrainDrainOverlay.Start(owner);
        Assert.True(BrainDrainOverlay.HoldSustained(owner, 60, melt: true));
        Assert.True(BrainDrainOverlay.RampSustained(60));
        BrainDrainOverlay.SetPulse(1, slam: true);
        Assert.Equal(120, BrainDrainOverlay.PulseIntensity);
        BrainDrainOverlay.SetPulse(0, slam: false);   // the gentle pulse eases up from the live value, not the dial
        Assert.Equal(60, BrainDrainOverlay.PulseIntensity);
        BrainDrainOverlay.SetPulse(null, slam: false);
        Assert.Equal(60, BrainDrainOverlay.LiveIntensity);
        BrainDrainOverlay.RampSustained(150);
        BrainDrainOverlay.SetPulse(1, slam: true);
        Assert.Equal(200, BrainDrainOverlay.PulseIntensity);   // capped
        BrainDrainOverlay.SetPulse(null, slam: false);
        BrainDrainOverlay.CloseAll();

        // A timed drain at 70 with the dial at 0 (no picture of its own): the timed strength doubles.
        CoreSettings.Current.BrainDrainBlurStrength = 0;
        Assert.True(BrainDrainOverlay.ShowTimed(owner, 70, melt: false, durationMs: 5000));
        BrainDrainOverlay.SetPulse(1, slam: true);
        Assert.Equal(140, BrainDrainOverlay.PulseIntensity);
        BrainDrainOverlay.SetPulse(null, slam: false);
        Assert.Equal(70, BrainDrainOverlay.LiveIntensity);
        return Task.CompletedTask;
    });

    [Fact]
    public Task DrainFollowsTheShowContentOnPick() => Run((owner, pumps) =>
    {
        CoreSettings.Current.DualMonitorEnabled = false;
        BrainDrainOverlay.Start(owner);
        Assert.Equal(0, Assert.Single(BrainDrainOverlay.Active).Position.X);   // primary only
        BrainDrainOverlay.CloseAll();
        CoreSettings.Current.GlobalTargetMonitor = 1;   // pinned to the second monitor
        BrainDrainOverlay.Start(owner);
        Assert.Equal(800, Assert.Single(BrainDrainOverlay.Active).Position.X);
        return Task.CompletedTask;
    });

    /// <summary>Audit d5 A5: every monitor's melt sizes its noise cells off the run's FIRST monitor capture, as WPF's one
    /// pump does (BrainDrainCapturePump.cs:379-380, 659): a 1920x1080 second monitor at /4 melts with the 800x600 first
    /// monitor's 150 px basis, not its own 270.</summary>
    [Fact]
    public Task EveryMonitorSizesTheMeltNoiseOffTheFirstMonitor() => Run((owner, pumps) =>
    {
        BrainDrainOverlay.Screens = _ => new[] { (new PixelRect(0, 0, 800, 600), 1.0, true), (new PixelRect(800, 0, 1920, 1080), 1.0, false) };
        BrainDrainOverlay.CreatePump = (b, interval, look) =>
        {
            var p = new BrainDrainCapturePump(() => null, interval, look.Downscale, look.Melt, look.NoiseShort);
            pumps.Add(p);
            return p;
        };
        BrainDrainOverlay.Start(owner);
        Assert.Equal(2, pumps.Count);
        Assert.Equal(150, BrainDrainOverlay.NoiseShortFor(new PixelRect(0, 0, 800, 600), 4));
        Assert.Equal(270, BrainDrainOverlay.NoiseShortFor(new PixelRect(0, 0, 1920, 1080), 4));
        Assert.All(pumps, p => Assert.Equal(150, p.NoiseShortEdge));
        return Task.CompletedTask;
    });
}
