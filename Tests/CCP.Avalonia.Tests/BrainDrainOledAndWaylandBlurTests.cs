using System;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Controls.Studio;
using ConditioningControlPanel.Avalonia.Views.Features;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using ConditioningControlPanel.Controls.Preview.Scenes;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using Xunit;

namespace CCP.Avalonia.Tests;

public sealed class BrainDrainOledAndWaylandBlurTests
{
    [Theory]
    [InlineData((int)FrameSession.Wayland, true, false, false, true)]
    [InlineData((int)FrameSession.Wayland, true, true, false, false)]
    [InlineData((int)FrameSession.Wayland, true, false, true, false)]
    [InlineData((int)FrameSession.Wayland, false, false, false, false)]
    [InlineData((int)FrameSession.X11, true, false, false, false)]
    [InlineData((int)FrameSession.Windows, true, false, false, false)]
    public void PrefersKwinOnlyForPlainWaylandBlur(int session, bool kwinBlur, bool melt, bool undertow, bool expected)
        => Assert.Equal(expected, BrainDrainOverlay.PreferKwinBlur(
            (FrameSession)session, melt, () => kwinBlur, () => undertow));

    [Fact]
    public Task WaylandWithKwinSkipsFramePumpForPlainBlurAndSwitchesWhenMeltOrUndertowEnables()
        => AvaloniaTestDispatcher.RunAsync(() =>
        {
            ShellTestPlatform.Ensure();
            var savedHooks = (
                BrainDrainOverlay.Prepare,
                BrainDrainOverlay.Capture,
                BrainDrainOverlay.Alpha,
                BrainDrainOverlay.Raise,
                BrainDrainOverlay.Below,
                BrainDrainOverlay.Screens,
                BrainDrainOverlay.OwnWindows,
                BrainDrainOverlay.ReadBand,
                BrainDrainOverlay.FramesAvailable,
                BrainDrainOverlay.KwinBlurAvailable,
                BrainDrainOverlay.UndertowNeedsFrames,
                BrainDrainOverlay.Unmanage,
                BrainDrainOverlay.PrepareInput,
                BrainDrainOverlay.CreatePump);
            var savedDesktop = (DesktopFrames.OnWindows, DesktopFrames.GetEnv, DesktopFrames.Factory);
            var savedEngine = CoreSession.IsEngineRunningProvider;
            var s = CoreSettings.Current;
            var oldRoute = s.UnifiedOverlayHost;
            var oldNotice = BrainDrainOverlay.LastNoticeUtc;
            var savedSettings = (s.BrainDrainEnabled, s.BrainDrainBlurStrength, s.BrainDrainMeltEnabled, s.BrainDrainDisableVisualBlur, s.DualMonitorEnabled);
            Window? owner = null;
            try
            {
                HdrDisplayProbe.SetTestOverride(bounds => MonitorHdrInfo.Sdr(bounds, "Test-SDR"));
                DesktopFrames.Reset();
                DesktopFrames.OnWindows = () => false;
                DesktopFrames.GetEnv = name => name == "XDG_SESSION_TYPE" ? "wayland" : null;
                var source = new FakeFrameSource();
                DesktopFrames.Factory = _ => source;

                int pumpCalls = 0;
                bool melting = false;
                int unmanageCalls = 0;
                bool undertow = false;
                BrainDrainOverlay.KwinBlurAvailable = () => true;
                BrainDrainOverlay.UndertowNeedsFrames = () => undertow;
                BrainDrainOverlay.Prepare = _ => true;
                BrainDrainOverlay.Capture = (_, _) => true;
                BrainDrainOverlay.Alpha = (_, _) => { };
                BrainDrainOverlay.Raise = _ => { };
                BrainDrainOverlay.Below = (_, _) => { };
                BrainDrainOverlay.PrepareInput = _ => true;
                BrainDrainOverlay.Unmanage = (w, b) =>
                {
                    // Mirror default Unmanage: only unmanaged when framed mode is active.
                    unmanageCalls++;
                    return true;
                };
                BrainDrainOverlay.Screens = _ => new[] { (new PixelRect(0, 0, 2560, 1440), 1.0, true) };
                BrainDrainOverlay.OwnWindows = () => Array.Empty<Window>();
                BrainDrainOverlay.ReadBand = _ => Array.Empty<BrainDrainKeepClear.BandEntry>();
                BrainDrainOverlay.CreatePump = (bounds, interval, look) =>
                {
                    pumpCalls++;
                    melting = look.Melt;
                    return new BrainDrainCapturePump(() => null, interval, look.Downscale, look.Melt, look.NoiseShort);
                };

                CoreSession.IsEngineRunningProvider = () => true;
                s.UnifiedOverlayHost = true;
                s.BrainDrainEnabled = true;
                s.BrainDrainBlurStrength = 60;
                s.BrainDrainMeltEnabled = false;
                s.BrainDrainDisableVisualBlur = false;
                s.DualMonitorEnabled = false;

                owner = new Window { Width = 100, Height = 100 };
                owner.Show();
                BrainDrainOverlay.Start(owner);
                Dispatcher.UIThread.RunJobs();

                // Plain blur on Wayland with KWin: host is up, no frame pump created (no ScreenCast loop).
                Assert.Single(BrainDrainOverlay.Active);
                Assert.Equal(0, pumpCalls);
                Assert.False(BrainDrainOverlay.CarriesFrames);
                Assert.True(unmanageCalls > 0);

                // Enabling Undertow switches the run to frame capture so the sharp cursor lens can cut the blur.
                undertow = true;
                BrainDrainOverlay.Reconcile(DateTime.UtcNow.AddMinutes(2));
                Dispatcher.UIThread.RunJobs();
                Assert.Single(BrainDrainOverlay.Active);
                Assert.Equal(1, pumpCalls);
                Assert.True(BrainDrainOverlay.CarriesFrames);

                // Turning Undertow back off returns to KWin native blur without leaving pumps running.
                undertow = false;
                BrainDrainOverlay.Reconcile(DateTime.UtcNow.AddMinutes(4));
                Dispatcher.UIThread.RunJobs();
                Assert.Single(BrainDrainOverlay.Active);
                Assert.Equal(1, pumpCalls);
                Assert.False(BrainDrainOverlay.CarriesFrames);

                s.BrainDrainMeltEnabled = true;
                Dispatcher.UIThread.RunJobs();
                Assert.True(melting);
                Assert.True(BrainDrainOverlay.CarriesFrames);
                Assert.Equal(2, pumpCalls);

                // A cancelled share keeps KWin's plain blur without prompting for a bug report.
                source.Usable = false;
                BrainDrainOverlay.LastNoticeUtc = DateTime.MinValue;
                BrainDrainOverlay.Reconcile();
                Assert.Single(BrainDrainOverlay.Active);
                Assert.False(BrainDrainOverlay.CarriesFrames);
                Assert.Equal(DateTime.MinValue, BrainDrainOverlay.LastNoticeUtc);
                BrainDrainOverlay.Reconcile();
                Assert.Equal(2, pumpCalls);
                Assert.Equal(DateTime.MinValue, BrainDrainOverlay.LastNoticeUtc);

                // A missing frame source is a genuine failure and still warrants a notice.
                DesktopFrames.Reset();
                DesktopFrames.Factory = _ => null;
                BrainDrainOverlay.RecreateHosts();
                Assert.True(BrainDrainOverlay.LastNoticeUtc > DateTime.MinValue);
            }
            finally
            {
                HdrDisplayProbe.ResetForTests();
                BrainDrainOverlay.CloseAll();
                owner?.Close();
                DesktopFrames.Reset();
                (DesktopFrames.OnWindows, DesktopFrames.GetEnv, DesktopFrames.Factory) = savedDesktop;
                s.UnifiedOverlayHost = oldRoute;
                BrainDrainOverlay.LastNoticeUtc = oldNotice;
                (
                    BrainDrainOverlay.Prepare,
                    BrainDrainOverlay.Capture,
                    BrainDrainOverlay.Alpha,
                    BrainDrainOverlay.Raise,
                    BrainDrainOverlay.Below,
                    BrainDrainOverlay.Screens,
                    BrainDrainOverlay.OwnWindows,
                    BrainDrainOverlay.ReadBand,
                    BrainDrainOverlay.FramesAvailable,
                    BrainDrainOverlay.KwinBlurAvailable,
                    BrainDrainOverlay.UndertowNeedsFrames,
                    BrainDrainOverlay.Unmanage,
                    BrainDrainOverlay.PrepareInput,
                    BrainDrainOverlay.CreatePump) = savedHooks;
                CoreSession.IsEngineRunningProvider = savedEngine;
                (s.BrainDrainEnabled, s.BrainDrainBlurStrength, s.BrainDrainMeltEnabled, s.BrainDrainDisableVisualBlur, s.DualMonitorEnabled) = savedSettings;
            }
            return Task.CompletedTask;
        });

    [Fact]
    public Task DisablingBlurAlsoClosesAStandaloneVeil() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        ShellTestPlatform.Ensure();
        var s = CoreSettings.Current;
        var old = s.BrainDrainDisableVisualBlur;
        var saved = (BubblePayloadHost.DrainBlur, BubblePayloadHost.SkipPlatformChecksForTests, BubblePayloadHost.UserDrainUp);
        var owner = new Window();
        try
        {
            BrainDrainOverlay.CloseAll();
            s.BrainDrainDisableVisualBlur = false;
            BubblePayloadHost.DrainBlur = () => false;
            BubblePayloadHost.SkipPlatformChecksForTests = true;
            BubblePayloadHost.UserDrainUp = () => false;
            owner.Show();
            BubblePayloadHost.DeeperDrainHold(owner, .7);
            Assert.True(BubblePayloadHost.MeltActive);
            s.BrainDrainDisableVisualBlur = true;
            Dispatcher.UIThread.RunJobs();
            Assert.False(BubblePayloadHost.MeltActive);
            Assert.False(BubblePayloadHost.DeeperDrainRamp(.5));
        }
        finally
        {
            BubblePayloadHost.Stop();
            owner.Close();
            (BubblePayloadHost.DrainBlur, BubblePayloadHost.SkipPlatformChecksForTests, BubblePayloadHost.UserDrainUp) = saved;
            s.BrainDrainDisableVisualBlur = old;
        }
        return Task.CompletedTask;
    });

    [Fact]
    public Task DisableVisualBlurTearsDownRunningOverlayAndBlocksTimedSustainedAndVeilDrains()
        => AvaloniaTestDispatcher.RunAsync(() =>
        {
            ShellTestPlatform.Ensure();
            var savedHooks = (
                BrainDrainOverlay.Prepare,
                BrainDrainOverlay.Capture,
                BrainDrainOverlay.Alpha,
                BrainDrainOverlay.Raise,
                BrainDrainOverlay.Below,
                BrainDrainOverlay.Screens,
                BrainDrainOverlay.OwnWindows,
                BrainDrainOverlay.ReadBand,
                BrainDrainOverlay.FramesAvailable,
                BrainDrainOverlay.Unmanage,
                BrainDrainOverlay.PrepareInput,
                BrainDrainOverlay.CreatePump);
            var savedBubble = (BubblePayloadHost.DrainBlur, BubblePayloadHost.SkipPlatformChecksForTests, BubblePayloadHost.UserDrainUp);
            var savedEngine = CoreSession.IsEngineRunningProvider;
            var s = CoreSettings.Current;
            var savedSettings = (s.BrainDrainEnabled, s.BrainDrainBlurStrength, s.BrainDrainMeltEnabled, s.BrainDrainDisableVisualBlur, s.DualMonitorEnabled);
            Window? owner = null;
            try
            {
                HdrDisplayProbe.SetTestOverride(bounds => MonitorHdrInfo.Sdr(bounds, "Test-SDR"));
                BrainDrainOverlay.Prepare = _ => true;
                BrainDrainOverlay.Capture = (_, _) => true;
                BrainDrainOverlay.Alpha = (_, _) => { };
                BrainDrainOverlay.Raise = _ => { };
                BrainDrainOverlay.Below = (_, _) => { };
                BrainDrainOverlay.FramesAvailable = () => false;
                BrainDrainOverlay.Unmanage = (_, _) => true;
                BrainDrainOverlay.PrepareInput = _ => true;
                BrainDrainOverlay.CreatePump = (_, _, _) => null;
                BrainDrainOverlay.Screens = _ => new[] { (new PixelRect(0, 0, 1920, 1080), 1.0, true) };
                BrainDrainOverlay.OwnWindows = () => Array.Empty<Window>();
                BrainDrainOverlay.ReadBand = _ => Array.Empty<BrainDrainKeepClear.BandEntry>();

                CoreSession.IsEngineRunningProvider = () => true;
                s.BrainDrainEnabled = true;
                s.BrainDrainBlurStrength = 70;
                s.BrainDrainMeltEnabled = false;
                s.BrainDrainDisableVisualBlur = false;
                s.DualMonitorEnabled = false;

                owner = new Window { Width = 100, Height = 100 };
                owner.Show();
                BrainDrainOverlay.Start(owner);
                Dispatcher.UIThread.RunJobs();
                Assert.Single(BrainDrainOverlay.Active);

                // Flipping the comfort override ON mid-session immediately closes active blur hosts.
                s.BrainDrainDisableVisualBlur = true;
                Dispatcher.UIThread.RunJobs();
                Assert.Empty(BrainDrainOverlay.Active);

                // Ad-hoc timed and sustained drains plus Bubble/Deeper veil fallbacks stay blocked.
                Assert.False(BrainDrainOverlay.ShowTimed(owner, 70, false, 5000));
                Assert.False(BrainDrainOverlay.HoldSustained(owner, 70, false));
                BubblePayloadHost.DrainBlur = () => false;
                BubblePayloadHost.SkipPlatformChecksForTests = true;
                BubblePayloadHost.UserDrainUp = () => false;
                BubblePayloadHost.BrainDrainMelt(owner);
                BubblePayloadHost.DeeperDrainTimed(owner, 5000, 0.7);
                BubblePayloadHost.DeeperDrainHold(owner, 0.7);
                Assert.False(BubblePayloadHost.MeltActive);
                Assert.Empty(BrainDrainOverlay.Active);

                // Turning the override back OFF lets the running session's blur resume.
                s.BrainDrainDisableVisualBlur = false;
                Dispatcher.UIThread.RunJobs();
                Assert.Single(BrainDrainOverlay.Active);
            }
            finally
            {
                HdrDisplayProbe.ResetForTests();
                BubblePayloadHost.Stop();
                BrainDrainOverlay.CloseAll();
                owner?.Close();
                (BubblePayloadHost.DrainBlur, BubblePayloadHost.SkipPlatformChecksForTests, BubblePayloadHost.UserDrainUp) = savedBubble;
                (
                    BrainDrainOverlay.Prepare,
                    BrainDrainOverlay.Capture,
                    BrainDrainOverlay.Alpha,
                    BrainDrainOverlay.Raise,
                    BrainDrainOverlay.Below,
                    BrainDrainOverlay.Screens,
                    BrainDrainOverlay.OwnWindows,
                    BrainDrainOverlay.ReadBand,
                    BrainDrainOverlay.FramesAvailable,
                    BrainDrainOverlay.Unmanage,
                    BrainDrainOverlay.PrepareInput,
                    BrainDrainOverlay.CreatePump) = savedHooks;
                CoreSession.IsEngineRunningProvider = savedEngine;
                (s.BrainDrainEnabled, s.BrainDrainBlurStrength, s.BrainDrainMeltEnabled, s.BrainDrainDisableVisualBlur, s.DualMonitorEnabled) = savedSettings;
            }
            return Task.CompletedTask;
        });

    [Fact]
    public Task DisableBlurRowIsNotSessionLockedAndClearsLivePreview()
        => AvaloniaTestDispatcher.RunAsync(() =>
        {
            ShellTestPlatform.Ensure();
            var s = CoreSettings.Current;
            var was = s.BrainDrainDisableVisualBlur;
            var wasBlur = s.BrainDrainBlurStrength;
            Window? host = null;
            try
            {
                s.BrainDrainBlurStrength = 60;
                s.BrainDrainDisableVisualBlur = false;
                var card = new BrainDrainFeatureControl();
                host = new Window { Content = card };
                host.Show();
                Dispatcher.UIThread.RunJobs();

                var chk = card.FindControl<CheckBox>("ChkDisableBlur")!;
                Assert.False(SessionLock.GetOwned(chk));
                Assert.False(chk.IsChecked);

                using var scene = new BrainDrainPreviewScene(() => s, () => MotionLevel.Full, () => false, () => false);
                scene.Layout(new SkiaSharp.SKRect(0, 0, 300, 200), new SkiaSharp.SKRect(0, 0, 300, 200));
                scene.Tick(2.0);
                Assert.True(scene.VeilOpacity > 0.1);

                chk.IsChecked = true;
                Assert.True(s.BrainDrainDisableVisualBlur);
                Assert.Equal(0, scene.VeilOpacity);

                chk.IsChecked = false;
                Assert.False(s.BrainDrainDisableVisualBlur);
                Assert.True(scene.VeilOpacity > 0.1);
            }
            finally
            {
                host?.Close();
                s.BrainDrainDisableVisualBlur = was;
                s.BrainDrainBlurStrength = wasBlur;
            }
            return Task.CompletedTask;
        });

    private sealed class FakeFrameSource : IDesktopFrameSource
    {
        public string Name => "fake-portal";
        public bool Usable { get; set; } = true;
        public bool Pending => false;
        public BrainDrainCapturePump.Frame? Capture(PixelRect monitor, int downscale) => null;
        public void Shown(PixelRect monitor, BrainDrainCapturePump.Frame blurred) { }
    }
}
