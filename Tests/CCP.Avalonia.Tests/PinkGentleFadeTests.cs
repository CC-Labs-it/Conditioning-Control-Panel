using System;
using System.Threading.Tasks;
using System.Diagnostics;
using Avalonia.Headless;
using Avalonia.Threading;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Views.Features;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using ConditioningControlPanel.Avalonia.Views.Windows;
using Xunit;

namespace CCP.Avalonia.Tests;

public class PinkGentleFadeTests
{
    private static global::Avalonia.Platform.Screen Screen()
    {
        var s = (global::Avalonia.Platform.Screen)Activator.CreateInstance(typeof(global::Avalonia.Platform.PlatformScreen),
            new object[] { new global::Avalonia.Platform.PlatformHandle(new IntPtr(1), "headless-test") })!;
        typeof(global::Avalonia.Platform.Screen).GetProperty("Scaling")!.SetValue(s, 1.0);
        typeof(global::Avalonia.Platform.Screen).GetProperty("Bounds")!.SetValue(s, new PixelRect(0, 0, 800, 600));
        typeof(global::Avalonia.Platform.Screen).GetProperty("WorkingArea")!.SetValue(s, new PixelRect(0, 0, 800, 600));
        typeof(global::Avalonia.Platform.Screen).GetProperty("IsPrimary")!.SetValue(s, true);
        return s;
    }

    // WPF OverlayService.cs:1585 CreatePinkFilterForScreen: the per-screen tint window always fades in under Gentle
    // Visuals (GentleFadeIn :796), so the window this head shows (headless has no shared stage, so the unified switch
    // falls back to it) fades whichever renderer is switched on (dbba121d03, pinned by AuditGuardPinsTests).
    [Theory]
    [InlineData(true, false, true)]
    [InlineData(true, true, true)]
    [InlineData(false, false, false)]
    [InlineData(false, true, false)]
    public Task TintWindowFadesUnderGentleOnEitherRenderer(bool gentle, bool unified, bool fades) => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        var provider = CoreSettings.ServiceProvider;
        var settings = new ConditioningControlPanel.Services.SettingsService();
        CoreSettings.ServiceProvider = () => settings;
        var s = settings.Current;
        var saved = (s.PinkFilterEnabled, s.GentleVisuals, s.GentleFadeSeconds, s.UnifiedOverlayHost);
        var (skip, query, hold) = (PinkFilterOverlay.SkipPlatformChecksForTests, ScreenList.QueryOverride, PinkFilterOverlay.PulseHold);
        var host = new Window();
        try
        {
            PinkFilterOverlay.Stop();
            PinkFilterOverlay.SkipPlatformChecksForTests = true;
            PinkFilterOverlay.PulseHold = true;
            ScreenList.QueryOverride = _ => new[] { Screen() };
            (s.PinkFilterEnabled, s.GentleVisuals, s.GentleFadeSeconds, s.UnifiedOverlayHost) = (true, gentle, 0.5, unified);
            host.Show();
            PinkFilterOverlay.Refresh(host);
            var tint = Assert.Single(PinkFilterOverlay.Shown);
            Assert.Equal(fades ? 0 : 1, tint.Opacity);
            if (fades)
            {
                var transition = Assert.IsType<global::Avalonia.Animation.DoubleTransition>(Assert.Single(tint.Transitions!));
                Assert.Equal(TimeSpan.FromSeconds(0.5), transition.Duration);
                // The compositor can hold its first frame on a busy runner. Pump frames and
                // sample throughout the fade instead of assuming a 350 ms delay rendered one.
                var timeout = Stopwatch.StartNew();
                do
                {
                    AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                    Dispatcher.UIThread.RunJobs();
                    if (tint.Opacity is >= 0.01 and <= 0.99) break;
                    await Task.Delay(10);
                } while (timeout.Elapsed < TimeSpan.FromSeconds(3));
                Assert.InRange(tint.Opacity, 0.01, 0.99);
            }
            var beforeHide = tint.Opacity;
            s.PinkFilterEnabled = false;
            PinkFilterOverlay.Refresh(host);
            Assert.False(PinkFilterOverlay.IsShowing);
            Assert.Equal(fades, tint.IsVisible);
            if (fades)
            {
                var transition = Assert.IsType<global::Avalonia.Animation.DoubleTransition>(Assert.Single(tint.Transitions!));
                Assert.Equal(TimeSpan.FromSeconds(0.5), transition.Duration);
                var timeout = Stopwatch.StartNew();
                do
                {
                    AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                    Dispatcher.UIThread.RunJobs();
                    if (tint.Opacity < beforeHide) break;
                    await Task.Delay(10);
                } while (timeout.Elapsed < TimeSpan.FromSeconds(3));
                Assert.True(tint.IsVisible);
                Assert.True(tint.Opacity < beforeHide);
                PinkFilterOverlay.Refresh(host); // repeated polling must not cut the fade short
                Assert.True(tint.IsVisible);
                var closeTimeout = Stopwatch.StartNew();
                while (tint.IsVisible && closeTimeout.Elapsed < TimeSpan.FromSeconds(3))
                    await Task.Delay(10);
                Assert.False(tint.IsVisible);
            }
        }
        finally
        {
            PinkFilterOverlay.Stop(); host.Close();
            (s.PinkFilterEnabled, s.GentleVisuals, s.GentleFadeSeconds, s.UnifiedOverlayHost) = saved;
            (PinkFilterOverlay.SkipPlatformChecksForTests, ScreenList.QueryOverride, PinkFilterOverlay.PulseHold) = (skip, query, hold);
            CoreSettings.ServiceProvider = provider;
        }
    });

    [Fact]
    public Task FadeCloseUsesTheConfiguredDeadline() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        var provider = CoreSettings.ServiceProvider;
        var settings = new ConditioningControlPanel.Services.SettingsService();
        CoreSettings.ServiceProvider = () => settings;
        var s = settings.Current;
        var saved = (s.PinkFilterEnabled, s.GentleVisuals, s.GentleFadeSeconds, s.UnifiedOverlayHost);
        var (skip, query, hold, schedule) = (PinkFilterOverlay.SkipPlatformChecksForTests, ScreenList.QueryOverride,
            PinkFilterOverlay.PulseHold, PinkFilterOverlay.ScheduleFadeClose);
        var host = new Window();
        var now = TimeSpan.Zero;
        var due = TimeSpan.MaxValue;
        Action? scheduled = null;
        void Advance(TimeSpan amount)
        {
            now += amount;
            if (scheduled != null && now >= due) { var fire = scheduled; scheduled = null; fire(); }
        }
        try
        {
            PinkFilterOverlay.Stop();
            PinkFilterOverlay.SkipPlatformChecksForTests = true;
            PinkFilterOverlay.PulseHold = true;
            PinkFilterOverlay.ScheduleFadeClose = (action, delay) =>
            {
                Assert.Null(scheduled);
                due = now + delay;
                scheduled = action;
            };
            ScreenList.QueryOverride = _ => new[] { Screen() };
            (s.PinkFilterEnabled, s.GentleVisuals, s.GentleFadeSeconds, s.UnifiedOverlayHost) = (true, true, 0.5, false);
            host.Show();
            PinkFilterOverlay.Refresh(host);
            var tint = Assert.Single(PinkFilterOverlay.Shown);
            s.PinkFilterEnabled = false;
            PinkFilterOverlay.Refresh(host);
            Assert.NotNull(scheduled);
            Assert.True(tint.IsVisible);
            Advance(TimeSpan.FromMilliseconds(499));
            Assert.True(tint.IsVisible);
            PinkFilterOverlay.Refresh(host); // polling cannot rearm or shorten the close
            Advance(TimeSpan.FromMilliseconds(1));
            Assert.False(tint.IsVisible);
            Assert.Null(scheduled);
        }
        finally
        {
            PinkFilterOverlay.Stop(); host.Close();
            (s.PinkFilterEnabled, s.GentleVisuals, s.GentleFadeSeconds, s.UnifiedOverlayHost) = saved;
            (PinkFilterOverlay.SkipPlatformChecksForTests, ScreenList.QueryOverride, PinkFilterOverlay.PulseHold,
                PinkFilterOverlay.ScheduleFadeClose) = (skip, query, hold, schedule);
            CoreSettings.ServiceProvider = provider;
        }
        return Task.CompletedTask;
    });

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public Task StopAndPanicCloseImmediately(bool alreadyFading, bool panic) => AvaloniaTestDispatcher.RunAsync(() =>
    {
        var provider = CoreSettings.ServiceProvider;
        var settings = new ConditioningControlPanel.Services.SettingsService();
        CoreSettings.ServiceProvider = () => settings;
        var s = settings.Current;
        var saved = (s.PinkFilterEnabled, s.GentleVisuals, s.UnifiedOverlayHost);
        var (skip, query, hold) = (PinkFilterOverlay.SkipPlatformChecksForTests, ScreenList.QueryOverride, PinkFilterOverlay.PulseHold);
        var host = new Window();
        try
        {
            PinkFilterOverlay.Stop(); PinkFilterOverlay.SkipPlatformChecksForTests = true; PinkFilterOverlay.PulseHold = true;
            ScreenList.QueryOverride = _ => new[] { Screen() };
            (s.PinkFilterEnabled, s.GentleVisuals, s.UnifiedOverlayHost) = (true, true, false);
            host.Show(); PinkFilterOverlay.Refresh(host);
            var tint = Assert.Single(PinkFilterOverlay.Shown);
            if (alreadyFading) { s.PinkFilterEnabled = false; PinkFilterOverlay.Refresh(host); }
            Assert.True(tint.IsVisible);
            if (panic) PanicSurfaces.All.Single(x => x.Id == "voice-overlays").Stop(null);
            else PinkFilterOverlay.Stop();
            Assert.False(tint.IsVisible);
        }
        finally
        {
            PinkFilterOverlay.Stop(); host.Close();
            (s.PinkFilterEnabled, s.GentleVisuals, s.UnifiedOverlayHost) = saved;
            (PinkFilterOverlay.SkipPlatformChecksForTests, ScreenList.QueryOverride, PinkFilterOverlay.PulseHold) = (skip, query, hold);
            CoreSettings.ServiceProvider = provider;
        }
        return Task.CompletedTask;
    });
}
