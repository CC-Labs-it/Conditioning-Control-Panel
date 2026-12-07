using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Controls.Fx;
using ConditioningControlPanel.Avalonia.Views.Chaos;
using ConditioningControlPanel.Avalonia.Views.Features;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Chaos;
using ConditioningControlPanel.Services.Compositor;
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

    private static Task RunSharedStageTest(Action<SteppedFrames, List<Window>> body) => AvaloniaTestDispatcher.RunAsync(() =>
    {
        if (Application.Current is null)
            global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp()
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
        var s = CoreSettings.Current;
        var (enabled, unified, configure, composited) = (s.ChaosSkiaFxEnabled, s.UnifiedOverlayHost, SharedOverlayHost.Configure, ChaosSkiaFxOverlay.Composited);
        var frames = new SteppedFrames(); var stages = new List<Window>();
        try
        {
            ChaosSkiaFxOverlay.CloseActive(); SubliminalOverlay.CloseAll();
            s.ChaosSkiaFxEnabled = true; ChaosSkiaFxOverlay.Composited = () => true;
            ChaosSkiaFxOverlay.SkipPlatformChecksForTests = true; ChaosSkiaFxOverlay.FramesForTests = frames;
            SharedOverlayHost.Configure = (w, r) => { stages.Add(w); w.Width = r.Width; w.Height = r.Height; return true; };
            body(frames, stages);
        }
        finally
        {
            ChaosRunHost.ForceShutdown(); ChaosSkiaFxOverlay.CloseActive(); SubliminalOverlay.CloseAll();
            SharedOverlayHost.Configure = configure; ChaosSkiaFxOverlay.Composited = composited;
            ChaosSkiaFxOverlay.SkipPlatformChecksForTests = false;
            ChaosSkiaFxOverlay.FramesForTests = null; ChaosSkiaFxOverlay.AvailableMonitorBoundsForTests = null;
            (s.ChaosSkiaFxEnabled, s.UnifiedOverlayHost) = (enabled, unified);
        }
        return Task.CompletedTask;
    });

    /// <summary>Safety path (chaos-stop-releases-fx-lease): stopping chaos or panic removes the FX child
    /// and disposes its SharedOverlayHost lease without stranding the stage or closing another consumer.</summary>
    [Fact]
    public Task ChaosStopReleasesFxLease() => RunSharedStageTest((frames, stages) =>
    {
        var bounds = new PixelRect(0, 0, 200, 200);
        CoreSettings.Current.UnifiedOverlayHost = true;
        ChaosSkiaFxOverlay.AvailableMonitorBoundsForTests = new[] { bounds };
        ChaosSkiaFxOverlay.Burst(new Point(100, 100), Colors.Cyan);
        var stage = Assert.Single(stages);
        var canvas = Assert.IsType<Grid>(stage.Content);
        var fxChild = Assert.Single(canvas.Children);
        Assert.True(stage.IsVisible && fxChild.IsVisible && !fxChild.IsHitTestVisible);
        Assert.Equal(CompositorLayers.Fx, fxChild.ZIndex);
        Assert.Empty(ChaosSkiaFxOverlay.Active!.Hosts);

        ChaosRunHost.ForceShutdown();
        Assert.Null(ChaosSkiaFxOverlay.Active); Assert.Empty(canvas.Children);
        Assert.False(stage.IsVisible); Assert.Empty(frames.Subs);

        stages.Clear();
        Assert.True(SubliminalOverlay.ShowHosted(bounds, "TEST", 0.8, TimeSpan.FromSeconds(5), (_, _) => { }));
        ChaosSkiaFxOverlay.Burst(new Point(100, 100), Colors.Cyan);
        var shared = Assert.Single(stages);
        var sharedCanvas = Assert.IsType<Grid>(shared.Content);
        Assert.Equal(2, sharedCanvas.Children.Count);
        var fxLayer = Assert.Single(sharedCanvas.Children, c => c.ZIndex == CompositorLayers.Fx);
        var cardLayer = Assert.Single(sharedCanvas.Children, c => c.ZIndex == CompositorLayers.Subliminal);
        Assert.True(fxLayer.ZIndex > cardLayer.ZIndex);

        PanicSurfaces.All.Single(x => x.Id == "chaos-skia-fx").Stop(null);
        Assert.Null(ChaosSkiaFxOverlay.Active); Assert.True(shared.IsVisible);
        Assert.Same(cardLayer, Assert.Single(sharedCanvas.Children));
        SubliminalOverlay.CloseAll();
        Assert.False(shared.IsVisible);
    });

    /// <summary>SharedOverlayHost hosting when UnifiedOverlayHost is on: renders at CompositorLayers.Fx,
    /// falls back when off or refused, handles mid-run flips, idle hide and external stage close.</summary>
    [Fact]
    public Task SharedHostRendersAtFxLayerAndFallsBackWhenUnifiedHostOffOrRefused() => RunSharedStageTest((frames, stages) =>
    {
        var s = CoreSettings.Current;
        var screens = new[] { new PixelRect(0, 0, 200, 200), new PixelRect(200, 0, 200, 200) };
        ChaosSkiaFxOverlay.AvailableMonitorBoundsForTests = screens;

        s.UnifiedOverlayHost = false;
        ChaosSkiaFxOverlay.Burst(new Point(100, 100), Colors.Cyan);
        Assert.Empty(stages); Assert.Equal(2, ChaosSkiaFxOverlay.Active!.Hosts.Count);
        ChaosSkiaFxOverlay.CloseActive();

        s.UnifiedOverlayHost = true;
        var accept = SharedOverlayHost.Configure;
        SharedOverlayHost.Configure = (_, _) => false;
        ChaosSkiaFxOverlay.Burst(new Point(100, 100), Colors.Cyan);
        Assert.Empty(stages); Assert.Equal(2, ChaosSkiaFxOverlay.Active!.Hosts.Count);
        ChaosSkiaFxOverlay.CloseActive();

        SharedOverlayHost.Configure = accept;
        ChaosSkiaFxOverlay.Burst(new Point(100, 100), Colors.Cyan);
        var active = ChaosSkiaFxOverlay.Active!;
        Assert.Empty(active.Hosts); Assert.False(active.IsVisible); Assert.Equal(2, stages.Count);
        var fxSurface = Assert.Single(Assert.IsType<Grid>(stages[0].Content).Children);
        Assert.Equal(CompositorLayers.Fx, fxSurface.ZIndex);
        frames.Step(); AvaloniaHeadlessPlatform.ForceRenderTimerTick(); Dispatcher.UIThread.RunJobs();
        var shot = stages[0].CaptureRenderedFrame()!;
        var px = new byte[4];
        using (var fb = shot.Lock())
            System.Runtime.InteropServices.Marshal.Copy(fb.Address + (shot.PixelSize.Height / 2) * fb.RowBytes + (shot.PixelSize.Width / 2) * 4, px, 0, 4);
        Assert.True(px[3] > 200, $"no sparkle drawn on shared stage: alpha {px[3]}");

        for (int i = 0; i < 60 && active.Fx.ParticleCount > 0; i++) frames.Step();
        frames.Step(5); active.HideTick();
        Assert.False(fxSurface.IsVisible); Assert.True(stages[0].IsVisible);

        ChaosSkiaFxOverlay.ArmCursorGlow(); Assert.True(fxSurface.IsVisible);
        s.UnifiedOverlayHost = false;
        ChaosSkiaFxOverlay.MoveCursorGlowToPx(50, 50);
        Assert.Equal(2, active.Hosts.Count); Assert.All(stages, st => Assert.False(st.IsVisible));
        ChaosSkiaFxOverlay.DisarmCursorGlow(); Assert.False(active.Fx.CursorArmed);
        ChaosSkiaFxOverlay.CloseActive();

        stages.Clear(); s.UnifiedOverlayHost = true;
        ChaosSkiaFxOverlay.AvailableMonitorBoundsForTests = new[] { screens[0] };
        ChaosSkiaFxOverlay.Burst(new Point(100, 100), Colors.Cyan);
        Assert.Single(stages).Close(); Assert.Null(ChaosSkiaFxOverlay.Active);
        ChaosSkiaFxOverlay.Burst(new Point(100, 100), Colors.Cyan);
        Assert.Equal(2, stages.Count); Assert.True(stages[1].IsVisible);
    });

    /// <summary>WPF ChaosSkiaFxOverlay.cs:55-59: EnsureCreated hides a visible legacy window and hides
    /// a visible shared-host FX surface without hiding the shared stage window.</summary>
    [Fact]
    public Task EnsureCreatedHidesVisibleOverlayWithoutDroppingSharedStage() => RunSharedStageTest((_, stages) =>
    {
        var s = CoreSettings.Current;
        ChaosSkiaFxOverlay.AvailableMonitorBoundsForTests = new[] { new PixelRect(0, 0, 200, 200) };

        s.UnifiedOverlayHost = false;
        ChaosSkiaFxOverlay.Burst(new Point(100, 100), Colors.Cyan);
        var legacy = ChaosSkiaFxOverlay.Active!;
        Assert.All(legacy.Hosts, h => Assert.True(h.IsVisible));
        ChaosSkiaFxOverlay.EnsureCreated();
        Assert.Same(legacy, ChaosSkiaFxOverlay.Active);
        Assert.All(legacy.Hosts, h => Assert.False(h.IsVisible));
        ChaosSkiaFxOverlay.CloseActive();

        s.UnifiedOverlayHost = true;
        ChaosSkiaFxOverlay.EnsureCreated();
        var stage = Assert.Single(stages);
        var fxChild = Assert.Single(Assert.IsType<Grid>(stage.Content).Children);
        Assert.True(stage.IsVisible && !fxChild.IsVisible && !ChaosSkiaFxOverlay.Active!.IsRendering);
        Assert.Equal(CompositorLayers.Fx, fxChild.ZIndex);

        ChaosSkiaFxOverlay.Burst(new Point(100, 100), Colors.Cyan);
        Assert.True(fxChild.IsVisible);
        ChaosSkiaFxOverlay.EnsureCreated();
        Assert.False(fxChild.IsVisible); Assert.True(stage.IsVisible);
    });
    /// <summary>A refused second screen releases the first screen's lease before the legacy fallback,
    /// and closing one of two stages keeps the run on the other one.</summary>
    [Fact]
    public Task PartialSharedAcquireReleasesLeaseAndOneStageCloseKeepsTheOther() => RunSharedStageTest((_, stages) =>
    {
        CoreSettings.Current.UnifiedOverlayHost = true;
        ChaosSkiaFxOverlay.AvailableMonitorBoundsForTests = new[] { new PixelRect(0, 0, 200, 200), new PixelRect(200, 0, 200, 200) };
        var accept = SharedOverlayHost.Configure;
        SharedOverlayHost.Configure = (w, r) => r.X == 0 && accept(w, r);
        ChaosSkiaFxOverlay.Burst(new Point(100, 100), Colors.Cyan);
        var first = Assert.Single(stages);
        Assert.False(first.IsVisible); Assert.Empty(Assert.IsType<Grid>(first.Content).Children);
        Assert.Equal(2, ChaosSkiaFxOverlay.Active!.Hosts.Count);
        ChaosSkiaFxOverlay.CloseActive();

        stages.Clear(); SharedOverlayHost.Configure = accept;
        ChaosSkiaFxOverlay.Burst(new Point(100, 100), Colors.Cyan);
        Assert.Equal(2, stages.Count);
        var active = ChaosSkiaFxOverlay.Active!;
        stages[0].Close();
        Assert.Same(active, ChaosSkiaFxOverlay.Active);
        Assert.True(active.IsRendering);
        Assert.Single(Assert.IsType<Grid>(stages[1].Content).Children);
    });

    /// <summary>WPF CompositorLayers.Fx (120) sits over PinkTint (70): while a tint shows over the effects,
    /// the sparkles keep their own window, because a shared stage is put under the tint window.</summary>
    [Fact]
    public Task FxStaysOverPinkTintOffTheSharedStage() => RunSharedStageTest((_, stages) =>
    {
        var s = CoreSettings.Current;
        var saved = (s.PinkFilterEnabled, s.PinkFilterUnderEffects);
        var (skip, query, hold, cfg) = (PinkFilterOverlay.SkipPlatformChecksForTests, ScreenList.QueryOverride, PinkFilterOverlay.PulseHold, PinkFilterOverlay.ConfigureWindowForTests);
        var host = new Window();
        try
        {
            s.UnifiedOverlayHost = true;
            ChaosSkiaFxOverlay.AvailableMonitorBoundsForTests = new[] { new PixelRect(0, 0, 200, 200) };
            PinkFilterOverlay.SkipPlatformChecksForTests = true; PinkFilterOverlay.PulseHold = true;
            PinkFilterOverlay.ConfigureWindowForTests = (_, _) => true; // exercise classic separate TintOverlayWindow fallback
            ScreenList.QueryOverride = _ => new[] { TestScreen() };
            (s.PinkFilterEnabled, s.PinkFilterUnderEffects) = (true, false);
            host.Show(); PinkFilterOverlay.Refresh(host);
            Assert.True(PinkFilterOverlay.IsShowing);
            ChaosSkiaFxOverlay.Burst(new Point(100, 100), Colors.Cyan);
            Assert.Empty(stages); Assert.Single(ChaosSkiaFxOverlay.Active!.Hosts);

            s.PinkFilterUnderEffects = true;
            ChaosSkiaFxOverlay.Burst(new Point(100, 100), Colors.Cyan);
            Assert.Single(stages); Assert.Empty(ChaosSkiaFxOverlay.Active!.Hosts);
        }
        finally
        {
            PinkFilterOverlay.Stop(); host.Close();
            (s.PinkFilterEnabled, s.PinkFilterUnderEffects) = saved;
            (PinkFilterOverlay.SkipPlatformChecksForTests, ScreenList.QueryOverride, PinkFilterOverlay.PulseHold, PinkFilterOverlay.ConfigureWindowForTests) = (skip, query, hold, cfg);
        }
    });

    /// <summary>The tint hosted on the shared stage (the default unified path): the sparkles join that same
    /// stage, ordered over the tint by ZIndex (WPF CompositorLayers.Fx 120 over PinkTint 70).</summary>
    [Fact]
    public Task FxJoinsAHostedTintsStageAboveIt() => RunSharedStageTest((_, stages) =>
    {
        var s = CoreSettings.Current;
        var saved = (s.PinkFilterEnabled, s.PinkFilterUnderEffects);
        var (skip, query, hold) = (PinkFilterOverlay.SkipPlatformChecksForTests, ScreenList.QueryOverride, PinkFilterOverlay.PulseHold);
        var host = new Window();
        try
        {
            s.UnifiedOverlayHost = true;
            ChaosSkiaFxOverlay.AvailableMonitorBoundsForTests = new[] { new PixelRect(0, 0, 800, 600) }; // the tint's monitor
            PinkFilterOverlay.SkipPlatformChecksForTests = true; PinkFilterOverlay.PulseHold = true;
            ScreenList.QueryOverride = _ => new[] { TestScreen() };
            (s.PinkFilterEnabled, s.PinkFilterUnderEffects) = (true, false);
            host.Show(); PinkFilterOverlay.Refresh(host);
            Assert.Empty(PinkFilterOverlay.Shown);
            var tint = Assert.Single(PinkFilterOverlay.HostedShown).Root;
            Assert.Equal(CompositorLayers.PinkTint, tint.ZIndex);

            ChaosSkiaFxOverlay.Burst(new Point(100, 100), Colors.Cyan);
            var stage = Assert.Single(stages);
            Assert.Empty(ChaosSkiaFxOverlay.Active!.Hosts);
            var children = Assert.IsType<Grid>(stage.Content).Children;
            Assert.Contains(tint, children);
            var fx = Assert.Single(children, c => c.ZIndex == CompositorLayers.Fx);
            Assert.True(fx.ZIndex > tint.ZIndex);
        }
        finally
        {
            PinkFilterOverlay.Stop(); host.Close();
            (s.PinkFilterEnabled, s.PinkFilterUnderEffects) = saved;
            (PinkFilterOverlay.SkipPlatformChecksForTests, ScreenList.QueryOverride, PinkFilterOverlay.PulseHold) = (skip, query, hold);
        }
    });

    /// <summary>No compositor: the shared host would refuse too, so no stage window is opened per call.</summary>
    [Fact]
    public Task NoCompositorOpensNoSharedStage() => RunSharedStageTest((_, stages) =>
    {
        CoreSettings.Current.UnifiedOverlayHost = true;
        ChaosSkiaFxOverlay.AvailableMonitorBoundsForTests = new[] { new PixelRect(0, 0, 200, 200) };
        ChaosSkiaFxOverlay.Composited = () => false;
        ChaosSkiaFxOverlay.Burst(new Point(100, 100), Colors.Cyan);
        Assert.Empty(stages); Assert.Null(ChaosSkiaFxOverlay.Active);
    });

    private static global::Avalonia.Platform.Screen TestScreen()
    {
        var s = (global::Avalonia.Platform.Screen)Activator.CreateInstance(typeof(global::Avalonia.Platform.PlatformScreen),
            new object[] { new global::Avalonia.Platform.PlatformHandle(new IntPtr(1), "headless-test") })!;
        typeof(global::Avalonia.Platform.Screen).GetProperty("Scaling")!.SetValue(s, 1.0);
        typeof(global::Avalonia.Platform.Screen).GetProperty("Bounds")!.SetValue(s, new PixelRect(0, 0, 800, 600));
        typeof(global::Avalonia.Platform.Screen).GetProperty("WorkingArea")!.SetValue(s, new PixelRect(0, 0, 800, 600));
        typeof(global::Avalonia.Platform.Screen).GetProperty("IsPrimary")!.SetValue(s, true);
        return s;
    }
}
