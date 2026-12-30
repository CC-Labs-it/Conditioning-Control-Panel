using System;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Threading;
using Avalonia.VisualTree;
using ConditioningControlPanel.Services.Haptics.Core;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Features;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Flash;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>Click to pop and stay until popped on this head (WPF FlashService OnFlashClicked,
/// BuildExit and FlashStayRule): a press pops a clickable flash with its FlashExit leave, the
/// stay rule sets the 10-minute lifetime and the 40 cap, and Stop closes a flash mid-leave.</summary>
[Collection(RunsAloneCollection.Name)]
public sealed class FlashPopTests
{
    private static void EnsureApp()
    {
        if (Application.Current is null)
            AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>().WithInterFont()
                .With(global::ConditioningControlPanel.Avalonia.Platform.AppFonts.Options())
                .ConfigureFonts(global::ConditioningControlPanel.Avalonia.Platform.AppFonts.Register)
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
    }

    private sealed class SteppedClock : TimeProvider
    {
        public long Now = 1_000_000;
        public override long GetTimestamp() => Now;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
    }

    /// <summary>One shown flash recorded the way Spawn records it, clickable or not.</summary>
    private static FlashOverlayWindow Shown(bool clickable)
    {
        var w = new FlashOverlayWindow();
        if (clickable) w.MakeClickable(() => FlashOverlay.Pop(w));
        FlashOverlay.Active.Add((w, new PixelRect(0, 0, 400, 300)));
        w.Closed += (_, _) => FlashOverlay.Active.RemoveAll(e => e.Window == w);
        w.Show();
        return w;
    }

    private static Task OnUi(Action<AppSettings, SteppedClock> body) => AvaloniaTestDispatcher.RunAsync(() =>
    {
        EnsureApp();
        var s = CoreSettings.Current;
        var (exit, motion, old) = (s.FlashExitStyle, s.MotionLevel, FlashOverlay.Clock);
        var clock = new SteppedClock();
        FlashOverlay.Clock = clock;
        try { body(s, clock); }
        finally
        {
            FlashOverlay.CloseAll(final: false);
            (s.FlashExitStyle, s.MotionLevel, FlashOverlay.Clock) = (exit, motion, old);
        }
        return Task.CompletedTask;
    });

    [Fact]
    public Task A_click_pops_the_flash_with_its_exit_animation_then_closes() => OnUi((s, clock) =>
    {
        s.FlashExitStyle = FlashExitStyle.Pop;
        s.MotionLevel = MotionLevel.Full;
        var w = Shown(clickable: true);
        var closed = false;
        w.Closed += (_, _) => closed = true;

        w.MouseDown(new Point(200, 150), MouseButton.Left);
        Assert.DoesNotContain(FlashOverlay.Active, e => e.Window == w);   // off the cap at once, like WPF
        Assert.Contains(w, FlashOverlay.Exiting);
        Assert.Equal(FlashExitStyle.Pop, w.Exit!.Style);
        Assert.False(closed);

        clock.Now += TimeSpan.TicksPerSecond / 10;   // 0.1 s of a 0.22 s Pop
        w.ExitFrame();
        var scale = ((TransformGroup)w.PictureTransform!).Children.OfType<ScaleTransform>().Single();
        Assert.Equal(FlashExit.Sample(w.Exit).ScaleX, scale.ScaleX, 6);
        Assert.True(scale.ScaleX > 1);   // the swell
        Assert.False(closed);

        clock.Now += TimeSpan.TicksPerSecond;
        w.ExitFrame();
        Assert.True(closed);
        Assert.Empty(FlashOverlay.Exiting);
    });

    [Fact]
    public Task A_right_click_pops_the_flash_even_when_draggable() => OnUi((s, _) =>
    {
        // WPF FlashService.cs:4798-4807: right-click always pops; only the left press may start a drag.
        var (drag, granted) = (s.FlashDraggable, PrizeOwnership.IsGranted);
        s.FlashDraggable = true;
        try
        {
            PrizeOwnership.IsGranted = _ => true;   // owned motion: the only case where a press can drag
            Assert.True(FlashOverlay.OwnsMotion);
            var w = Shown(clickable: true);
            w.MouseDown(new Point(200, 150), MouseButton.Right);
            Assert.DoesNotContain(FlashOverlay.Active, e => e.Window == w);
            Assert.Contains(w, FlashOverlay.Exiting);
        }
        finally { (s.FlashDraggable, PrizeOwnership.IsGranted) = (drag, granted); }
    });

    [Theory]
    [InlineData(MouseButton.Left, 1, 0, false)]
    [InlineData(MouseButton.Right, 0, 1, true)]
    [InlineData(MouseButton.Middle, 0, 0, false)]
    public Task Only_left_and_right_mouse_presses_act_on_a_flash(MouseButton button,
        int expectedTaps, int expectedPops, bool handled) => OnUi((s, _) =>
    {
        var draggable = s.FlashDraggable;
        s.FlashDraggable = false;
        try
        {
            var w = Shown(clickable: false);
            var taps = 0;
            var pops = 0;
            var observed = new System.Collections.Generic.List<bool>();
            w.MakeClickable(() => pops++, () => taps++);
            w.AddHandler(InputElement.PointerPressedEvent, (_, e) => observed.Add(e.Handled),
                RoutingStrategies.Bubble, handledEventsToo: true);

            var point = new Point(200, 150);
            w.MouseDown(point, button);
            w.MouseUp(point, button);

            Assert.Equal((expectedTaps, expectedPops, handled), (taps, pops, Assert.Single(observed)));
        }
        finally { s.FlashDraggable = draggable; }
    });

    [Fact]
    public Task A_shown_flash_buzzes_once_and_a_refused_flash_does_not() => OnUi((s, _) =>
    {
        var hs = new HapticSettings { Enabled = true, FlashDisplayEnabled = true };
        hs.EnsureV2Migrated();
        hs.V2.Provider("lovense").Enabled = false;
        hs.V2.Provider("mock").Enabled = true;
        hs.V2.Rule(HapticEventKind.FlashDecay).Enabled = true;
        using var haptics = new HapticService(hs);
        var posted = new System.Collections.Generic.List<string>();
        haptics.HapticTriggered += (_, label) => posted.Add(label);
        var old = CoreHaptics.Service;
        var present = FlashOverlay.Present;
        try
        {
            CoreHaptics.Service = haptics;
            FlashOverlay.Present = (_, _, _) => true;
            var screen = new Window().Screens.All[0];
            Assert.True(FlashOverlay.Show(new global::Avalonia.Media.Imaging.Bitmap(global::ConditioningControlPanel.Avalonia.Helpers.ShippedAsset.Open("features/flash.png")),
                new PixelRect(100, 100, 200, 200), "shown.png", screen, 1, TimeSpan.Zero,
                TimeSpan.FromSeconds(6), false, false, 0));
            Assert.Single(posted, p => p.StartsWith("Flash", StringComparison.Ordinal));
            FlashOverlay.Present = (_, _, _) => false;
            Assert.False(FlashOverlay.Show(new global::Avalonia.Media.Imaging.Bitmap(global::ConditioningControlPanel.Avalonia.Helpers.ShippedAsset.Open("features/flash.png")),
                new PixelRect(100, 100, 200, 200), "refused.png", screen, 1, TimeSpan.Zero,
                TimeSpan.FromSeconds(6), false, false, 0));
            Assert.Single(posted, p => p.StartsWith("Flash", StringComparison.Ordinal));
        }
        finally
        {
            FlashOverlay.Present = present;
            CoreHaptics.Service = old;
        }
    });

    [Fact]
    public Task A_pop_buzzes_the_flash_click_haptic() => OnUi((s, _) =>
    {
        var hs = new HapticSettings { Enabled = true, FlashClickEnabled = true };
        hs.EnsureV2Migrated();
        hs.V2.Provider("lovense").Enabled = false;
        hs.V2.Provider("mock").Enabled = true;
        hs.V2.Rule(HapticEventKind.FlashClick).Enabled = true;
        var haptics = new HapticService(hs);
        var posted = new System.Collections.Generic.List<string>();
        haptics.HapticTriggered += (_, label) => posted.Add(label);
        var old = CoreHaptics.Service;
        try
        {
            CoreHaptics.Service = haptics;
            s.FlashExitStyle = FlashExitStyle.None;
            Shown(clickable: true).MouseDown(new Point(200, 150), MouseButton.Left);
            Assert.Contains(posted, p => p.StartsWith("Flash Click", StringComparison.Ordinal));
        }
        finally
        {
            CoreHaptics.Service = old;
            haptics.Dispose();
        }
    });

    [Fact]
    public Task A_leaving_flash_grows_its_window_so_the_exit_is_not_clipped_and_the_picture_stays_put() => OnUi((s, _) =>
    {
        s.FlashExitStyle = FlashExitStyle.Spiral;
        s.MotionLevel = MotionLevel.Full;
        var w = Shown(clickable: true);
        w.Position = new PixelPoint(500, 400);
        w.UpdateLayout();
        var picture = w.GetVisualDescendants().OfType<Image>().Single();
        var before = picture.TranslatePoint(new Point(0, 0), w)!.Value + new Point(w.Position.X, w.Position.Y);
        var (size, ww, wh) = (picture.Bounds.Size, w.Bounds.Width, w.Bounds.Height);
        Assert.True(size.Width > 0 && size.Height > 0);

        w.MouseDown(new Point(200, 150), MouseButton.Left);
        w.UpdateLayout();
        var side = Math.Max(size.Width, size.Height) / 2;   // half the picture's longer side round, 1.1x its height below
        Assert.Equal((ww + 2 * side, wh + 2 * side + size.Height * 1.1), (w.Width, w.Height));
        Assert.Equal(size, picture.Bounds.Size);
        var after = picture.TranslatePoint(new Point(0, 0), w)!.Value + new Point(w.Position.X, w.Position.Y);
        Assert.Equal(before, after);
    });

    [Fact]
    public Task Startup_seeding_keeps_remote_and_voice_flashes_point_fired_and_skips_a_full_ambient_tick() => OnUi((s, _) =>
    {
        var (show, ambient, busy, fire, stop) = (CoreFlash.ShowProvider, CoreFlash.AmbientShowProvider, CoreFlash.IsBusyProvider, FlashOverlay.Fire, CoreFlash.StopProvider);
        var (click, stay) = (s.FlashClickable, s.FlashStayUntilPopped);
        var fired = new System.Collections.Generic.List<bool>();
        var host = new Window();
        try
        {
            FlashOverlay.Fire = (_, isAmbient) => fired.Add(isAmbient);
            FlashOverlay.SeedCore(() => host, () => { });
            CoreFlash.ShowProvider!();          // remote trigger_flash, voice flash_once, autonomy
            CoreFlash.AmbientShowProvider!();   // the scheduler tick
            Assert.Equal(new[] { false, true }, fired);

            (s.FlashClickable, s.FlashStayUntilPopped) = (true, true);
            Assert.False(CoreFlash.IsBusyProvider!());
            for (var i = 0; i < FlashStayRule.MaxOnScreen; i++) Shown(clickable: true);
            Assert.True(CoreFlash.IsBusyProvider!());
        }
        finally
        {
            (CoreFlash.ShowProvider, CoreFlash.AmbientShowProvider, CoreFlash.IsBusyProvider, FlashOverlay.Fire, CoreFlash.StopProvider) = (show, ambient, busy, fire, stop);
            (s.FlashClickable, s.FlashStayUntilPopped) = (click, stay);
        }
    });

    [Fact]
    public Task Exit_none_cuts_at_once_and_a_flash_without_click_ignores_the_press() => OnUi((s, _) =>
    {
        s.FlashExitStyle = FlashExitStyle.None;
        var cut = Shown(clickable: true);
        var cutClosed = false;
        cut.Closed += (_, _) => cutClosed = true;
        cut.MouseDown(new Point(200, 150), MouseButton.Left);
        Assert.True(cutClosed);
        Assert.Null(cut.Exit);

        s.FlashExitStyle = FlashExitStyle.Pop;
        var passive = Shown(clickable: false);
        passive.MouseDown(new Point(200, 150), MouseButton.Left);
        Assert.Contains(FlashOverlay.Active, e => e.Window == passive);
        Assert.Null(passive.Exit);
    });

    [Fact]
    public Task Stop_closes_a_flash_that_is_still_leaving() => OnUi((s, _) =>
    {
        s.FlashExitStyle = FlashExitStyle.Melt;
        s.MotionLevel = MotionLevel.Full;
        var w = Shown(clickable: true);
        var closed = false;
        w.Closed += (_, _) => closed = true;
        w.MouseDown(new Point(200, 150), MouseButton.Left);
        Assert.NotNull(w.Exit);

        FlashOverlay.CloseAll(final: false);   // the tray's Stop everything / panic path
        Assert.True(closed);
        Assert.Empty(FlashOverlay.Exiting);
    });

    [Fact]
    public Task The_flash_rack_offers_stay_and_the_leave_picker_greyed_with_click() => OnUi((s, _) =>
    {
        var (click, stay) = (s.FlashClickable, s.FlashStayUntilPopped);
        var host = new global::Avalonia.Controls.Window();
        try
        {
            s.FlashClickable = false;
            s.FlashExitStyle = FlashExitStyle.Spiral;
            var card = new global::ConditioningControlPanel.Avalonia.Views.Features.FlashFeatureControl();
            host.Content = card;
            host.Show();
            var chk = card.FindControl<global::Avalonia.Controls.CheckBox>("ChkStayUntilPopped")!;
            var cmb = card.FindControl<global::Avalonia.Controls.ComboBox>("CmbExit")!;
            Assert.Equal(new[] { FlashExitStyle.Mix, FlashExitStyle.Pop, FlashExitStyle.TvOff, FlashExitStyle.Spiral,
                FlashExitStyle.Melt, FlashExitStyle.Glitch, FlashExitStyle.None },
                cmb.Items.OfType<global::Avalonia.Controls.ComboBoxItem>().Select(i => (FlashExitStyle)i.Tag!));
            Assert.Equal(FlashExitStyle.Spiral, ((global::Avalonia.Controls.ComboBoxItem)cmb.SelectedItem!).Tag);
            Assert.False(chk.IsEffectivelyEnabled);
            Assert.False(cmb.IsEffectivelyEnabled);

            card.FindControl<global::Avalonia.Controls.CheckBox>("ChkClickable")!.IsChecked = true;
            Assert.True(chk.IsEffectivelyEnabled);
            chk.IsChecked = true;
            Assert.True(s.FlashStayUntilPopped);
            cmb.SelectedIndex = 6;
            Assert.Equal(FlashExitStyle.None, s.FlashExitStyle);
        }
        finally
        {
            host.Close();
            (s.FlashClickable, s.FlashStayUntilPopped) = (click, stay);
        }
    });

    [Fact]
    public void Stay_until_popped_sets_the_safety_lifetime_and_cap_for_ambient_clickable_flashes_only()
    {
        var s = new AppSettings { FlashDuration = 5, FlashClickable = true, FlashStayUntilPopped = true };
        Assert.Equal(TimeSpan.FromMinutes(10), FlashOverlay.Lifetime(s, ambient: true, durationMs: null));
        Assert.Equal(40, FlashOverlay.Cap(s, ambient: true));
        // Point-fired (test button, companion command) keeps its authored timing.
        Assert.Equal(TimeSpan.FromSeconds(6), FlashOverlay.Lifetime(s, ambient: false, durationMs: null));
        Assert.Equal(TimeSpan.FromSeconds(3), FlashOverlay.Lifetime(s, ambient: false, durationMs: 2000));
        Assert.Equal(s.HydraLimit, FlashOverlay.Cap(s, ambient: false));
        // A flash nobody can click never stays.
        s.FlashClickable = false;
        Assert.Equal(TimeSpan.FromSeconds(6), FlashOverlay.Lifetime(s, ambient: true, durationMs: null));
        Assert.Equal(s.HydraLimit, FlashOverlay.Cap(s, ambient: true));
    }

    /// <summary>WPF ResolveFlashCap (FlashService.cs:75-76) at the scheduler (:706) and the spawn (:1711): classic
    /// per-flash windows (unified renderer and solid mode off) hold at 10, stay or not; a shared host holds at 30,
    /// or 40 while flashes stay; the player's Max on screen sits under the cap unless the flash stays.</summary>
    [Fact]
    public void Classic_flash_windows_hold_at_ten_and_a_shared_host_at_thirty()
    {
        var s = new AppSettings { FlashClickable = true, FlashStayUntilPopped = true, HydraLimit = 20,
            UnifiedOverlayHost = false, FlashSolidMode = false };
        Assert.Equal(10, FlashOverlay.Cap(s, ambient: true));      // stays, on classic windows: no 40
        s.FlashStayUntilPopped = false;
        Assert.Equal(10, FlashOverlay.Cap(s, ambient: true));      // Max on screen 20 sits over the mode cap
        s.HydraLimit = 4;
        Assert.Equal(4, FlashOverlay.Cap(s, ambient: true));
        s.HydraLimit = 20; s.FlashSolidMode = true;
        Assert.Equal(20, FlashOverlay.Cap(s, ambient: true));      // solid host: 30, under the player's 20
        s.FlashStayUntilPopped = true;
        Assert.Equal(20, FlashOverlay.Cap(s, ambient: true));      // the solid host is click-through, so nothing stays
        s.UnifiedOverlayHost = true;
        Assert.Equal(40, FlashOverlay.Cap(s, ambient: true));
    }

    [Fact]
    public Task A_full_screen_of_staying_flashes_skips_the_ambient_tick() => OnUi((_, _) =>
    {
        var s = new AppSettings { FlashClickable = true, FlashStayUntilPopped = true };
        var windows = Enumerable.Range(0, FlashStayRule.MaxOnScreen - 1).Select(_ => Shown(clickable: true)).ToList();
        Assert.False(FlashOverlay.StayScreenFull(s));
        windows.Add(Shown(clickable: true));
        Assert.True(FlashOverlay.StayScreenFull(s));
        s.FlashStayUntilPopped = false;
        Assert.False(FlashOverlay.StayScreenFull(s));
    });

    private static Screen MakeScreen(double scaling, PixelRect bounds, bool primary)
    {
        var screen = (Screen)Activator.CreateInstance(typeof(PlatformScreen),
            new object[] { new PlatformHandle(new IntPtr(Math.Abs(bounds.X) + 1), "headless-test") })!;
        typeof(Screen).GetProperty(nameof(Screen.Scaling))!.SetValue(screen, scaling);
        typeof(Screen).GetProperty(nameof(Screen.Bounds))!.SetValue(screen, bounds);
        typeof(Screen).GetProperty(nameof(Screen.WorkingArea))!.SetValue(screen, bounds);
        typeof(Screen).GetProperty(nameof(Screen.IsPrimary))!.SetValue(screen, primary);
        return screen;
    }

    [Fact]
    public Task ClassicUnstagedFlashClickWithUnifiedHostOffOrNullLeaveScreenKeepsPictureAligned() => OnUi((s, _) =>
    {
        var saved = (s.UnifiedOverlayHost, s.FlashSolidMode, s.FlashClickable, s.FlashDraggable, s.FlashExitStyle, s.MotionLevel, s.FlashShatterEnabled);
        var prevPresent = FlashOverlay.Present;
        var prevGranted = PrizeOwnership.IsGranted;
        var prevQuery = ScreenList.QueryOverride;
        try
        {
            s.FlashExitStyle = FlashExitStyle.Spiral;
            s.MotionLevel = MotionLevel.Full;
            s.FlashClickable = true;
            s.FlashShatterEnabled = false;

            // 1. UnifiedOverlayHost = false (classic unstaged flash via FlashOverlay.Show).
            s.UnifiedOverlayHost = false;
            s.FlashSolidMode = false;
            FlashOverlay.Present = (win, rect, _) =>
            {
                win.Position = rect.Position;
                win.Width = rect.Width;
                win.Height = rect.Height;
                return true;
            };
            var screen = new Window().Screens.All[0];
            Assert.True(FlashOverlay.Show(
                new global::Avalonia.Media.Imaging.Bitmap(global::ConditioningControlPanel.Avalonia.Helpers.ShippedAsset.Open("features/flash.png")),
                new PixelRect(300, 220, 400, 300), "classic.png", screen, 1.0, TimeSpan.Zero,
                TimeSpan.FromSeconds(5), clickable: true, ambient: false, hydraGeneration: 0));
            var classic = (FlashOverlayWindow)FlashOverlay.Active.Single().Window;
            classic.UpdateLayout();
            Assert.False(classic.Staged);
            var classicPic = classic.GetVisualDescendants().OfType<Image>().Single();
            var classicBefore = classicPic.TranslatePoint(new Point(0, 0), classic)!.Value + new Point(classic.Position.X, classic.Position.Y);
            var (cw, ch) = (classic.Bounds.Width, classic.Bounds.Height);
            classic.MouseDown(new Point(200, 150), MouseButton.Left);
            classic.MouseUp(new Point(200, 150), MouseButton.Left);
            classic.UpdateLayout();
            var classicAfter = classicPic.TranslatePoint(new Point(0, 0), classic)!.Value + new Point(classic.Position.X, classic.Position.Y);
            Assert.False(classic.Staged);
            Assert.True(classic.Width > cw && classic.Height > ch);
            Assert.Equal(classicBefore, classicAfter);
            FlashOverlay.CloseAll(final: false);

            // 2. UnifiedOverlayHost = true, straddling two monitors so LeaveScreen() == null.
            var left = MakeScreen(1.0, new PixelRect(0, 0, 1920, 1080), primary: true);
            var right = MakeScreen(1.0, new PixelRect(1920, 0, 1920, 1080), primary: false);
            ScreenList.QueryOverride = _ => new[] { left, right };
            s.UnifiedOverlayHost = true;
            s.FlashDraggable = true;
            PrizeOwnership.IsGranted = _ => true;
            var straddle = new FlashOverlayWindow { Position = new PixelPoint(1800, 300), Width = 400, Height = 300, SpawnScreen = left };
            straddle.MakeClickable(() => FlashOverlay.Pop(straddle));
            FlashOverlay.DesktopDrags.Add(straddle);
            straddle.Closed += (_, _) => FlashOverlay.DesktopDrags.Remove(straddle);
            FlashOverlay.Active.Add((straddle, new PixelRect(1800, 300, 400, 300)));
            straddle.Closed += (_, _) => FlashOverlay.Active.RemoveAll(e => e.Window == straddle);
            straddle.Show();
            straddle.UpdateLayout();
            var straddlePic = straddle.GetVisualDescendants().OfType<Image>().Single();
            var straddleBefore = straddlePic.TranslatePoint(new Point(0, 0), straddle)!.Value + new Point(straddle.Position.X, straddle.Position.Y);
            var (sw, sh) = (straddle.Bounds.Width, straddle.Bounds.Height);
            straddle.MouseDown(new Point(200, 150), MouseButton.Left);
            straddle.MouseUp(new Point(200, 150), MouseButton.Left);
            straddle.UpdateLayout();
            var straddleAfter = straddlePic.TranslatePoint(new Point(0, 0), straddle)!.Value + new Point(straddle.Position.X, straddle.Position.Y);
            Assert.False(straddle.Staged);
            Assert.True(straddle.Width > sw && straddle.Height > sh);
            Assert.Equal(straddleBefore, straddleAfter);

            // 3. Zero-size and _closed guards do not shift Position.
            var zero = new FlashOverlayWindow { Position = new PixelPoint(120, 80), Width = 0, Height = 0 };
            zero.GrowForExit();
            Assert.Equal(new PixelPoint(120, 80), zero.Position);

            var closed = Shown(clickable: true);
            closed.Position = new PixelPoint(220, 140);
            closed.Close();
            var closedPos = closed.Position;
            var closedSize = (closed.Width, closed.Height);
            closed.GrowForExit();
            Assert.Equal(closedPos, closed.Position);
            Assert.Equal(closedSize, (closed.Width, closed.Height));
        }
        finally
        {
            FlashOverlay.DesktopDrags.Clear();
            FlashOverlay.Present = prevPresent;
            PrizeOwnership.IsGranted = prevGranted;
            ScreenList.QueryOverride = prevQuery;
            (s.UnifiedOverlayHost, s.FlashSolidMode, s.FlashClickable, s.FlashDraggable, s.FlashExitStyle, s.MotionLevel, s.FlashShatterEnabled) = saved;
        }
    });
}
