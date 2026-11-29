using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Headless;
using Avalonia.Media;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Controls.Fx;
using ConditioningControlPanel.Avalonia.Views.Chaos;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Chaos;
using ConditioningControlPanel.Avalonia.Views.Windows;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>chaos-skia-fx: the stage-wide sparkle window (WPF ChaosSkiaFxOverlay). Refused without a
/// compositor; created and shown on the first effect; draws it; steps the Core field only while it is live
/// and parks the frame loop after 3 idle frames, hiding after the 8 s grace; the switch off creates nothing;
/// the panic surface and the run host's shutdown close it.</summary>
public sealed class ChaosSkiaFxOverlayTests
{
    private sealed class SteppedFrames : IFrameSource
    {
        public readonly List<Action<TimeSpan>> Subs = new();
        public TimeSpan Now;
        public void Subscribe(Action<TimeSpan> f) { if (!Subs.Contains(f)) Subs.Add(f); }
        public void Unsubscribe(Action<TimeSpan> f) => Subs.Remove(f);
        public void Step(int frames = 1)
        {
            for (int i = 0; i < frames; i++)
            {
                Now += TimeSpan.FromSeconds(1 / 60.0);
                foreach (var s in Subs.ToArray()) s(Now);
            }
        }
    }

    [Fact]
    public void WorldFieldCrossesNegativeOriginMonitorsAtDifferentScales()
    {
        var fx = new ConditioningControlPanel.Services.Compositor.ChaosFxLayer(() => { });
        fx.ArmCursor();
        fx.MoveCursor(-2, -40);
        using var left = SkiaSharp.SKSurface.Create(new SkiaSharp.SKImageInfo(100, 100));
        using var right = SkiaSharp.SKSurface.Create(new SkiaSharp.SKImageInfo(200, 200));
        ChaosSkiaFxOverlay.RenderMonitor(left.Canvas, fx, new PixelRect(-200, -140, 200, 200), new Size(100, 100));
        ChaosSkiaFxOverlay.RenderMonitor(right.Canvas, fx, new PixelRect(0, -140, 200, 200), new Size(200, 200));
        using var li = left.Snapshot();
        using var ri = right.Snapshot();
        using var lb = SkiaSharp.SKBitmap.FromImage(li);
        using var rb = SkiaSharp.SKBitmap.FromImage(ri);
        Assert.True(lb.GetPixel(99, 50).Alpha > 0);
        Assert.True(rb.GetPixel(1, 100).Alpha > 0);
        Assert.Equal(0, lb.GetPixel(5, 5).Alpha);
        Assert.Equal(0, rb.GetPixel(190, 5).Alpha);

        fx.MoveCursor(40, -40);
        right.Canvas.Clear();
        ChaosSkiaFxOverlay.RenderMonitor(right.Canvas, fx, new PixelRect(0, -140, 200, 200), new Size(200, 200));
        using var moved = right.Snapshot();
        using var mb = SkiaSharp.SKBitmap.FromImage(moved);
        Assert.True(mb.GetPixel(40, 100).Alpha > 0);
        Assert.Equal(0, mb.GetPixel(190, 5).Alpha);
    }

    [Fact]
    public Task MultipleHostsShareOneFieldAndCloseTogether() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        if (Application.Current is null)
            global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp()
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
        var enabled = CoreSettings.Current.ChaosSkiaFxEnabled;
        var composited = ChaosSkiaFxOverlay.Composited;
        var frames = new SteppedFrames();
        try
        {
            ChaosSkiaFxOverlay.CloseActive();
            CoreSettings.Current.ChaosSkiaFxEnabled = true;
            ChaosSkiaFxOverlay.Composited = () => true;
            ChaosSkiaFxOverlay.SkipPlatformChecksForTests = true;
            ChaosSkiaFxOverlay.FramesForTests = frames;
            ChaosSkiaFxOverlay.AvailableMonitorBoundsForTests = new[] { new PixelRect(-200, -140, 200, 200), new PixelRect(0, -140, 200, 200) };
            ChaosSkiaFxOverlay.Burst(new Point(-2, -40), Colors.Cyan);
            var owner = ChaosSkiaFxOverlay.Active!;
            Assert.Equal(2, owner.Hosts.Count);
            var hosts = owner.Hosts.ToArray();
            Assert.All(hosts, host =>
            {
                Assert.Same(owner.Fx, host.Fx);
                Assert.True(host.IsVisible);
                Assert.False(host.IsHitTestVisible);
                Assert.False(host.Focusable);
            });
            Assert.Single(frames.Subs);
            ChaosSkiaFxOverlay.CloseActive();
            Assert.Null(ChaosSkiaFxOverlay.Active);
            Assert.All(hosts, host => Assert.False(host.IsVisible));
            Assert.Empty(frames.Subs);
        }
        finally
        {
            ChaosSkiaFxOverlay.CloseActive();
            CoreSettings.Current.ChaosSkiaFxEnabled = enabled;
            ChaosSkiaFxOverlay.Composited = composited;
            ChaosSkiaFxOverlay.SkipPlatformChecksForTests = false;
            ChaosSkiaFxOverlay.FramesForTests = null;
            ChaosSkiaFxOverlay.AvailableMonitorBoundsForTests = null;
        }
        return Task.CompletedTask;
    });

    [Fact]
    public Task SecondaryPopHasHostWhenDualMonitorIsOff() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        if (Application.Current is null)
            global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp()
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
        var settings = CoreSettings.Current;
        var enabled = settings.ChaosSkiaFxEnabled;
        var dual = settings.DualMonitorEnabled;
        var composited = ChaosSkiaFxOverlay.Composited;
        var held = BubbleOverlay.Field.HoldChaos;
        try
        {
            ChaosSkiaFxOverlay.CloseActive();
            settings.ChaosSkiaFxEnabled = true;
            settings.DualMonitorEnabled = false;
            BubbleOverlay.Field.HoldChaos = false;
            ChaosSkiaFxOverlay.Composited = () => true;
            ChaosSkiaFxOverlay.SkipPlatformChecksForTests = true;
            ChaosSkiaFxOverlay.FramesForTests = new SteppedFrames();
            ChaosSkiaFxOverlay.AvailableMonitorBoundsForTests = new[] { new PixelRect(0, 0, 200, 200), new PixelRect(200, 0, 200, 200) };
            BubbleOverlay.PopChaos(new AmbientBubble { X = 250, Y = 50, Size = 100,
                Spec = new EffectBubbleSpec { Tint = 0xFFFF0000 } });
            var owner = ChaosSkiaFxOverlay.Active!;
            Assert.Equal(2, owner.Hosts.Count);
            Assert.Equal(new PixelPoint(200, 0), owner.Hosts[1].Position);
            Assert.True(owner.Hosts[1].IsVisible);
            using var surface = SkiaSharp.SKSurface.Create(new SkiaSharp.SKImageInfo(200, 200));
            ChaosSkiaFxOverlay.RenderMonitor(surface.Canvas, owner.Fx, new PixelRect(200, 0, 200, 200), new Size(200, 200));
            using var image = surface.Snapshot();
            using var bitmap = SkiaSharp.SKBitmap.FromImage(image);
            Assert.True(bitmap.GetPixel(100, 100).Alpha > 200);
        }
        finally
        {
            BubbleOverlay.Field.HoldChaos = held;
            ChaosSkiaFxOverlay.CloseActive();
            settings.ChaosSkiaFxEnabled = enabled;
            settings.DualMonitorEnabled = dual;
            ChaosSkiaFxOverlay.Composited = composited;
            ChaosSkiaFxOverlay.SkipPlatformChecksForTests = false;
            ChaosSkiaFxOverlay.FramesForTests = null;
            ChaosSkiaFxOverlay.AvailableMonitorBoundsForTests = null;
        }
        return Task.CompletedTask;
    });

    [Fact]
    public Task DisplayChangesUpdateHostsScaleAndTeardown() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        if (Application.Current is null)
            global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp()
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
        var enabled = CoreSettings.Current.ChaosSkiaFxEnabled;
        var composited = ChaosSkiaFxOverlay.Composited;
        var frames = new SteppedFrames();
        try
        {
            ChaosSkiaFxOverlay.CloseActive();
            CoreSettings.Current.ChaosSkiaFxEnabled = true;
            ChaosSkiaFxOverlay.Composited = () => true;
            ChaosSkiaFxOverlay.SkipPlatformChecksForTests = true;
            ChaosSkiaFxOverlay.FramesForTests = frames;
            ChaosSkiaFxOverlay.MonitorScaleForTests = 1;
            ChaosSkiaFxOverlay.AvailableMonitorBoundsForTests = new[] { new PixelRect(-200, 0, 200, 200), new PixelRect(0, 0, 200, 200) };
            ChaosSkiaFxOverlay.ArmCursorGlow();
            ChaosSkiaFxOverlay.MoveCursorGlowToPx(150, 150);
            var owner = ChaosSkiaFxOverlay.Active!;
            var fx = owner.Fx;
            Assert.True(owner.ListeningForScreens);
            Assert.Equal(2, owner.Hosts.Count);
            Assert.Single(frames.Subs);

            byte GlowAtDistance()
            {
                using var surface = SkiaSharp.SKSurface.Create(new SkiaSharp.SKImageInfo(400, 300));
                fx.Render(surface.Canvas, new SkiaSharp.SKRectI(0, 0, 400, 300), 1, TimeSpan.Zero);
                using var image = surface.Snapshot();
                using var bitmap = SkiaSharp.SKBitmap.FromImage(image);
                return bitmap.GetPixel(235, 150).Alpha;
            }
            Assert.Equal(0, GlowAtDistance());

            // Rearrange, resize, add a display and change the primary DPI while the field is live.
            ChaosSkiaFxOverlay.MonitorScaleForTests = 2;
            ChaosSkiaFxOverlay.AvailableMonitorBoundsForTests = new[] { new PixelRect(-400, -100, 400, 300), new PixelRect(0, -100, 300, 300), new PixelRect(300, -100, 200, 300) };
            owner.OnScreensChanged(null, EventArgs.Empty);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(3, owner.Hosts.Count);
            Assert.Equal(new PixelPoint(-400, -100), owner.Hosts[0].Position);
            Assert.InRange(Math.Abs(owner.Width * owner.DesktopScaling - 400), 0, 0.01);
            Assert.InRange(Math.Abs(owner.Height * owner.DesktopScaling - 300), 0, 0.01);
            Assert.Equal(new PixelPoint(300, -100), owner.Hosts[2].Position);
            Assert.All(owner.Hosts, host => { Assert.Same(fx, host.Fx); Assert.True(host.IsVisible); Assert.False(host.IsHitTestVisible); });
            Assert.Single(frames.Subs);
            Assert.True(GlowAtDistance() > 0);

            var removed = owner.Hosts.Skip(1).ToArray();
            ChaosSkiaFxOverlay.AvailableMonitorBoundsForTests = new[] { new PixelRect(-500, 20, 300, 250) };
            owner.OnScreensChanged(null, EventArgs.Empty);
            Dispatcher.UIThread.RunJobs();
            Assert.Single(owner.Hosts);
            Assert.Equal(new PixelPoint(-500, 20), owner.Position);
            Assert.All(removed, host => Assert.False(host.IsVisible));

            // A parked field stays hidden when displays change, then shows all new hosts on activity.
            fx.Clear();
            frames.Step(5);
            owner.HideTick();
            Assert.False(owner.IsVisible);
            ChaosSkiaFxOverlay.AvailableMonitorBoundsForTests = new[] { new PixelRect(-500, 20, 300, 250), new PixelRect(-200, 20, 300, 250) };
            owner.OnScreensChanged(null, EventArgs.Empty);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(2, owner.Hosts.Count);
            Assert.All(owner.Hosts, host => Assert.False(host.IsVisible));
            ChaosSkiaFxOverlay.ArmCursorGlow();
            Assert.All(owner.Hosts, host => Assert.True(host.IsVisible));

            owner.OnScreensChanged(null, EventArgs.Empty); // queued callbacks must not revive closed hosts
            var closed = owner.Hosts.ToArray();
            ChaosSkiaFxOverlay.CloseActive();
            Assert.False(owner.ListeningForScreens);
            Dispatcher.UIThread.RunJobs();
            Assert.Null(ChaosSkiaFxOverlay.Active);
            Assert.All(closed, host => Assert.False(host.IsVisible));
            Assert.Empty(frames.Subs);
        }
        finally
        {
            ChaosSkiaFxOverlay.CloseActive();
            CoreSettings.Current.ChaosSkiaFxEnabled = enabled;
            ChaosSkiaFxOverlay.Composited = composited;
            ChaosSkiaFxOverlay.SkipPlatformChecksForTests = false;
            ChaosSkiaFxOverlay.FramesForTests = null;
            ChaosSkiaFxOverlay.AvailableMonitorBoundsForTests = null;
            ChaosSkiaFxOverlay.MonitorScaleForTests = null;
        }
        return Task.CompletedTask;
    });

    [Fact]
    public Task NativeRefusalDoesNotLeakAcrossSnapshots() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        if (Application.Current is null)
            global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp()
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
        var enabled = CoreSettings.Current.ChaosSkiaFxEnabled;
        var composited = ChaosSkiaFxOverlay.Composited;
        var skip = ChaosSkiaFxOverlay.SkipPlatformChecksForTests;
        try
        {
            ChaosSkiaFxOverlay.CloseActive();
            CoreSettings.Current.ChaosSkiaFxEnabled = true;
            // Windows reports DWM composition even for headless windows. Reproduce that on every OS.
            ChaosSkiaFxOverlay.Composited = () => true;
            ChaosSkiaFxOverlay.SkipPlatformChecksForTests = false;
            var snapshot = ProcessStateSnapshot.Take();
            ChaosSkiaFxOverlay.EnsureCreated(); // headless has no native click-through window
            Assert.Null(ChaosSkiaFxOverlay.Active);
            snapshot.Restore(); // equivalent to the next test's starting state
            ChaosSkiaFxOverlay.SkipPlatformChecksForTests = true;
            ChaosSkiaFxOverlay.EnsureCreated();
            Assert.NotNull(ChaosSkiaFxOverlay.Active);
        }
        finally
        {
            ChaosSkiaFxOverlay.CloseActive();
            CoreSettings.Current.ChaosSkiaFxEnabled = enabled;
            ChaosSkiaFxOverlay.Composited = composited;
            ChaosSkiaFxOverlay.SkipPlatformChecksForTests = skip;
        }
        return Task.CompletedTask;
    });

    [Fact]
    public Task SparkleWindowLivesOnlyWhileEffectsAreLiveAndPanicClosesIt() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        if (Application.Current is null)
            global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp()
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
        var s = CoreSettings.Current;
        var savedEnabled = s.ChaosSkiaFxEnabled;
        var composited = ChaosSkiaFxOverlay.Composited;
        var frames = new SteppedFrames();
        try
        {
            ChaosSkiaFxOverlay.CloseActive();
            s.ChaosSkiaFxEnabled = true;

            // No compositor: refused, nothing created (a stage-wide opaque window would lock the desktop).
            ChaosSkiaFxOverlay.Composited = () => false;
            ChaosSkiaFxOverlay.Burst(new Point(400, 300), Colors.Cyan);
            Assert.Null(ChaosSkiaFxOverlay.Active);

            ChaosSkiaFxOverlay.Composited = () => true;
            ChaosSkiaFxOverlay.SkipPlatformChecksForTests = true;
            ChaosSkiaFxOverlay.FramesForTests = frames;

            // The switch off: nothing either.
            s.ChaosSkiaFxEnabled = false;
            ChaosSkiaFxOverlay.Burst(new Point(400, 300), Colors.Cyan);
            Assert.Null(ChaosSkiaFxOverlay.Active);
            s.ChaosSkiaFxEnabled = true;

            ChaosSkiaFxOverlay.Burst(new Point(400, 300), Colors.Cyan);
            var w = ChaosSkiaFxOverlay.Active!;
            Assert.NotNull(w);
            Assert.True(w.Topmost && !w.ShowInTaskbar && !w.ShowActivated && !w.IsHitTestVisible && !w.Focusable);
            Assert.True(w.IsVisible && w.IsRendering);
            Assert.Single(frames.Subs);
            Assert.InRange(w.Fx.ParticleCount, 20, 24);      // WPF burst at scale 1: flash + 12 ring + 7..11 shards

            // It draws: the burst's white-hot core lands where the px point maps into the window.
            frames.Step();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();
            var frame = w.CaptureRenderedFrame()!;
            var k = frame.PixelSize.Width / w.Bounds.Width;   // frame px per DIP
            int x = (int)((400 - w.Position.X) / w.RenderScaling * k), y = (int)((300 - w.Position.Y) / w.RenderScaling * k);
            var px = new byte[4];
            using (var fb = frame.Lock())
                System.Runtime.InteropServices.Marshal.Copy(fb.Address + y * fb.RowBytes + x * 4, px, 0, 4);
            Assert.True(px[3] > 200, $"no sparkle drawn at the burst: alpha {px[3]}");

            // The field dies (shard life is random, 0.30-0.65 s, so a fixed frame count is a flake); the loop
            // renders every frame while particles live, then three idle frames later it parks, the grace is armed.
            for (int i = 0; i < 60 && w.Fx.ParticleCount > 0; i++)
            {
                Assert.True(w.IsRendering);
                frames.Step();
            }
            frames.Step(5);
            Assert.Equal(0, w.Fx.ParticleCount);
            Assert.False(w.IsRendering);
            Assert.Empty(frames.Subs);
            Assert.True(w.IsVisible && w.HidePending);
            w.HideTick();
            Assert.False(w.IsVisible);

            // The next effect shows the same window again and restarts the loop; an armed glow keeps it live.
            ChaosSkiaFxOverlay.ArmCursorGlow();
            ChaosSkiaFxOverlay.MoveCursorGlowToPx(100, 100);
            Assert.Same(w, ChaosSkiaFxOverlay.Active);
            Assert.True(w.IsVisible && w.IsRendering && !w.HidePending);
            frames.Step(300);
            Assert.True(w.IsRendering);
            ChaosSkiaFxOverlay.DisarmCursorGlow();
            frames.Step(60);
            Assert.False(w.IsRendering);

            // Panic: the registered surface closes it.
            ChaosSkiaFxOverlay.Ripple(new Point(200, 200), 300, 800, strong: true);
            Assert.True(w.IsRendering);
            PanicSurfaces.All.Single(x => x.Id == "chaos-skia-fx").Stop(null);
            Assert.Null(ChaosSkiaFxOverlay.Active);
            Assert.False(w.IsVisible);
            Assert.Empty(frames.Subs);

            // The run host's shutdown (panic "chaos", tray, exit) closes it even with no run.
            ChaosSkiaFxOverlay.TrailDot(new Point(200, 200), 0.4);
            Assert.NotNull(ChaosSkiaFxOverlay.Active);
            ChaosRunHost.ForceShutdown();
            Assert.Null(ChaosSkiaFxOverlay.Active);
        }
        finally
        {
            ChaosSkiaFxOverlay.CloseActive();
            ChaosSkiaFxOverlay.Composited = composited;
            ChaosSkiaFxOverlay.SkipPlatformChecksForTests = false;
            ChaosSkiaFxOverlay.FramesForTests = null;
            s.ChaosSkiaFxEnabled = savedEnabled;
        }
        return Task.CompletedTask;
    });

    /// <summary>WPF ChaosModeService EndRun and CleanupAfterRun each close the field: the run's end (recap)
    /// and the recap's dismissal.</summary>
    [Fact]
    public Task RunEndAndRecapDismissCloseTheField() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        if (Application.Current is null)
            global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp()
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
        var s = CoreSettings.Current;
        var savedEnabled = s.ChaosSkiaFxEnabled;
        var composited = ChaosSkiaFxOverlay.Composited;
        try
        {
            s.ChaosSkiaFxEnabled = true;
            ChaosSkiaFxOverlay.Composited = () => true;
            ChaosSkiaFxOverlay.SkipPlatformChecksForTests = true;
            ChaosSkiaFxOverlay.FramesForTests = new SteppedFrames();

            ChaosRunHost.StartRun(new ConditioningControlPanel.Services.Chaos.ChaosRunConfig { DurationSec = 60, WaveCount = 3 });
            var overlay = ChaosRunHost.Overlay!;
            overlay.FinishCountdown();
            var prewarmed = ChaosSkiaFxOverlay.Active;
            Assert.NotNull(prewarmed);
            Assert.False(prewarmed.IsVisible);
            Assert.False(prewarmed.IsRendering);
            Assert.Equal(0, prewarmed.Fx.ParticleCount);
            ChaosSkiaFxOverlay.TrailDot(new Point(200, 200), 0.4);
            Assert.Same(prewarmed, ChaosSkiaFxOverlay.Active);
            ChaosRunHost.RequestStop();                       // EndRun: the recap
            Assert.True(ChaosRunHost.IsActive);
            Assert.Null(ChaosSkiaFxOverlay.Active);

            ChaosSkiaFxOverlay.TrailDot(new Point(200, 200), 0.4);
            Assert.NotNull(ChaosSkiaFxOverlay.Active);
            overlay.Close();                                  // dismiss: OnOverlayClosed -> CleanupAfterRun
            Assert.False(ChaosRunHost.IsActive);
            Assert.Null(ChaosSkiaFxOverlay.Active);
        }
        finally
        {
            ChaosRunHost.ForceShutdown();
            ChaosSkiaFxOverlay.CloseActive();
            ChaosSkiaFxOverlay.Composited = composited;
            ChaosSkiaFxOverlay.SkipPlatformChecksForTests = false;
            ChaosSkiaFxOverlay.FramesForTests = null;
            s.ChaosSkiaFxEnabled = savedEnabled;
        }
        return Task.CompletedTask;
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task ChaosPopEmitsOnceInPayloadOrSnapColour(bool live) => AvaloniaTestDispatcher.RunAsync(() =>
    {
        if (Application.Current is null)
            global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp()
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
        var enabled = CoreSettings.Current.ChaosSkiaFxEnabled;
        var composited = ChaosSkiaFxOverlay.Composited;
        var field = BubbleOverlay.Field;
        var held = field.HoldChaos;
        try
        {
            ChaosSkiaFxOverlay.CloseActive();
            CoreSettings.Current.ChaosSkiaFxEnabled = true;
            ChaosSkiaFxOverlay.Composited = () => true;
            ChaosSkiaFxOverlay.SkipPlatformChecksForTests = true;
            ChaosSkiaFxOverlay.FramesForTests = new SteppedFrames();
            var b = new AmbientBubble
            {
                X = 150, Y = 150, Size = 100,
                Spec = new EffectBubbleSpec
                    { Tint = 0xFFFF0000, IsLive = live }
            };
            field.HoldChaos = true;
            BubbleOverlay.PopChaos(b);
            Assert.Null(ChaosSkiaFxOverlay.Active);
            Assert.False(b.Popping);
            field.HoldChaos = false;
            CoreSettings.Current.ChaosSkiaFxEnabled = false;
            BubbleOverlay.PopChaos(b);
            Assert.Null(ChaosSkiaFxOverlay.Active);
            b.Popping = false;
            CoreSettings.Current.ChaosSkiaFxEnabled = true;
            BubbleOverlay.PopChaos(b);
            var w = ChaosSkiaFxOverlay.Active;
            Assert.NotNull(w);
            var count = w.Fx.ParticleCount;
            Assert.InRange(count, 20, 24);
            using var surface = SkiaSharp.SKSurface.Create(new SkiaSharp.SKImageInfo(400, 400));
            w.Fx.Render(surface.Canvas, new SkiaSharp.SKRectI(0, 0, 400, 400), 1, TimeSpan.Zero);
            using var image = surface.Snapshot();
            using var bitmap = SkiaSharp.SKBitmap.FromImage(image);
            var center = bitmap.GetPixel(200, 200);
            Assert.True(center.Alpha > 200);
            var body = bitmap.GetPixel(225, 200);
            Assert.True(live ? body.Blue > body.Red : body.Red > body.Blue);
            BubbleOverlay.PopChaos(b);
            Assert.Equal(count, w.Fx.ParticleCount); // a duplicate pop must not emit twice
            ChaosSkiaFxOverlay.CloseActive();
            ChaosSkiaFxOverlay.EnsureCreated();
            var idle = ChaosSkiaFxOverlay.Active;
            Assert.NotNull(idle);
            Assert.False(idle.IsVisible);
            Assert.False(idle.IsRendering);
            Assert.Equal(0, idle.Fx.ParticleCount);
        }
        finally
        {
            field.HoldChaos = held;
            ChaosSkiaFxOverlay.CloseActive();
            ChaosSkiaFxOverlay.Composited = composited;
            ChaosSkiaFxOverlay.SkipPlatformChecksForTests = false;
            ChaosSkiaFxOverlay.FramesForTests = null;
            CoreSettings.Current.ChaosSkiaFxEnabled = enabled;
        }
        return Task.CompletedTask;
    });

    [Fact]
    public Task DvdSweepOfLiveBubbleEmitsSnapBurst() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        if (Application.Current is null)
            global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp()
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
        var enabled = CoreSettings.Current.ChaosSkiaFxEnabled;
        var composited = ChaosSkiaFxOverlay.Composited;
        var field = BubbleOverlay.Field;
        var held = field.HoldChaos;
        AmbientBubble? off = null, on = null;
        try
        {
            ChaosSkiaFxOverlay.CloseActive();
            ChaosSkiaFxOverlay.Composited = () => true;
            ChaosSkiaFxOverlay.SkipPlatformChecksForTests = true;
            ChaosSkiaFxOverlay.FramesForTests = new SteppedFrames();
            field.HoldChaos = false;
            AmbientBubble Live() => new() { X = 150, Y = 150, Size = 100, Spec = new EffectBubbleSpec { Tint = 0xFFFF0000, IsLive = true } };
            CoreSettings.Current.ChaosSkiaFxEnabled = false;
            off = Live();
            field.Bubbles.Add(off);
            BubbleOverlay.PopChaosInRect(new Rect(190, 190, 20, 20));
            Assert.True(off.Popping);
            Assert.Null(ChaosSkiaFxOverlay.Active);
            CoreSettings.Current.ChaosSkiaFxEnabled = true;
            on = Live();
            field.Bubbles.Add(on);
            BubbleOverlay.PopChaosInRect(new Rect(190, 190, 20, 20));
            Assert.True(on.Popping);
            var w = ChaosSkiaFxOverlay.Active;
            Assert.NotNull(w);
            var count = w.Fx.ParticleCount;
            Assert.InRange(count, 20, 24);
            using var surface = SkiaSharp.SKSurface.Create(new SkiaSharp.SKImageInfo(400, 400));
            w.Fx.Render(surface.Canvas, new SkiaSharp.SKRectI(0, 0, 400, 400), 1, TimeSpan.Zero);
            using var image = surface.Snapshot();
            using var bitmap = SkiaSharp.SKBitmap.FromImage(image);
            var body = bitmap.GetPixel(225, 200);
            Assert.True(body.Blue > body.Red); // SnapColor, not the red tint
            BubbleOverlay.PopChaosInRect(new Rect(190, 190, 20, 20));
            Assert.Equal(count, w.Fx.ParticleCount);
        }
        finally
        {
            if (off != null) field.Bubbles.Remove(off);
            if (on != null) field.Bubbles.Remove(on);
            field.HoldChaos = held;
            ChaosSkiaFxOverlay.CloseActive();
            ChaosSkiaFxOverlay.Composited = composited;
            ChaosSkiaFxOverlay.SkipPlatformChecksForTests = false;
            ChaosSkiaFxOverlay.FramesForTests = null;
            CoreSettings.Current.ChaosSkiaFxEnabled = enabled;
        }
        return Task.CompletedTask;
    });

    // WPF ChaosModeService.cs:451-452: pre-create classic cursor glow only when rabbit_caller is equipped and Skia FX is off.
    [Fact]
    public Task RabbitCallerPrecreatesClassicHaloOnlyWhenEquippedAndSkiaDisabled() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        if (Application.Current is null)
            global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp()
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
        var s = CoreSettings.Current;
        var savedEnabled = s.ChaosSkiaFxEnabled;
        var savedComposited = ChaosSkiaFxOverlay.Composited;
        var savedSkip = ChaosSkiaFxOverlay.SkipPlatformChecksForTests;
        var savedFrames = ChaosSkiaFxOverlay.FramesForTests;
        var savedRead = ChaosCursorGlowOverlay.ReadPointer;
        var savedClickThrough = ChaosCursorGlowOverlay.MakeClickThrough;
        var savedAim = ChaosRunHost.ReadRabbitAimPointer;
        var savedAudio = CoreAudio.PlayOneShotProvider;
        var savedActiveBoons = ChaosMeta.State.ActiveLifetimeBoons != null ? new HashSet<string>(ChaosMeta.State.ActiveLifetimeBoons) : null;
        var savedBoonLevels = ChaosMeta.State.LifetimeBoonLevels != null ? new Dictionary<string, int>(ChaosMeta.State.LifetimeBoonLevels) : null;
        try
        {
            ChaosRunHost.ForceShutdown();
            ChaosSkiaFxOverlay.Composited = () => true;
            ChaosSkiaFxOverlay.SkipPlatformChecksForTests = true;
            ChaosSkiaFxOverlay.FramesForTests = new SteppedFrames();
            var at = new PixelPoint(300, 240);
            ChaosCursorGlowOverlay.ReadPointer = () => (at, false, false);
            ChaosCursorGlowOverlay.MakeClickThrough = _ => true;
            ChaosRunHost.ReadRabbitAimPointer = () => (at, false, false);
            CoreAudio.PlayOneShotProvider = (_, _, _, _, _) => { };

            // Case 1: rabbit_caller equipped + Skia FX off -> pre-create parked classic halo, reuse on Arm.
            ChaosMeta.State.ActiveLifetimeBoons = new HashSet<string> { "rabbit_caller" };
            ChaosMeta.State.LifetimeBoonLevels = new Dictionary<string, int> { ["rabbit_caller"] = 1 };
            s.ChaosSkiaFxEnabled = false;
            ChaosRunHost.StartRun(new ChaosRunConfig { DurationSec = 60, WaveCount = 3 });
            ChaosRunHost.Overlay!.FinishCountdown();
            ChaosRunHost.StopTimerForTests();
            var precreated = ChaosCursorGlowOverlay.Active;
            Assert.NotNull(precreated);
            Assert.False(precreated.HaloVisible);
            Assert.False(precreated.Tracking);
            Assert.Null(ChaosSkiaFxOverlay.Active);
            ChaosRunHost.State!.ActiveToys.Clear();
            ChaosRunHost.State.ToyPower["rabbit_caller"] = 2;
            ChaosRunHost.State.ActiveToys.Add(new ChaosToyState { Id = "rabbit_caller", KeyLabel = "Q", CooldownSec = 20, Glyph = "R" });
            ChaosRunHost.UseToyById("rabbit_caller");
            Assert.Same(precreated, ChaosCursorGlowOverlay.Active);
            Assert.True(precreated.HaloVisible);
            ChaosRunHost.ForceShutdown();

            // Case 2: rabbit_caller equipped + Skia FX on -> pre-create Skia FX, NOT classic halo.
            s.ChaosSkiaFxEnabled = true;
            ChaosRunHost.StartRun(new ChaosRunConfig { DurationSec = 60, WaveCount = 3 });
            ChaosRunHost.Overlay!.FinishCountdown();
            ChaosRunHost.StopTimerForTests();
            Assert.NotNull(ChaosSkiaFxOverlay.Active);
            Assert.Null(ChaosCursorGlowOverlay.Active);
            ChaosRunHost.ForceShutdown();

            // Case 3: rabbit_caller NOT equipped + Skia FX off -> neither pre-created.
            ChaosMeta.State.ActiveLifetimeBoons = new HashSet<string>();
            ChaosMeta.State.LifetimeBoonLevels = new Dictionary<string, int>();
            s.ChaosSkiaFxEnabled = false;
            ChaosRunHost.StartRun(new ChaosRunConfig { DurationSec = 60, WaveCount = 3 });
            ChaosRunHost.Overlay!.FinishCountdown();
            ChaosRunHost.StopTimerForTests();
            Assert.Null(ChaosCursorGlowOverlay.Active);
            Assert.Null(ChaosSkiaFxOverlay.Active);
        }
        finally
        {
            ChaosRunHost.ForceShutdown();
            ChaosSkiaFxOverlay.CloseActive();
            ChaosCursorGlowOverlay.CloseActive();
            ChaosMeta.State.ActiveLifetimeBoons = savedActiveBoons;
            ChaosMeta.State.LifetimeBoonLevels = savedBoonLevels;
            s.ChaosSkiaFxEnabled = savedEnabled;
            ChaosSkiaFxOverlay.Composited = savedComposited;
            ChaosSkiaFxOverlay.SkipPlatformChecksForTests = savedSkip;
            ChaosSkiaFxOverlay.FramesForTests = savedFrames;
            ChaosCursorGlowOverlay.ReadPointer = savedRead;
            ChaosCursorGlowOverlay.MakeClickThrough = savedClickThrough;
            ChaosRunHost.ReadRabbitAimPointer = savedAim;
            CoreAudio.PlayOneShotProvider = savedAudio;
        }
        return Task.CompletedTask;
    });

    // WPF ChaosModeService.cs:2856, :2873, :2886: Rabbit Caller arms/moves/disarms Skia cursor glow across
    // negative-origin monitors, disarms both paths if Skia FX toggles mid-run, and clears on panic.
    [Fact]
    public Task RabbitCallerRoutesSkiaCursorGlowAcrossNegativeOriginMonitorsAndDisarmsAcrossToggleAndPanic() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        if (Application.Current is null)
            global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp()
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
        var s = CoreSettings.Current;
        var savedEnabled = s.ChaosSkiaFxEnabled;
        var savedComposited = ChaosSkiaFxOverlay.Composited;
        var savedSkip = ChaosSkiaFxOverlay.SkipPlatformChecksForTests;
        var savedFrames = ChaosSkiaFxOverlay.FramesForTests;
        var savedMonitors = ChaosSkiaFxOverlay.AvailableMonitorBoundsForTests;
        var savedRead = ChaosCursorGlowOverlay.ReadPointer;
        var savedClickThrough = ChaosCursorGlowOverlay.MakeClickThrough;
        var savedAim = ChaosRunHost.ReadRabbitAimPointer;
        var savedAudio = CoreAudio.PlayOneShotProvider;
        var frames = new SteppedFrames();
        var at = new PixelPoint(0, 0);
        bool down = false;
        try
        {
            ChaosRunHost.ForceShutdown();
            s.ChaosSkiaFxEnabled = true;
            ChaosSkiaFxOverlay.Composited = () => true;
            ChaosSkiaFxOverlay.SkipPlatformChecksForTests = true;
            ChaosSkiaFxOverlay.FramesForTests = frames;
            ChaosSkiaFxOverlay.AvailableMonitorBoundsForTests = new[]
            {
                new PixelRect(-200, -140, 200, 200),
                new PixelRect(0, -140, 200, 200)
            };
            ChaosCursorGlowOverlay.ReadPointer = () => (at, false, false);
            ChaosCursorGlowOverlay.MakeClickThrough = _ => true;
            ChaosRunHost.ReadRabbitAimPointer = () => (at, down, false);
            CoreAudio.PlayOneShotProvider = (_, _, _, _, _) => { };

            ChaosRunHost.StartRun(new ChaosRunConfig { DurationSec = 60, WaveCount = 3 });
            ChaosRunHost.Overlay!.FinishCountdown();
            ChaosRunHost.StopTimerForTests();
            var state = ChaosRunHost.State!;
            state.ActiveToys.Clear();
            state.ToyPower["rabbit_caller"] = 2;
            var toy = new ChaosToyState { Id = "rabbit_caller", KeyLabel = "Q", CooldownSec = 0, Glyph = "R" };
            state.ActiveToys.Add(toy);

            at = new PixelPoint(-2, -40);
            down = false;
            ChaosRunHost.UseToyById("rabbit_caller");
            var skia = ChaosSkiaFxOverlay.Active;
            Assert.NotNull(skia);
            Assert.True(skia.Fx.CursorArmed);
            Assert.True(skia.IsVisible && skia.IsRendering);
            Assert.Null(ChaosCursorGlowOverlay.Active);

            ChaosRunHost.RabbitAimTick();
            using (var left = SkiaSharp.SKSurface.Create(new SkiaSharp.SKImageInfo(100, 100)))
            using (var right = SkiaSharp.SKSurface.Create(new SkiaSharp.SKImageInfo(200, 200)))
            {
                ChaosSkiaFxOverlay.RenderMonitor(left.Canvas, skia.Fx, new PixelRect(-200, -140, 200, 200), new Size(100, 100));
                ChaosSkiaFxOverlay.RenderMonitor(right.Canvas, skia.Fx, new PixelRect(0, -140, 200, 200), new Size(200, 200));
                using var li = left.Snapshot();
                using var ri = right.Snapshot();
                using var lb = SkiaSharp.SKBitmap.FromImage(li);
                using var rb = SkiaSharp.SKBitmap.FromImage(ri);
                Assert.True(lb.GetPixel(99, 50).Alpha > 0);
                Assert.True(rb.GetPixel(1, 100).Alpha > 0);
            }

            // Mid-run toggle off while armed: summoning must still disarm the Skia cursor glow.
            s.ChaosSkiaFxEnabled = false;
            down = true;
            ChaosRunHost.RabbitAimTick();
            Assert.False(skia.Fx.CursorArmed);
            Assert.Null(ChaosCursorGlowOverlay.Active);

            // Re-arm on Skia path, then panic: must disarm and close both overlays cleanly.
            s.ChaosSkiaFxEnabled = true;
            toy.CooldownRemainingSec = 0;
            down = false;
            ChaosRunHost.UseToyById("rabbit_caller");
            Assert.True(ChaosSkiaFxOverlay.Active!.Fx.CursorArmed);
            PanicSurfaces.StopAll("test");
            Assert.Equal(0, ChaosRunHost.RabbitCallPending);
            Assert.False(ChaosRunHost.RabbitAimRunning);
            Assert.Null(ChaosSkiaFxOverlay.Active);
            Assert.Null(ChaosCursorGlowOverlay.Active);
        }
        finally
        {
            ChaosRunHost.ForceShutdown();
            BubbleOverlay.Field.Bubbles.Clear();
            ChaosSkiaFxOverlay.CloseActive();
            ChaosCursorGlowOverlay.CloseActive();
            s.ChaosSkiaFxEnabled = savedEnabled;
            ChaosSkiaFxOverlay.Composited = savedComposited;
            ChaosSkiaFxOverlay.SkipPlatformChecksForTests = savedSkip;
            ChaosSkiaFxOverlay.FramesForTests = savedFrames;
            ChaosSkiaFxOverlay.AvailableMonitorBoundsForTests = savedMonitors;
            ChaosCursorGlowOverlay.ReadPointer = savedRead;
            ChaosCursorGlowOverlay.MakeClickThrough = savedClickThrough;
            ChaosRunHost.ReadRabbitAimPointer = savedAim;
            CoreAudio.PlayOneShotProvider = savedAudio;
        }
        return Task.CompletedTask;
    });

    // WPF BubbleService.cs:4860-4861: every instant live snap (Aftermath residue, Player Ripple, Freeze Trigger
    // capstone DefuseAllLive) emits the cyan SnapBurst at scale 1.3; held-to-defuse deflates with no burst.
    [Fact]
    public Task InstantSnapsFromResiduePlayerRippleAndDefuseAllLiveEmitSnapBurst() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        if (Application.Current is null)
            global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp()
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
        var s = CoreSettings.Current;
        var savedEnabled = s.ChaosSkiaFxEnabled;
        var savedGentle = s.GentleVisuals;
        var savedComposited = ChaosSkiaFxOverlay.Composited;
        var savedSkip = ChaosSkiaFxOverlay.SkipPlatformChecksForTests;
        var savedFrames = ChaosSkiaFxOverlay.FramesForTests;
        var savedFieldSkip = ChaosFieldFxOverlay.SkipPlatformChecksForTests;
        var savedClock = BubbleOverlay.Field.Clock;
        var savedAudio = CoreAudio.PlayOneShotProvider;
        var t = new DateTime(2026, 11, 29, 12, 0, 0, DateTimeKind.Utc);
        try
        {
            ChaosRunHost.ForceShutdown();
            s.ChaosSkiaFxEnabled = true;
            s.GentleVisuals = false;
            ChaosSkiaFxOverlay.Composited = () => true;
            ChaosSkiaFxOverlay.SkipPlatformChecksForTests = true;
            ChaosSkiaFxOverlay.FramesForTests = new SteppedFrames();
            ChaosFieldFxOverlay.SkipPlatformChecksForTests = true;
            BubbleOverlay.Field.Clock = () => t;
            CoreAudio.PlayOneShotProvider = (_, _, _, _, _) => { };

            BubbleOverlay.BeginChaos(new global::Avalonia.Controls.Border(), _ => { }, _ => { });
            BubbleOverlay.Field.Bubbles.Clear();
            AmbientBubble AddLive(double cx, double cy)
            {
                var b = new AmbientBubble { X = cx - 20, Y = cy - 20, Size = 40, Spec = new EffectBubbleSpec { IsLive = true, FuseMs = 5000 }, FuseTotalMs = 5000, FuseRemainingMs = 5000 };
                BubbleOverlay.Field.Bubbles.Add(b);
                return b;
            }

            // 1. Aftermath residue instant snap emits bolt + SnapBurst.
            var origin = AddLive(100, 100);
            origin.Popping = true;
            BubbleOverlay.AddChaosResidue(origin);
            var residueLive = AddLive(140, 100);
            ChaosSkiaFxOverlay.CloseActive();
            BubbleOverlay.TickChaosResidues();
            Assert.True(residueLive.Popping);
            var w = ChaosSkiaFxOverlay.Active;
            Assert.NotNull(w);
            Assert.Equal(1, w.Fx.BoltCount);
            Assert.InRange(w.Fx.ParticleCount, 20, 25);

            // 2. Player Ripple instant snap adds SnapBurst on top of the 14 strong-ripple motes.
            BubbleOverlay.ClearChaos();
            ChaosSkiaFxOverlay.CloseActive();
            var rippleLive = AddLive(115, 100);
            BubbleOverlay.TriggerPlayerRipple(new Point(100, 100), 300, 500);
            int rippleMotes = ChaosSkiaFxOverlay.Active!.Fx.ParticleCount;
            BubbleOverlay.StepPlayerRipples();
            Assert.True(rippleLive.Popping);
            Assert.InRange(ChaosSkiaFxOverlay.Active!.Fx.ParticleCount - rippleMotes, 20, 25);

            // 3. Freeze Trigger capstone (DefuseAllLive) instant snap emits SnapBurst.
            BubbleOverlay.EndChaos();
            ChaosSkiaFxOverlay.CloseActive();
            ChaosRunHost.StartRun(new ChaosRunConfig { DurationSec = 60, WaveCount = 3 });
            ChaosRunHost.Overlay!.FinishCountdown();
            ChaosRunHost.StopTimerForTests();
            BubbleOverlay.Field.Bubbles.Clear();
            ChaosSkiaFxOverlay.CloseActive();
            var state = ChaosRunHost.State!;
            state.ActiveToys.Clear();
            state.MaxedBoons.Add("freeze_trigger");
            state.ActiveToys.Add(new ChaosToyState { Id = "freeze_trigger", KeyLabel = "F", ChargesLeft = 1, Glyph = "F" });
            var freezeLive = AddLive(200, 200);
            ChaosRunHost.UseToyById("freeze_trigger");
            Assert.True(freezeLive.Popping);
            Assert.NotNull(ChaosSkiaFxOverlay.Active);
            Assert.InRange(ChaosSkiaFxOverlay.Active!.Fx.ParticleCount, 20, 25);

            // 4. Held-to-defuse (channel completion) deflates with NO burst.
            ChaosRunHost.ForceShutdown();
            BubbleOverlay.BeginChaos(new global::Avalonia.Controls.Border(), _ => { }, _ => { });
            BubbleOverlay.Field.Bubbles.Clear();
            ChaosSkiaFxOverlay.CloseActive();
            var heldLive = AddLive(200, 200);
            BubbleOverlay.Field.PressLive(heldLive, canChannel: true, cursorX: 200, cursorY: 200);
            t = t.AddMilliseconds(ChaosTuning.DEFUSE_HOLD_MS + 50);
            BubbleOverlay.Field.Step();
            Assert.True(heldLive.DefusedViaChannel);
            Assert.Null(ChaosSkiaFxOverlay.Active);
        }
        finally
        {
            ChaosRunHost.ForceShutdown();
            BubbleOverlay.EndChaos();
            BubbleOverlay.Field.Bubbles.Clear();
            BubbleOverlay.Field.Clock = savedClock;
            ChaosSkiaFxOverlay.CloseActive();
            ChaosFieldFxOverlay.CloseActive();
            ChaosEStimOverlay.CloseActive();
            s.ChaosSkiaFxEnabled = savedEnabled;
            s.GentleVisuals = savedGentle;
            ChaosSkiaFxOverlay.Composited = savedComposited;
            ChaosSkiaFxOverlay.SkipPlatformChecksForTests = savedSkip;
            ChaosSkiaFxOverlay.FramesForTests = savedFrames;
            ChaosFieldFxOverlay.SkipPlatformChecksForTests = savedFieldSkip;
            CoreAudio.PlayOneShotProvider = savedAudio;
        }
        return Task.CompletedTask;
    });

    // Gentle Visuals: Skia bolts re-jitter every frame (flicker), so Aftermath residue must fall back to
    // ChaosEStimOverlay when GentleVisuals.AllowFlicker is false (matching EStimClick and BodyBuzz).
    [Fact]
    public Task AftermathResidueSkiaBoltRespectsGentleVisualsAllowFlicker() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        if (Application.Current is null)
            global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp()
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
        var savedProvider = CoreSettings.ServiceProvider;
        var service = new SettingsService();
        CoreSettings.ServiceProvider = () => service;
        var s = service.Current;
        var savedComposited = ChaosSkiaFxOverlay.Composited;
        var savedSkip = ChaosSkiaFxOverlay.SkipPlatformChecksForTests;
        var savedFrames = ChaosSkiaFxOverlay.FramesForTests;
        var savedFieldSkip = ChaosFieldFxOverlay.SkipPlatformChecksForTests;
        var savedEStimCanShow = ChaosEStimOverlay.CanShow;
        var savedClock = BubbleOverlay.Field.Clock;
        var savedAudio = CoreAudio.PlayOneShotProvider;
        var t = new DateTime(2026, 11, 29, 12, 0, 0, DateTimeKind.Utc);
        try
        {
            ChaosRunHost.ForceShutdown();
            s.ChaosSkiaFxEnabled = true;
            ChaosSkiaFxOverlay.Composited = () => true;
            ChaosSkiaFxOverlay.SkipPlatformChecksForTests = true;
            ChaosSkiaFxOverlay.FramesForTests = new SteppedFrames();
            ChaosFieldFxOverlay.SkipPlatformChecksForTests = true;
            ChaosEStimOverlay.CanShow = () => false;
            BubbleOverlay.Field.Clock = () => t;
            CoreAudio.PlayOneShotProvider = (_, _, _, _, _) => { };

            BubbleOverlay.BeginChaos(new global::Avalonia.Controls.Border(), _ => { }, _ => { });
            BubbleOverlay.Field.Bubbles.Clear();

            var origin = new AmbientBubble { X = 80, Y = 80, Size = 40, Popping = true, Spec = new EffectBubbleSpec { IsLive = true } };
            BubbleOverlay.AddChaosResidue(origin);

            // Gentle Visuals ON -> no flickering Skia bolt.
            s.GentleVisuals = true;
            ChaosSkiaFxOverlay.CloseActive();
            var gentleVictim = new AmbientBubble { X = 120, Y = 80, Size = 40, Spec = new EffectBubbleSpec() };
            BubbleOverlay.Field.Bubbles.Add(gentleVictim);
            BubbleOverlay.TickChaosResidues();
            Assert.True(gentleVictim.Popping);
            Assert.Equal(0, ChaosSkiaFxOverlay.Active?.Fx.BoltCount ?? 0);

            // Gentle Visuals OFF -> Skia bolt fires.
            s.GentleVisuals = false;
            ChaosSkiaFxOverlay.CloseActive();
            var normalVictim = new AmbientBubble { X = 120, Y = 80, Size = 40, Spec = new EffectBubbleSpec() };
            BubbleOverlay.Field.Bubbles.Add(normalVictim);
            BubbleOverlay.TickChaosResidues();
            Assert.True(normalVictim.Popping);
            Assert.Equal(1, ChaosSkiaFxOverlay.Active!.Fx.BoltCount);
        }
        finally
        {
            BubbleOverlay.EndChaos();
            BubbleOverlay.Field.Bubbles.Clear();
            BubbleOverlay.Field.Clock = savedClock;
            ChaosSkiaFxOverlay.CloseActive();
            ChaosFieldFxOverlay.CloseActive();
            ChaosEStimOverlay.CloseActive();
            CoreSettings.ServiceProvider = savedProvider;
            ChaosSkiaFxOverlay.Composited = savedComposited;
            ChaosSkiaFxOverlay.SkipPlatformChecksForTests = savedSkip;
            ChaosSkiaFxOverlay.FramesForTests = savedFrames;
            ChaosFieldFxOverlay.SkipPlatformChecksForTests = savedFieldSkip;
            ChaosEStimOverlay.CanShow = savedEStimCanShow;
            CoreAudio.PlayOneShotProvider = savedAudio;
        }
        return Task.CompletedTask;
    });
}
