using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Features;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services.Compositor;
using ConditioningControlPanel.Services.Flash;
using Xunit;

namespace CCP.Avalonia.Tests;

// WPF FlashService.cs:1697 (compositor first), :2485 SpawnLayerVisual, FlashLayer.cs:395-470 (backing, corners).
[Collection(RunsAloneCollection.Name)]
public sealed class FlashSharedStageTests
{
    private sealed class Timer : IDisposable
    {
        public TimeSpan At; public Action Fire = () => { }; public bool Disposed;
        public void Dispose() => Disposed = true;
    }

    // FlashOverlay.Clock follows the fake timers, so the ramp's dt is the simulated frame time.
    private sealed class StageClock : TimeProvider
    {
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => _now.Ticks;
    }

    private static Bitmap Picture() => new(global::ConditioningControlPanel.Avalonia.Helpers.ShippedAsset.Open("features/flash.png"));

    /// <summary>Passive settings, a fake stage, recorded timers; restores everything after.</summary>
    private static void WithStage(Action<List<Timer>, Func<Window?>> body, bool stageAvailable = true)
    {
        SubliminalSilentHintTests.EnsureAvalonia();
        var s = CoreSettings.Current;
        var saved = (s.UnifiedOverlayHost, s.FlashSolidMode, s.FlashGlowEnabled, s.FlashGazePopEnabled, s.FlashGazeLingerEnabled,
            s.FlashMotionStyle, s.FlashRoundedCorners, s.FlashClickable, s.FlashOpacity, s.FadeDuration);
        var (configure, timer, present, granted, clock) = (SharedOverlayHost.Configure, FlashOverlay.HostedTimer, FlashOverlay.Present, PrizeOwnership.IsGranted, FlashOverlay.Clock);
        Window? stage = null;
        var timers = new List<Timer>();
        _now = TimeSpan.Zero;
        try
        {
            (s.UnifiedOverlayHost, s.FlashSolidMode, s.FlashGlowEnabled, s.FlashGazePopEnabled, s.FlashGazeLingerEnabled,
                s.FlashMotionStyle, s.FlashRoundedCorners, s.FlashClickable, s.FlashOpacity, s.FadeDuration) = (true, false, false, false, false, FlashMotionStyle.Still, false, false, 60, 100);
            FlashOverlay.Clock = new StageClock();
            SharedOverlayHost.Configure = (w, b) => { stage = w; w.Width = b.Width; w.Height = b.Height; return stageAvailable; };
            FlashOverlay.HostedTimer = (fire, at) => { var t = new Timer { At = _now + at, Fire = fire }; timers.Add(t); return t; };
            FlashOverlay.Present = (_, _, _) => true;
            body(timers, () => stage);
        }
        finally
        {
            FlashOverlay.CloseAll(final: false);
            SubliminalOverlay.CloseAll();
            (s.UnifiedOverlayHost, s.FlashSolidMode, s.FlashGlowEnabled, s.FlashGazePopEnabled, s.FlashGazeLingerEnabled,
                s.FlashMotionStyle, s.FlashRoundedCorners, s.FlashClickable, s.FlashOpacity, s.FadeDuration) = saved;
            (SharedOverlayHost.Configure, FlashOverlay.HostedTimer, FlashOverlay.Present, PrizeOwnership.IsGranted, FlashOverlay.Clock) = (configure, timer, present, granted, clock);
        }
    }

    private static TimeSpan _now;

    // Fires due timers in order, including the ones they schedule (the fade-out after expiry).
    private static void Advance(List<Timer> timers, TimeSpan to)
    {
        while (timers.Where(t => t.At <= to && !t.Disposed).OrderBy(t => t.At).FirstOrDefault() is { } t)
        {
            timers.Remove(t);
            _now = t.At;
            t.Fire();
        }
        _now = to;
    }

    // Alpha and fade match the stage settings (Opacity 60, Fade 100 = 1 s).
    private static bool ShowOne(bool clickable = false, double lifetimeSeconds = 5) =>
        FlashOverlay.Show(Picture(), new PixelRect(100, 100, 400, 300), "sample.png", new Window().Screens.All[0],
            0.6, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(lifetimeSeconds), clickable, ambient: false, hydraGeneration: 0);

    [Fact]
    public void ExpiryBeforeTheFirstVisibleFrameStillReleasesTheSlot() => AvaloniaTestDispatcher.Run(() =>
        WithStage((timers, _) =>
        {
            Assert.True(ShowOne(lifetimeSeconds: 0.001));
            Advance(timers, TimeSpan.FromSeconds(1));
            Assert.Empty(FlashOverlay.Hosted);
        }));

    [Fact]
    public void A_flash_expiring_mid_fade_in_turns_around_and_never_brightens_again() => AvaloniaTestDispatcher.Run(() =>
        WithStage((timers, _) =>
        {
            // WPF Heartbeat_Tick: past ExpiresAt the target is 0, so the ramp reverses from the current alpha.
            Assert.True(ShowOne(lifetimeSeconds: 0.3));
            var item = Assert.Single(FlashOverlay.Hosted).Item;
            Advance(timers, TimeSpan.FromSeconds(0.3));
            var peak = item.Opacity;
            Assert.InRange(peak, 0.2, 0.35);
            for (var t = 0.31; t < 1.5 && FlashOverlay.Hosted.Count > 0; t += 0.01)
            {
                var before = item.Opacity;
                Advance(timers, TimeSpan.FromSeconds(t));
                Assert.True(item.Opacity <= before, $"brightened from {before} to {item.Opacity} at {t:0.00}s");
            }
            Assert.Empty(FlashOverlay.Hosted);
        }));

    [Fact]
    public void Opacity_and_fade_sliders_reach_a_flash_already_on_screen() => AvaloniaTestDispatcher.Run(() =>
        WithStage((timers, _) =>
        {
            // WPF FlashService.cs:3199-3202 reads FlashOpacity and FadeDuration on every heartbeat.
            var s = CoreSettings.Current;
            Assert.True(ShowOne());
            var item = Assert.Single(FlashOverlay.Hosted).Item;
            Advance(timers, TimeSpan.FromSeconds(1));
            Assert.Equal(0.6, item.Opacity, 3);
            s.FlashOpacity = 90;
            Advance(timers, TimeSpan.FromSeconds(2));
            Assert.Equal(0.9, item.Opacity, 3);
            s.FadeDuration = 200; // 2 s: the fade-out from 0.9 now takes 1.8 s
            Advance(timers, TimeSpan.FromSeconds(6));
            Assert.InRange(item.Opacity, 0.35, 0.5); // 0.9 - 1 s / 2 s, give or take a frame
            Assert.Single(FlashOverlay.Hosted);
            Advance(timers, TimeSpan.FromSeconds(9));
            Assert.Empty(FlashOverlay.Hosted);
        }));

    [Fact]
    public void Passive_flash_goes_to_the_stage_under_subliminal_cards_fades_in_and_expires_alone() => AvaloniaTestDispatcher.Run(() =>
        WithStage((timers, stage) =>
        {
            var classic = FlashOverlay.Active.Count;
            Assert.True(ShowOne());
            Assert.Equal(classic, FlashOverlay.Active.Count);
            var flash = Assert.Single(FlashOverlay.Hosted);
            var item = Assert.IsType<Border>(flash.Item);
            var canvas = Assert.IsType<Grid>(stage()!.Content);
            Assert.Same(flash.Root, Assert.Single(canvas.Children));
            Assert.Equal(CompositorLayers.Flash, flash.Root.ZIndex);
            Assert.False(flash.Root.IsHitTestVisible);
            Assert.Equal(0, item.Opacity);
            // The black backing is the item's own background, so it fades with the picture.
            Assert.Equal(Colors.Black, Assert.IsAssignableFrom<ISolidColorBrush>(item.Background).Color);
            Advance(timers, TimeSpan.FromSeconds(1));
            Assert.Equal(0.6, item.Opacity, 3);

            // A subliminal card shares the stage and stays above the flash.
            Assert.True(SubliminalOverlay.ShowHosted(new Window().Screens.All[0].Bounds, "TEST", 0.8, TimeSpan.FromSeconds(30), (_, _) => { }));
            Assert.Equal(2, canvas.Children.Count);
            Assert.True(canvas.Children.Single(c => c != flash.Root).ZIndex > flash.Root.ZIndex);

            Advance(timers, TimeSpan.FromSeconds(4.9));
            Assert.Equal(0.6, item.Opacity, 3);
            Advance(timers, TimeSpan.FromSeconds(5.3));
            Assert.InRange(item.Opacity, 0.01, 0.59);
            Advance(timers, TimeSpan.FromSeconds(10));
            Assert.Empty(FlashOverlay.Hosted);
            Assert.DoesNotContain(flash.Root, canvas.Children);
            Assert.True(stage()!.IsVisible); // the subliminal lease still holds the stage
        }));

    [Fact]
    public void A_passive_flash_fades_its_picture_and_black_backing_as_one_layer() => AvaloniaTestDispatcher.Run(() =>
        WithStage((timers, stage) =>
        {
            var screen = new Window().Screens.All[0];
            var rect = new PixelRect(screen.Bounds.X, screen.Bounds.Y, 64, 32);
            var red = new RenderTargetBitmap(new PixelSize(64, 32), new Vector(96, 96));
            using (var dc = red.CreateDrawingContext()) dc.FillRectangle(Brushes.Red, new Rect(0, 0, 64, 32));
            Assert.True(FlashOverlay.ShowHosted(red, rect, screen, TimeSpan.FromSeconds(10)));
            Advance(timers, TimeSpan.FromSeconds(1));
            using var frame = stage()!.CaptureRenderedFrame()!;
            using var pixels = frame.Lock();
            var centre = (uint)System.Runtime.InteropServices.Marshal.ReadInt32(pixels.Address + 16 * pixels.RowBytes + 32 * 4);
            Assert.InRange(centre >> 24, 152u, 154u); // 60% once, not 60% over another 60%
        }));

    [Fact]
    public void Stop_mid_fade_removes_the_flash_cancels_its_timers_and_closes_the_stage() => AvaloniaTestDispatcher.Run(() =>
        WithStage((timers, stage) =>
        {
            Assert.True(ShowOne());
            var item = Assert.Single(FlashOverlay.Hosted).Item;
            Advance(timers, TimeSpan.FromSeconds(0.5));
            Assert.InRange(item.Opacity, 0.01, 0.59);
            var pending = timers.ToArray();
            Assert.NotEmpty(pending);
            FlashOverlay.CloseAll(final: false);
            Assert.Empty(FlashOverlay.Hosted);
            Assert.All(pending, t => Assert.True(t.Disposed));
            Assert.Empty(Assert.IsType<Grid>(stage()!.Content).Children);
            Assert.False(stage()!.IsVisible);
        }));

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void Corners_follow_the_fitted_picture_and_the_grant(bool rounded, bool owned) => AvaloniaTestDispatcher.Run(() =>
        WithStage((_, _) =>
        {
            CoreSettings.Current.FlashRoundedCorners = rounded;
            PrizeOwnership.IsGranted = _ => owned;
            Assert.True(ShowOne());
            var item = Assert.IsType<Border>(Assert.Single(FlashOverlay.Hosted).Item);
            var image = Assert.IsType<Image>(item.Child);
            var fit = Stretch.Uniform.CalculateSize(new Size(item.Width, item.Height), ((Bitmap)image.Source!).Size);
            var r = FlashCorners.Resolve(rounded, owned, false, Math.Min(fit.Width, fit.Height), 1);
            Assert.Equal(r, item.CornerRadius.TopLeft);
            Assert.Equal(rounded && owned, r > 0);
            if (r > 0) Assert.Equal(r, ((RectangleGeometry)image.Clip!).RadiusX);
            else Assert.Null(image.Clip);
        }));

    // CanHost picks the plain picture item; a clickable, gazed, moving or glowing flash keeps its FlashOverlayWindow as a
    // state bag and rides the stage in a slot instead (FlashOverlayWindow.Staged.cs, WPF FlashService.cs:1699-1773).
    [Fact]
    public void Clickable_gazed_moving_or_glowing_flashes_need_the_window_state_bag()
    {
        var s = new AppSettings { UnifiedOverlayHost = true, FlashMotionStyle = FlashMotionStyle.Still };
        bool Host(bool clickable = false, bool glow = false, FlashMotionStyle? inherit = null, bool gaze = false, string path = "a.png") =>
            FlashOverlay.CanHost(s, clickable, glow, inherit, path, gaze);
        Assert.True(Host());
        Assert.False(Host(clickable: true));
        Assert.False(Host(glow: true));
        Assert.False(Host(inherit: FlashMotionStyle.Pendulum));
        Assert.True(s.FlashGazePopEnabled && s.FlashGazeLingerEnabled); // on by default, so only a running tracker counts
        Assert.False(Host(gaze: true));
        s.FlashGazePopEnabled = false;
        Assert.False(Host(gaze: true));
        s.FlashGazeLingerEnabled = false;
        Assert.True(Host(gaze: true));
        s.FlashMotionStyle = FlashMotionStyle.DriftBounce;
        Assert.False(Host());
        s.FlashMotionStyle = FlashMotionStyle.Still; s.UnifiedOverlayHost = false;
        Assert.False(Host());
        s.FlashSolidMode = true; // WPF :1698: solid mode hosts without the compositor
        Assert.True(Host());
    }

    // WPF FlashService.cs:1699-1773: a clickable flash is a FlashLayer item on the host (ZIndex 30), its window never
    // shown; the host takes the press through the layer hook (:2648-2720). Here: a slot on the stage, under the tint,
    // and the stage takes the mouse over the picture only. Panic (CloseAll) clears the slot and the input at once.
    [Fact]
    public void A_clickable_flash_rides_the_stage_and_takes_clicks_over_its_picture_only() => AvaloniaTestDispatcher.Run(() =>
        WithStage((_, stage) =>
        {
            CoreSettings.Current.FlashClickable = true;
            var classic = FlashOverlay.Active.Count;
            Assert.True(ShowOne(clickable: true));
            Assert.Empty(FlashOverlay.Hosted);
            Assert.Equal(classic + 1, FlashOverlay.Active.Count);
            var (w, rect) = FlashOverlay.Active[^1];
            Assert.True(w.Staged);
            Assert.False(((Window)w).IsVisible);   // the state bag never maps a window of its own
            Assert.True(w.IsVisible);
            var st = Assert.IsAssignableFrom<Window>(stage());
            Assert.Same(st, w.StageWindow);
            var canvas = Assert.IsType<Grid>(st.Content);
            var slot = Assert.IsType<StageInputSlot>(Assert.Single(canvas.Children));
            Assert.Same(slot, w.StageSlot);
            Assert.Equal(CompositorLayers.Flash, slot.ZIndex);
            Assert.True(slot.IsHitTestVisible && w.TakesClicks);
            Assert.True(st.IsHitTestVisible);
            var input = Assert.Single(SharedOverlayHost.InputOf(st));
            Assert.Equal(rect.Width, input.Width);
            Assert.Equal(rect.Height, input.Height);
            Assert.True(FlashOverlay.StageInputPumping);

            FlashOverlay.CloseAll(final: false);
            Assert.Empty(canvas.Children);
            Assert.Empty(SharedOverlayHost.InputOf(st));
            Assert.False(st.IsHitTestVisible);
            Assert.False(FlashOverlay.StageInputPumping);
            Assert.False(st.IsVisible);
        }));

    [Theory]
    [InlineData(FlashExitStyle.Pop)]
    [InlineData(FlashExitStyle.Spiral)]
    [InlineData(FlashExitStyle.Melt)]
    [InlineData(FlashExitStyle.Glitch)]
    [InlineData(FlashExitStyle.TvOff)]
    public void A_staged_exit_keeps_the_same_origin_even_before_the_next_layout(FlashExitStyle style) =>
        AvaloniaTestDispatcher.Run(() => WithStage((_, stage) =>
        {
            CoreSettings.Current.FlashClickable = true;
            Assert.True(ShowOne(clickable: true));
            var (w, _) = FlashOverlay.Active[^1];
            var host = Assert.IsAssignableFrom<Window>(stage());
            var slot = Assert.IsType<StageInputSlot>(w.StageSlot);
            host.UpdateLayout();
            Assert.False(slot.ClipToBounds);
            w.SetGazeDwellProgress(0.7);
            w.PoolScale = 0.8;
            w.ApplyPoolScale();
            var card = Assert.IsType<Panel>(Assert.IsType<Panel>(slot.Children[0]).Children[0]);
            var corner = card.TranslatePoint(default, host);
            var before = (w.Position, slot.Width, slot.Height, slot.TranslatePoint(default, host));
            w.BeginExit(FlashExit.Begin(style, MotionLevel.Full, 7));
            Assert.NotNull(w.Exit);
            Assert.False(w.TakesClicks);
            Assert.Equal(before, (w.Position, slot.Width, slot.Height, slot.TranslatePoint(default, host)));
            Assert.Equal(corner, card.TranslatePoint(default, host));
            host.UpdateLayout();
            Assert.Equal(before, (w.Position, slot.Width, slot.Height, slot.TranslatePoint(default, host)));
            Assert.Equal(corner, card.TranslatePoint(default, host));
        }));

    [Fact]
    public void Moving_the_slot_keeps_layout_and_input_in_sync_and_a_raise_keeps_its_visuals() =>
        AvaloniaTestDispatcher.Run(() => WithStage((_, stage) =>
        {
            CoreSettings.Current.FlashClickable = true;
            Assert.True(ShowOne(clickable: true));
            var (w, rect) = FlashOverlay.Active[^1];
            Assert.True(ShowOne(clickable: true));
            var host = Assert.IsAssignableFrom<Window>(stage());
            var canvas = Assert.IsType<Grid>(host.Content);
            var slot = Assert.IsType<StageInputSlot>(w.StageSlot);
            host.UpdateLayout();
            var before = slot.TranslatePoint(default, canvas)!.Value;
            var input = w.StageInputRect(rect)!.Value;
            var detached = false;
            slot.DetachedFromVisualTree += (_, _) => detached = true;
            w.Position = new PixelPoint(w.Position.X + 73, w.Position.Y - 19);
            Assert.True(slot.IsMeasureValid && canvas.IsMeasureValid);
            var after = slot.TranslatePoint(default, canvas)!.Value;
            Assert.Equal(73 / w.DesktopScaling, after.X - before.X, 6);
            Assert.Equal(-19 / w.DesktopScaling, after.Y - before.Y, 6);
            var moved = w.StageInputRect(rect)!.Value;
            Assert.Equal(new PixelPoint(input.X + 73, input.Y - 19), moved.Position);
            w.BringToFront();
            Assert.Same(slot, canvas.Children[^1]);
            Assert.False(detached);
        }));

    [Fact]
    public void A_stationary_pointer_is_checked_again_when_either_stage_owner_moves_or_leaves() =>
        AvaloniaTestDispatcher.Run(() => WithStage((_, _) =>
        {
            var old = (SharedOverlayHost.ApplyInput, SharedOverlayHost.ApplyCursorInput);
            using var lease = SharedOverlayHost.Acquire(new PixelRect(0, 0, 800, 600))!;
            var stage = Assert.IsAssignableFrom<Window>(TopLevel.GetTopLevel(lease.Canvas));
            var flashes = new object();
            var bubbles = new object();
            var rects = new[] { new PixelRect(300, 180, 90, 60) };
            int x = 20;
            var hit = false;
            try
            {
                SharedOverlayHost.ApplyInput = (_, r, n) => hit = Win32Overlay.Hits(r, n, 20, 20);
                SharedOverlayHost.ApplyCursorInput = (_, r, n, test) =>
                    hit = Win32Overlay.Hits(r, n, 20, 20) || test(20, 20);
                SharedOverlayHost.SetInputRects(stage, bubbles, rects, 0, (px, _) => px == x);
                Assert.True(hit);
                x = 100;
                SharedOverlayHost.SetInputRects(stage, flashes, rects, 1);
                Assert.False(hit);
                rects[0] = new PixelRect(10, 10, 50, 50);
                SharedOverlayHost.SetInputRects(stage, flashes, rects, 1);
                Assert.True(hit);
                SharedOverlayHost.SetInputRects(stage, bubbles, rects, 0);
                Assert.True(hit);
                x = 20;
                SharedOverlayHost.SetInputRects(stage, flashes, rects, 0);
                Assert.False(hit);
                Assert.False(stage.IsHitTestVisible);
            }
            finally { (SharedOverlayHost.ApplyInput, SharedOverlayHost.ApplyCursorInput) = old; }
        }));

    // WPF FlashLayer.DrawCredit (FlashLayer.cs:790-805): a compositor flash's "via Scrolller" is bare words in white at
    // 75 % over a dark copy one DIP down and right, 8 DIP from the right edge; the pill is the classic window's
    // (FlashService.cs:2057-2067), which legacy solid mode keeps (WPF !useLayer).
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_staged_scrolller_flash_wears_the_compositor_credit(bool unified) => AvaloniaTestDispatcher.Run(() =>
        WithStage((_, _) =>
        {
            (CoreSettings.Current.UnifiedOverlayHost, CoreSettings.Current.FlashSolidMode) = (unified, !unified);
            Assert.True(FlashOverlay.Show(Picture(), new PixelRect(100, 100, 400, 300), "https://images.scrolller.com/picture.jpg",
                new Window().Screens.All[0], 0.6, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(5), false, ambient: false, hydraGeneration: 0));
            var (w, _) = FlashOverlay.Active[^1];
            Assert.True(w.Staged);
            var mark = Assert.IsType<ConditioningControlPanel.Avalonia.Controls.ScrolllerCreditBadge>(w.CreditMark);
            Assert.True(mark.Shown);
            Assert.Equal(0.75, mark.Opacity);
            Assert.Equal(unified, mark.LayerLook);
            if (!unified)
            {
                Assert.NotNull(mark.Background);
                Assert.Equal(new Thickness(0, 0, 6, 4), mark.Margin);
                return;
            }
            Assert.Null(mark.Background);
            Assert.Equal(new Thickness(0, 0, 7, 3), mark.Margin);
            var words = Assert.IsType<Panel>(mark.Child).Children.OfType<TextBlock>().ToList();
            Assert.Equal(2, words.Count);
            Assert.All(words, t => Assert.Equal("via Scrolller", t.Text));
            Assert.All(words, t => Assert.Equal(11, t.FontSize));
            Assert.Equal(Colors.Black, Assert.IsAssignableFrom<ISolidColorBrush>(words[0].Foreground).Color);
            Assert.Equal(0.8, words[0].Opacity);
            Assert.Equal(new Thickness(1, 1, 0, 0), words[0].Margin);
            Assert.Equal(Colors.White, Assert.IsAssignableFrom<ISolidColorBrush>(words[1].Foreground).Color);
        }));

    // WPF FlashLayer.DrawDodgeRing (FlashLayer.cs:809-823): on a compositor flash Natasha's dial is sized by the picture
    // (radius 6 % of the short side, 12-22 px, stroke 0.24 of it, at least 3), round-capped, its disc 3 px past the ring,
    // centred r + 10 px in from the top-right corner. The classic window keeps WPF's 34 DIP dial.
    [Fact]
    public void A_staged_natasha_flash_wears_the_compositor_dial() => AvaloniaTestDispatcher.Run(() =>
        WithStage((_, _) =>
        {
            Assert.Equal((18.0, 18 * 0.24), FlashOverlayWindow.LayerDialSize(400, 300));
            Assert.Equal((12.0, 3.0), FlashOverlayWindow.LayerDialSize(120, 90));
            Assert.Equal((22.0, 22 * 0.24), FlashOverlayWindow.LayerDialSize(1200, 900));
            CoreSettings.Current.FlashClickable = true;
            Assert.True(ShowOne(clickable: true));
            var (w, _) = FlashOverlay.Active[^1];
            Assert.True(w.Staged && w.OnCompositor);
            w.AttachNatashaRing();
            var ring = Assert.IsAssignableFrom<Panel>(w.NatashaDodgeRing);
            var arc = Assert.Single(ring.Children.OfType<global::Avalonia.Controls.Shapes.Arc>());
            Assert.Equal(PenLineCap.Round, arc.StrokeLineCap);
            var r = (arc.Width - arc.StrokeThickness) / 2;
            Assert.InRange(r, 12, 22);
            Assert.Equal(Math.Max(3, r * 0.24), arc.StrokeThickness, 6);
            Assert.Equal(2 * (r + 3), ring.Width, 6);
            Assert.Equal(new Thickness(7), ring.Margin);
        }));

    // WPF FlashLayer.cs:765-775: on a compositor flash Natasha's cue is a red wash across the picture (peak 0.12, two
    // 90 ms pulses every 2.7 s) and the halo holds still. Gentle Visuals keeps the wash dark (a flicker), stricter here.
    [Fact]
    public void A_staged_natasha_flash_blinks_a_red_wash_across_the_picture() => AvaloniaTestDispatcher.Run(() =>
        WithStage((_, _) =>
        {
            var beat = global::ConditioningControlPanel.Avalonia.Helpers.BeatLoop.Time;
            var gentle = CoreSettings.Current.GentleVisuals;
            try
            {
                global::ConditioningControlPanel.Avalonia.Helpers.BeatLoop.Time = new StageClock();
                CoreSettings.Current.GentleVisuals = false;
                CoreSettings.Current.FlashClickable = true;
                Assert.True(ShowOne(clickable: true));
                var (w, _) = FlashOverlay.Active[^1];
                Assert.True(w.OnCompositor);
                w.IsNatasha = true;
                w.StartLuckyPulse();
                var wash = Assert.IsType<Border>(w.NatashaWash);
                Assert.Equal(Color.FromRgb(0xE0, 0x2A, 0x4A), Assert.IsAssignableFrom<ISolidColorBrush>(wash.Background).Color);
                Assert.False(wash.IsHitTestVisible);
                _now = TimeSpan.FromSeconds(0.045);
                global::ConditioningControlPanel.Avalonia.Helpers.BeatLoop.StepAll();
                Assert.InRange(wash.Opacity, 0.10, 0.12);
                _now = TimeSpan.FromSeconds(1.0);
                global::ConditioningControlPanel.Avalonia.Helpers.BeatLoop.StepAll();
                Assert.Equal(0, wash.Opacity);
                // GentleVisuals reads the live service's settings (CoreSettings.Service), not the fallback.
                var provider = CoreSettings.ServiceProvider;
                var service = new global::ConditioningControlPanel.Services.SettingsService();
                try
                {
                    CoreSettings.ServiceProvider = () => service;
                    service.Current.GentleVisuals = true;
                    _now = TimeSpan.FromSeconds(2.7 + 0.045);
                    global::ConditioningControlPanel.Avalonia.Helpers.BeatLoop.StepAll();
                    Assert.Equal(0, wash.Opacity);
                    service.Current.GentleVisuals = false;
                    _now = TimeSpan.FromSeconds(5.4 + 0.045);
                    global::ConditioningControlPanel.Avalonia.Helpers.BeatLoop.StepAll();
                    Assert.InRange(wash.Opacity, 0.10, 0.12);   // the next blink, Gentle off again
                }
                finally { CoreSettings.ServiceProvider = provider; service.SealForReset(); }
                Assert.True(w.Pulsing);   // the wash keeps the beat for the flash's whole life, not the dial's 4 s
            }
            finally
            {
                global::ConditioningControlPanel.Avalonia.Helpers.BeatLoop.Time = beat;
                CoreSettings.Current.GentleVisuals = gentle;
            }
        }));

    /// <summary>Lane y27 proof stills (only with CCP_Y27_PROOF and the private picture kit): a staged Scrolller flash with
    /// a real picture, the compositor look (bare credit, picture-sized dial, the wash at its peak) beside the legacy
    /// solid mode's pill and fixed dial, which is what every staged flash wore before.</summary>
    [Fact]
    public void Proof_stills_of_the_compositor_credit_and_dial() => AvaloniaTestDispatcher.Run(() =>
    {
        var dir = Environment.GetEnvironmentVariable("CCP_Y27_PROOF");
        const string pic = "C:/tc-ad/pics/2026-11-26/stills/BikiniBodies_131968572.jpeg";
        if (string.IsNullOrEmpty(dir) || !System.IO.File.Exists(pic)) return;
        foreach (var unified in new[] { true, false })
            WithStage((timers, _) =>
            {
                (CoreSettings.Current.UnifiedOverlayHost, CoreSettings.Current.FlashSolidMode, CoreSettings.Current.FlashClickable) = (unified, !unified, true);
                Assert.True(FlashOverlay.Show(new Bitmap(pic), new PixelRect(100, 100, 480, 360), "https://images.scrolller.com/picture.jpg",
                    new Window().Screens.All[0], 1.0, TimeSpan.FromSeconds(0.2), TimeSpan.FromSeconds(30), true, ambient: false, hydraGeneration: 0));
                var (w, _) = FlashOverlay.Active[^1];
                w.IsNatasha = true;
                w.AttachNatashaRing();
                w.StartLuckyPulse();
                if (w.NatashaWash is { } wash) wash.Opacity = 0.12;   // the blink's peak
                Advance(timers, TimeSpan.FromSeconds(1));
                var slot = Assert.IsAssignableFrom<Control>(w.StageSlot);
                // The still shows the look, not the fade: the stage is a fake that never maps, so the slot is lit by hand.
                (slot.Opacity, slot.IsVisible) = (1, true);
                slot.Measure(new Size(480, 360));
                slot.Arrange(new Rect(0, 0, 480, 360));
                using var rtb = new RenderTargetBitmap(new PixelSize(480, 360), new Vector(96, 96));
                rtb.Render(slot);
                System.IO.Directory.CreateDirectory(dir);
                rtb.Save(System.IO.Path.Combine(dir, unified ? "flash-compositor-credit-dial-wash.png" : "flash-solid-mode-pill-dial.png"));
            });
    });

    /// <summary>Steps a flash's exit on the fake clock until its own alpha is in the pop's fade, mid-exit.</summary>
    private static FlashExitState PopUntilFading(FlashOverlayWindow w, double below = 0.7)
    {
        var exit = FlashExit.Begin(FlashExitStyle.Pop, MotionLevel.Full, 7);
        w.BeginExit(exit);
        while (FlashExit.Sample(exit).Alpha >= below && !exit.Done) { _now += TimeSpan.FromMilliseconds(16); w.ExitFrame(); }
        Assert.False(exit.Done);
        return exit;
    }

    // WPF FlashLayer.cs:564, 785, 826-842: the sparks are drawn after the item's faded draw, outside its save/restore,
    // each at its own alpha (SparkPink x sp.Alpha), so they never fade with the flash.
    [Fact]
    public void A_staged_pops_sparks_keep_their_own_alpha_outside_the_flash_fade() => AvaloniaTestDispatcher.Run(() =>
        WithStage((timers, _) =>
        {
            CoreSettings.Current.FlashClickable = true;   // a clickable flash is a window of its own on the stage (FlashOverlay.Active)
            Assert.True(ShowOne(clickable: true));
            var (w, _) = FlashOverlay.Active[^1];
            Assert.True(w.OnCompositor);
            var exit = PopUntilFading(w);   // the exit plays from the flash's 60 % opacity (BeginExit syncs it)
            var slot = Assert.IsAssignableFrom<Panel>(w.StageSlot);
            var picture = slot.Children[0];
            Assert.InRange(w.DisplayedAlpha, 0.01, 0.45);
            Assert.Equal(1, slot.Opacity);                          // the slot never fades...
            Assert.Equal(w.DisplayedAlpha, picture.Opacity, 9);     // ...the picture tree does
            Assert.Same(slot, w.Sparks!.Parent);                    // and the sparks sit beside it
            var drawn = 0;
            for (var i = 0; i < w.Sparks.Children.Count; i++)
            {
                if (!w.Sparks.Children[i].IsVisible) continue;
                drawn++;
                Assert.Equal(FlashExit.Spark(exit, i).Alpha, w.Sparks.Children[i].Opacity, 9);
            }
            Assert.True(drawn > 0);
        }));

    /// <summary>Lane y39 proof stills (only with CCP_TEST_EVIDENCE_DIR and the private picture kit): a pop exit mid-way on
    /// a real Scrolller picture, staged (picture faded, sparks at their own alpha) and on a classic window (the window's
    /// compositor alpha applied by hand, as the desktop would).</summary>
    [Fact]
    public void Proof_stills_of_a_pop_exit_mid_way() => AvaloniaTestDispatcher.Run(() =>
    {
        var dir = Environment.GetEnvironmentVariable("CCP_TEST_EVIDENCE_DIR");
        const string pic = "C:/tc-ad/pics/2026-11-26/stills/BikiniBodies_131968572.jpeg";
        if (string.IsNullOrEmpty(dir) || !System.IO.File.Exists(pic)) return;
        foreach (var staged in new[] { true, false })
            WithStage((timers, _) =>
            {
                (CoreSettings.Current.FlashOpacity, CoreSettings.Current.FlashClickable) = (100, true);
                Assert.True(FlashOverlay.Show(new Bitmap(pic), new PixelRect(100, 100, 480, 360), "https://images.scrolller.com/picture.jpg",
                    new Window().Screens.All[0], 1.0, TimeSpan.FromSeconds(0.2), TimeSpan.FromSeconds(30), true, ambient: false, hydraGeneration: 0));
                var (w, _) = FlashOverlay.Active[^1];
                Advance(timers, TimeSpan.FromSeconds(1));
                var exit = PopUntilFading(w, below: 0.97);   // just into the pop's fade, while the sparks are still big
                Control target = staged ? Assert.IsAssignableFrom<Control>(w.StageSlot) : (Control)w.Content!;
                if (staged) target.IsVisible = true;   // the fake stage never maps; the slot is lit by hand
                var size = new Size(w.Width, w.Height);
                target.Measure(size);
                target.Arrange(new Rect(size));
                w.ExitFrame();   // the fake stage laid nothing out before: place the sparks against the laid-out card
                var pad = 0;   // RenderTargetBitmap.Render draws a visual from its own origin, so sparks past the slot edge stay out of the still
                target.Measure(size);
                target.Arrange(new Rect(pad, pad, size.Width, size.Height));
                // No layout manager runs here: lay the moved dots out by hand (an app frame does this itself).
                w.Sparks!.Measure(Size.Infinity);
                w.Sparks.Arrange(w.Sparks.Bounds);
                using var rtb = new RenderTargetBitmap(new PixelSize((int)size.Width + 2 * pad, (int)size.Height + 2 * pad), new Vector(96, 96));
                rtb.Render(target);
                using var encoded = new System.IO.MemoryStream();
                rtb.Save(encoded);
                using var bmp = SkiaSharp.SKBitmap.Decode(encoded.ToArray());
                var windowAlpha = staged ? 1 : w.DisplayedAlpha;   // a classic window's alpha is the compositor's
                using var surface = SkiaSharp.SKSurface.Create(new SkiaSharp.SKImageInfo(bmp.Width, bmp.Height));
                surface.Canvas.Clear(new SkiaSharp.SKColor(0x20, 0x24, 0x30));   // a desktop to see the fade against
                using (var paint = new SkiaSharp.SKPaint { Color = SkiaSharp.SKColors.White.WithAlpha((byte)Math.Round(windowAlpha * 255)) })
                    surface.Canvas.DrawBitmap(bmp, 0, 0, paint);
                // Crop to the sparks' reach around the picture and enlarge 3x, so the few-pixel dots can be judged.
                var notes = new System.Text.StringBuilder($"staged={staged} p={exit.Progress:0.000} flashAlpha={w.DisplayedAlpha:0.000} render={bmp.Width}x{bmp.Height}\n");
                double x0 = double.MaxValue, y0 = double.MaxValue, x1 = 0, y1 = 0;
                for (var i = 0; i < w.Sparks!.Children.Count; i++)
                {
                    var dot = w.Sparks.Children[i];
                    double l = Canvas.GetLeft(dot) + pad, t = Canvas.GetTop(dot) + pad;
                    notes.Append($"spark {i}: visible={dot.IsVisible} at=({l:0.0},{t:0.0}) d={dot.Width:0.00} opacity={dot.Opacity:0.000} own={FlashExit.Spark(exit, i).Alpha:0.000}\n");
                    if (!dot.IsVisible) continue;
                    (x0, y0, x1, y1) = (Math.Min(x0, l), Math.Min(y0, t), Math.Max(x1, l + dot.Width), Math.Max(y1, t + dot.Height));
                }
                var crop = SkiaSharp.SKRectI.Intersect(new SkiaSharp.SKRectI((int)x0 - 30, (int)y0 - 30, (int)x1 + 30, (int)y1 + 30),
                    new SkiaSharp.SKRectI(0, 0, bmp.Width, bmp.Height));
                using var zoomed = SkiaSharp.SKSurface.Create(new SkiaSharp.SKImageInfo(crop.Width * 3, crop.Height * 3));
                using (var full = surface.Snapshot())
                    zoomed.Canvas.DrawImage(full, SkiaSharp.SKRect.Create(crop.Left, crop.Top, crop.Width, crop.Height),
                        SkiaSharp.SKRect.Create(0, 0, crop.Width * 3, crop.Height * 3), new SkiaSharp.SKSamplingOptions(SkiaSharp.SKFilterMode.Nearest));
                System.IO.Directory.CreateDirectory(dir);
                var name = staged ? "flash-pop-exit-staged" : "flash-pop-exit-classic";
                using var png = zoomed.Snapshot().Encode(SkiaSharp.SKEncodedImageFormat.Png, 100);
                System.IO.File.WriteAllBytes(System.IO.Path.Combine(dir, name + ".png"), png.ToArray());
                // The largest spark, 8x: its composited centre pixel against WPF's blend (SparkPink at the spark's own alpha
                // over what lies under it, never multiplied by the flash's fade).
                var big = Enumerable.Range(0, w.Sparks.Children.Count).Where(i => w.Sparks.Children[i].IsVisible && Canvas.GetLeft(w.Sparks.Children[i]) > 0 && Canvas.GetTop(w.Sparks.Children[i]) > 0 && Canvas.GetLeft(w.Sparks.Children[i]) + 10 < w.Width && Canvas.GetTop(w.Sparks.Children[i]) + 10 < w.Height)
                    .OrderByDescending(i => w.Sparks.Children[i].Width).First();
                var dotBig = w.Sparks.Children[big];
                int cx = (int)Math.Round(Canvas.GetLeft(dotBig) + pad + dotBig.Width / 2), cy = (int)Math.Round(Canvas.GetTop(dotBig) + pad + dotBig.Height / 2);
                using (var shot = surface.Snapshot())
                using (var raster = SkiaSharp.SKBitmap.FromImage(shot))
                {
                    var got = raster.GetPixel(cx, cy);
                    var a = FlashExit.Spark(exit, big).Alpha;
                    byte Blend(byte pink, byte under) => (byte)Math.Round(pink * a + under * (1 - a));
                    notes.Append($"largest spark {big} centre ({cx},{cy}): composited {got}, WPF blend over the desktop " +
                        $"#{Blend(0xFF, 0x20):X2}{Blend(0x69, 0x24):X2}{Blend(0xB4, 0x30):X2} (own alpha {a:0.000})\n");
                    // Where the renderer really drew them: pixels that read as a spark over the desktop, at its own alpha
                    // (WPF's look) or at its alpha times the flash's fade (the look this lane removed).
                    var flashFade = FlashExit.Sample(exit).Alpha;
                    byte Faded(byte pink, byte under) => (byte)Math.Round(pink * a * flashFade + under * (1 - a * flashFade));
                    bool Near(SkiaSharp.SKColor c, byte r, byte g, byte b) => Math.Abs(c.Red - r) <= 6 && Math.Abs(c.Green - g) <= 6 && Math.Abs(c.Blue - b) <= 6;
                    int own = 0, faded = 0, ox = -1, oy = -1;
                    for (var y = 0; y < raster.Height; y++)
                        for (var x = 0; x < raster.Width; x++)
                        {
                            var c = raster.GetPixel(x, y);
                            if (Near(c, Blend(0xFF, 0x20), Blend(0x69, 0x24), Blend(0xB4, 0x30))) { own++; if (ox < 0) (ox, oy) = (x, y); }
                            else if (Near(c, Faded(0xFF, 0x20), Faded(0x69, 0x24), Faded(0xB4, 0x30))) faded++;
                        }
                    notes.Append($"spark pixels over the desktop at the spark's own alpha: {own} (first at {ox},{oy}); at alpha x flash fade {flashFade:0.000}: {faded}\n");
                    if (ox >= 0) (cx, cy) = (ox, oy);
                    var near = SkiaSharp.SKRectI.Intersect(new SkiaSharp.SKRectI(cx - 20, cy - 20, cx + 20, cy + 20), new SkiaSharp.SKRectI(0, 0, raster.Width, raster.Height));
                    using var closeUp = SkiaSharp.SKSurface.Create(new SkiaSharp.SKImageInfo(near.Width * 8, near.Height * 8));
                    closeUp.Canvas.DrawImage(shot, SkiaSharp.SKRect.Create(near.Left, near.Top, near.Width, near.Height),
                        SkiaSharp.SKRect.Create(0, 0, near.Width * 8, near.Height * 8), new SkiaSharp.SKSamplingOptions(SkiaSharp.SKFilterMode.Nearest));
                    using var closePng = closeUp.Snapshot().Encode(SkiaSharp.SKEncodedImageFormat.Png, 100);
                    System.IO.File.WriteAllBytes(System.IO.Path.Combine(dir, name + "-spark.png"), closePng.ToArray());
                }
                System.IO.File.WriteAllText(System.IO.Path.Combine(dir, name + ".txt"), notes.ToString());
            }, stageAvailable: staged);
    });

    [Fact]
    public void A_refused_stage_falls_back_to_the_classic_window() => AvaloniaTestDispatcher.Run(() =>
        WithStage((_, stage) =>
        {
            var classic = FlashOverlay.Active.Count;
            Assert.True(ShowOne());
            Assert.NotNull(stage()); // the stage was asked for and refused
            Assert.Empty(FlashOverlay.Hosted);
            Assert.Equal(classic + 1, FlashOverlay.Active.Count);
        }, stageAvailable: false));

    // #1953: only the cards that can actually be dragged across displays need a native window.
    [Theory]
    [InlineData(true, true, true, false, true)]    // single screen
    [InlineData(true, false, true, true, true)]    // drag disabled
    [InlineData(true, true, false, true, true)]    // no motion prize
    [InlineData(false, true, true, true, true)]    // passive
    [InlineData(true, true, true, true, false)]    // legacy Solid is always click-through
    public void Cards_that_cannot_cross_displays_keep_the_shared_stage(bool clickable, bool drag, bool owns, bool multiple, bool unified)
        => AvaloniaTestDispatcher.Run(() => WithStage((_, stage) =>
        {
            var s = CoreSettings.Current;
            var saved = (ScreenList.QueryOverride, s.FlashDraggable);
            try
            {
                var primary = new Window().Screens.All[0];
                var secondary = MakeScreen(new PixelRect(-1280, -100, 1280, 1024));
                ScreenList.QueryOverride = _ => multiple ? new[] { primary, secondary } : new[] { primary };
                PrizeOwnership.IsGranted = id => owns && id == PrizeOwnership.FlashDriftBounce;
                (s.FlashClickable, s.FlashDraggable, s.UnifiedOverlayHost, s.FlashSolidMode) = (clickable, drag, unified, !unified);
                Assert.True(ShowOne(clickable));
                Assert.NotNull(stage());
                if (clickable && unified)
                {
                    var (card, _) = Assert.Single(FlashOverlay.Active);
                    Assert.True(card.Staged && card.TakesClicks);
                }
                else
                {
                    Assert.Single(FlashOverlay.Hosted);
                    Assert.Empty(SharedOverlayHost.InputOf(stage()!));
                }
            }
            finally { (ScreenList.QueryOverride, s.FlashDraggable) = saved; }
        }));

    [Theory]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public void A_draggable_flash_can_cross_and_return_before_the_next_frame(bool unified, bool deck)
        => AvaloniaTestDispatcher.Run(() => WithStage((_, stage) =>
        {
            var s = CoreSettings.Current;
            var saved = (ScreenList.QueryOverride, s.FlashDraggable, s.MotionLevel, FlashOverlay.DeckOn, FlashOverlay.DeckPicture);
            try
            {
                var left = MakeScreen(new PixelRect(-1280, -100, 1280, 1024), scale: 1.5);
                var right = MakeScreen(new PixelRect(0, 0, 2560, 1440));
                ScreenList.QueryOverride = _ => new[] { left, right };
                PrizeOwnership.IsGranted = id => id == PrizeOwnership.FlashDriftBounce;
                (s.FlashClickable, s.FlashDraggable, s.UnifiedOverlayHost, s.MotionLevel) = (true, true, unified, MotionLevel.Off);
                FlashOverlay.DeckOn = () => deck;
                FlashOverlay.DeckPicture = (_, _) => System.Threading.Tasks.Task.FromResult<(Bitmap, string)?>(
                    (new WriteableBitmap(new PixelSize(300, 400), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul), "tall.png"));
                FlashOverlay.Present = (window, rect, clickable) =>
                {
                    Assert.True(clickable);
                    (window.Position, window.Width, window.Height) = (rect.Position, rect.Width, rect.Height);
                    return true;
                };
                Assert.True(FlashOverlay.Show(Picture(), new PixelRect(100, 100, 400, 300), "sample.png", right,
                    0.6, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(5), true, ambient: false, hydraGeneration: 0));
                var (w, _) = Assert.Single(FlashOverlay.Active);
                Assert.Null(stage());
                Assert.False(w.Staged);
                Assert.True(((Window)w).IsVisible && w.TakesClicks);
                Assert.Equal(deck, w.Deck != null);
                w.UpdateLayout();

                void DragTo(Screen destination, int x)
                {
                    var grab = new Point(w.GlowPadPx + 80, w.GlowPadPx + 60);
                    w.MouseDown(grab, MouseButton.Left);
                    w.MouseMove(w.PointToClient(new PixelPoint(x + 150, 300)));
                    _now += TimeSpan.FromMilliseconds(20);
                    FlashOverlay.DriftTick();
                    Assert.Equal(x + 70, w.Position.X + w.GlowPadPx);
                    // The release moves another 70 px with no intervening drift tick.
                    w.MouseUp(w.PointToClient(new PixelPoint(x + 80, 300)), MouseButton.Left);
                    Assert.Same(destination, w.SpawnScreen);
                    Assert.Equal(new PixelRect(x, 240, 400, 300), Assert.Single(FlashOverlay.Active).Rect);
                    Assert.Equal(new PixelPoint(x - w.GlowPadPx, 240 - w.GlowPadPx), w.Position);
                    if (deck) Assert.Equal(destination.Bounds, w.DeckBounds);
                }

                DragTo(left, -800);
                DragTo(right, -80);   // release at x = 0 belongs to the right-hand display
                DragTo(right, 1100);
                if (!deck) return;
                // The next flip still owns its shape after a grab, including the taller face (#1936).
                w.Deck!.BreakAt = 6;
                var center = new Point(w.Width / 2, w.Height / 2);
                w.MouseDown(center, MouseButton.Left);
                w.MouseUp(center, MouseButton.Left);
                for (int i = 0; i < 80; i++)
                {
                    _now += TimeSpan.FromMilliseconds(20);
                    FlashOverlay.DeckTick();
                }
                // Headless posts the window resize to the dispatcher. Let the client area catch up
                // with the added Deck padding before measuring the face in the rendered frame.
                global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                w.UpdateLayout();
                w.InvalidateVisual();
                using var frame = w.CaptureRenderedFrame();
                Assert.Equal("tall.png", w.SourcePath);
                Assert.Equal(new PixelRect(1150, 190, 300, 400), Assert.Single(FlashOverlay.Active).Rect);
                Assert.Equal(400 + 2 * w.GlowPadPx, w.ClientSize.Height);
                Assert.Equal(new Size(300, 400), w.DeckLookBox().Fit.Size);
            }
            finally { (ScreenList.QueryOverride, s.FlashDraggable, s.MotionLevel, FlashOverlay.DeckOn, FlashOverlay.DeckPicture) = saved; }
        }));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Desktop_cards_respect_the_window_budget_and_follow_video_or_round_anchors(bool heldRound)
        => AvaloniaTestDispatcher.Run(() => WithStage((_, stage) =>
        {
            var s = CoreSettings.Current;
            var saved = (ScreenList.QueryOverride, s.FlashDraggable, s.HydraLimit, FlashOverlay.DeckOn,
                SharedOverlayHost.LiveVideos, SharedOverlayHost.HeldRound, SharedOverlayHost.StackBelow);
            var anchor = new Window();
            try
            {
                var primary = new Window().Screens.All[0];
                var secondary = MakeScreen(new PixelRect(-1280, 0, 1280, 1024));
                ScreenList.QueryOverride = _ => new[] { primary, secondary };
                PrizeOwnership.IsGranted = id => id == PrizeOwnership.FlashDriftBounce;
                (s.FlashClickable, s.FlashDraggable, s.HydraLimit) = (true, true, 20);
                FlashOverlay.DeckOn = () => false;
                for (int i = 0; i < 10; i++) Assert.True(ShowOne(clickable: true));
                Assert.Null(stage());
                Assert.Equal(10, FlashOverlay.DesktopDrags.Count);
                Assert.True(ShowOne(clickable: true));
                var overflow = FlashOverlay.Active[^1].Window;
                Assert.True(overflow.Staged && overflow.TakesClicks);
                // A 100 px drag from just inside the edge moves the grab point only two visible pixels.
                // A quick release must still place the card instead of popping or flipping it.
                var motion = FlashOverlay.MotionForDrag(overflow);
                var edge = overflow.StageBounds.X;
                var drag = FlashDrag.Begin(motion, edge + 2, 150, 0);
                Assert.Equal(new PixelPoint(edge, 150), overflow.SampleDrag(drag, new PixelPoint(edge - 98, 150), 100));
                Assert.Equal(100d, drag.MaxTravelPx);
                Assert.Equal(FlashDragOutcome.Place, FlashDrag.Release(motion, 100, MotionLevel.Full));
                FlashOverlay.Active[0].Window.Close();
                Assert.Equal(9, FlashOverlay.DesktopDrags.Count);

                var below = new List<Window>();
                SharedOverlayHost.LiveVideos = () => heldRound ? Array.Empty<Window>() : new[] { anchor };
                SharedOverlayHost.HeldRound = () => heldRound ? new[] { anchor } : Array.Empty<Window>();
                SharedOverlayHost.StackBelow = (w, _) => { below.Add(w); return true; };
                SharedOverlayHost.ReassertVideoOrder();
                Assert.All(FlashOverlay.DesktopDrags, w => Assert.Contains(w, below));
                Assert.True(ShowOne(clickable: true));
                Assert.True(FlashOverlay.Active[^1].Window.Staged);
                var raised = new List<Window>();
                FlashOverlay.RaiseAll(raised.Add);
                SharedOverlayHost.ReassertEffects(() => FlashOverlay.DesktopDrags, raised.Add);
                Assert.Empty(raised);
                FlashOverlay.CloseAll(final: false);
                Assert.Empty(FlashOverlay.DesktopDrags);
            }
            finally
            {
                (ScreenList.QueryOverride, s.FlashDraggable, s.HydraLimit, FlashOverlay.DeckOn,
                    SharedOverlayHost.LiveVideos, SharedOverlayHost.HeldRound, SharedOverlayHost.StackBelow) = saved;
                anchor.Close();
            }
        }));

    // ccp-bugs #2012, #2034: a draggable picture has its own window. It sits directly under the effects and a repeated pass moves nothing.
    [Fact]
    public void Draggable_windows_are_seated_under_the_lowest_effect_and_then_left_alone()
    {
        static IntPtr H(int i) => new(i);
        var order = new List<IntPtr> { H(1), H(90), H(2), H(91), H(50), H(3) };   // 90, 91 effects; 1-3 pictures; 50 another program
        int moves = 0;
        bool Below(IntPtr h, IntPtr above) { moves++; order.Remove(h); order.Insert(order.IndexOf(above) + 1, h); return true; }
        var group = new[] { H(3), H(1), H(2) };
        var above = new[] { H(91), H(90) };
        Assert.True(Win32Overlay.StackGroupUnder(group, above, order.ToList(), Below));
        Assert.Equal(new[] { H(90), H(91), H(1), H(2), H(3), H(50) }, order);
        moves = 0;
        Assert.True(Win32Overlay.StackGroupUnder(group, above, order.ToList(), Below));
        Assert.Equal(0, moves);
        // One picture brought to the front goes over its neighbours and stays under the effects.
        Assert.True(Win32Overlay.StackGroupUnder(new[] { H(3) }, above, order.ToList(), Below));
        Assert.Equal(new[] { H(90), H(91), H(3), H(1), H(2), H(50) }, order);
        Assert.False(Win32Overlay.StackGroupUnder(group, Array.Empty<IntPtr>(), order.ToList(), Below));
        Assert.False(Win32Overlay.StackGroupUnder(group, new[] { H(77) }, order.ToList(), Below));
    }

    [Fact]
    public void A_draggable_flash_leaves_on_the_stage_without_moving_and_is_never_raised_over_an_effect()
        => AvaloniaTestDispatcher.Run(() => WithStage((_, stage) =>
        {
            var s = CoreSettings.Current;
            var saved = (ScreenList.QueryOverride, s.FlashDraggable, s.MotionLevel, FlashOverlay.DeckOn, FlashOverlay.StackUnderEffects);
            try
            {
                var main = MakeScreen(new PixelRect(0, 0, 1920, 1080));
                ScreenList.QueryOverride = _ => new[] { main, MakeScreen(new PixelRect(1920, 0, 1280, 1024)) };
                PrizeOwnership.IsGranted = id => id == PrizeOwnership.FlashDriftBounce;
                (s.FlashClickable, s.FlashDraggable, s.MotionLevel) = (true, true, MotionLevel.Full);
                FlashOverlay.DeckOn = () => false;
                FlashOverlay.Present = (window, rect, _) =>
                {
                    (window.Position, window.Width, window.Height) = (rect.Position, rect.Width, rect.Height);
                    return true;
                };
                Assert.True(FlashOverlay.Show(Picture(), new PixelRect(300, 200, 400, 300), "sample.png", main,
                    0.6, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(5), true, ambient: false, hydraGeneration: 0));
                var (w, _) = Assert.Single(FlashOverlay.Active);
                Assert.False(w.Staged);
                w.UpdateLayout();

                var seated = new List<Window>();
                var raised = new List<Window>();
                FlashOverlay.StackUnderEffects = (group, _) => { seated.AddRange(group); return true; };
                FlashOverlay.RaiseAll(raised.Add);
                Assert.Equal(new Window[] { w }, seated);
                Assert.Empty(raised);
                FlashOverlay.StackUnderEffects = (_, _) => false;   // nothing over it, or no window order here
                FlashOverlay.RaiseAll(raised.Add);
                Assert.Equal(new Window[] { w }, raised);

                var before = ((Window)w).Position;
                w.BeginExit(FlashExit.Begin(FlashExitStyle.Pop, MotionLevel.Full, seed: 7));
                Assert.True(w.Staged);
                Assert.NotNull(stage());
                Assert.Empty(FlashOverlay.DesktopDrags);
                Assert.Equal(before, ((Window)w).Position);   // the window it came from never jumps
            }
            finally
            {
                (ScreenList.QueryOverride, s.FlashDraggable, s.MotionLevel, FlashOverlay.DeckOn, FlashOverlay.StackUnderEffects) = saved;
            }
        }));

    /// <summary>"Keep pictures clear" puts the drain under the pictures: a draggable one is not sunk under it.</summary>
    [Fact]
    public void A_draggable_flash_is_seated_under_the_drain_only_when_the_drain_covers_pictures()
        => AvaloniaTestDispatcher.Run(() => WithStage((_, _) =>
        {
            var hosts = (List<Window>)typeof(BrainDrainOverlay).GetField("Hosts", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!.GetValue(null)!;
            var s = CoreSettings.Current;
            bool clear = s.BrainDrainKeepPicturesClear;
            var drain = new Window();
            hosts.Add(drain);
            try
            {
                s.BrainDrainKeepPicturesClear = false;
                Assert.Contains(drain, FlashOverlay.EffectsOverFlashes());
                s.BrainDrainKeepPicturesClear = true;
                Assert.DoesNotContain(drain, FlashOverlay.EffectsOverFlashes());
            }
            finally { hosts.Remove(drain); s.BrainDrainKeepPicturesClear = clear; }
        }));

    /// <summary>The pink filter lies over a flash in both of its places, so a draggable one never goes above it.</summary>
    [Fact]
    public void A_draggable_flash_is_seated_under_the_pink_filter_in_both_of_its_places()
        => AvaloniaTestDispatcher.Run(() => WithStage((_, _) =>
        {
            var tints = (System.Collections.IList)PinkFilterOverlay.Shown;
            var s = CoreSettings.Current;
            bool under = s.PinkFilterUnderEffects;
            var tint = (Window)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(tints.GetType().GetGenericArguments()[0]);
            tints.Add(tint);
            try
            {
                foreach (var place in new[] { false, true })
                {
                    s.PinkFilterUnderEffects = place;
                    Assert.Contains(FlashOverlay.EffectsOverFlashes(), w => ReferenceEquals(w, tint));
                }
            }
            finally { tints.Remove(tint); s.PinkFilterUnderEffects = under; }
        }));

    private static Screen MakeScreen(PixelRect bounds, double scale = 1)
    {
        var screen = (Screen)Activator.CreateInstance(typeof(PlatformScreen), new object[] { new PlatformHandle(new IntPtr(2), "headless-test") })!;
        typeof(Screen).GetProperty(nameof(Screen.Bounds))!.SetValue(screen, bounds);
        typeof(Screen).GetProperty(nameof(Screen.WorkingArea))!.SetValue(screen, bounds);
        typeof(Screen).GetProperty(nameof(Screen.Scaling))!.SetValue(screen, scale);
        return screen;
    }

    // WPF FlashService.cs:342-375: RaiseAllToFront lifts each visible shared host once for non-fading hosted flashes,
    // skips hosts whose flashes are all fading out, and ignores stages that are no longer visible.
    [Fact]
    public void RaiseAll_raises_each_live_hosted_stage_once_and_skips_fading_or_closed_stages() => AvaloniaTestDispatcher.Run(() =>
        WithStage((timers, _) =>
        {
            var stages = new List<Window>();
            var prevConfigure = SharedOverlayHost.Configure;
            SharedOverlayHost.Configure = (w, b) => { stages.Add(w); return prevConfigure(w, b); };
            var primary = new Window().Screens.All[0];
            var secondary = MakeScreen(new PixelRect(primary.Bounds.Right + 100, 0, 800, 600));

            Assert.True(ShowOne(lifetimeSeconds: 0.5));
            Assert.True(ShowOne(lifetimeSeconds: 5));
            Assert.True(FlashOverlay.Show(Picture(), new PixelRect(secondary.Bounds.X + 50, 50, 300, 200),
                "second.png", secondary, 0.6, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(10), false, ambient: false, hydraGeneration: 0));
            Assert.Equal(2, stages.Count);

            var raised = new List<Window>();
            FlashOverlay.RaiseAll(raised.Add);
            Assert.Equal(stages, raised);

            // First flash on primary starts fading out while the second stays live: primary stage still raises once.
            Advance(timers, TimeSpan.FromSeconds(0.6));
            raised.Clear();
            FlashOverlay.RaiseAll(raised.Add);
            Assert.Equal(stages, raised);

            // Both flashes on primary are now fading out (still hosted), while secondary still has a live flash.
            Advance(timers, TimeSpan.FromSeconds(5.2));
            Assert.Equal(2, FlashOverlay.Hosted.Count);
            raised.Clear();
            FlashOverlay.RaiseAll(raised.Add);
            Assert.Same(stages[1], Assert.Single(raised));

            // A closed stage is not raised even while a hosted entry still references it.
            stages[1].Close();
            raised.Clear();
            FlashOverlay.RaiseAll(raised.Add);
            Assert.Empty(raised);
        }));

    // WPF FlashService.cs:357,364: during a mandatory video, RaiseAllToFront skips the unified compositor host (#497)
    // but still raises the legacy solid-mode host.
    [Fact]
    public void RaiseAll_skips_unified_stage_during_mandatory_video_but_still_raises_solid_host() => AvaloniaTestDispatcher.Run(() =>
        WithStage((_, stage) =>
        {
            var s = CoreSettings.Current;
            var (liveVideos, stackBelow) = (SharedOverlayHost.LiveVideos, SharedOverlayHost.StackBelow);
            var video = new Window();
            var live = new Window[] { video };
            try
            {
                SharedOverlayHost.StackBelow = (_, _) => true;
                SharedOverlayHost.LiveVideos = () => live;

                Assert.True(ShowOne());
                var raised = new List<Window>();
                FlashOverlay.RaiseAll(raised.Add);
                Assert.Empty(raised);

                live = Array.Empty<Window>();
                FlashOverlay.RaiseAll(raised.Add);
                Assert.Same(stage(), Assert.Single(raised));

                FlashOverlay.CloseAll(final: false);
                (s.UnifiedOverlayHost, s.FlashSolidMode) = (false, true);
                live = new Window[] { video };
                Assert.True(ShowOne());
                raised.Clear();
                FlashOverlay.RaiseAll(raised.Add);
                Assert.Same(stage(), Assert.Single(raised));
            }
            finally
            {
                (SharedOverlayHost.LiveVideos, SharedOverlayHost.StackBelow) = (liveVideos, stackBelow);
                video.Close();
            }
        }));

    // WPF FlashService.cs:2100: legacy solid-mode flashes sit at ZIndex 1000, below hosted subliminal cards at 1200.
    [Fact]
    public void Legacy_solid_mode_places_hosted_flashes_at_z_index_1000_below_hosted_subliminal_cards() => AvaloniaTestDispatcher.Run(() =>
        WithStage((_, stage) =>
        {
            var s = CoreSettings.Current;
            (s.UnifiedOverlayHost, s.FlashSolidMode) = (false, true);
            Assert.True(ShowOne());
            var root = Assert.Single(FlashOverlay.Hosted).Root;
            Assert.Equal(1000, root.ZIndex);

            Assert.True(SubliminalOverlay.ShowHosted(new Window().Screens.All[0].Bounds, "TEST", 0.8, TimeSpan.FromSeconds(30), (_, _) => { }));
            var canvas = Assert.IsType<Grid>(stage()!.Content);
            var card = canvas.Children.Single(c => c != root);
            Assert.Equal(1200, card.ZIndex);
            Assert.True(card.ZIndex > root.ZIndex);
        }));
}
