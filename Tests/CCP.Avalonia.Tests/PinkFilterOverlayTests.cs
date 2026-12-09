using System;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Views.Features;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using Xunit;

namespace CCP.Avalonia.Tests;

public class PinkFilterOverlayTests
{
    [Fact]
    public Task RestoreReconcilesLiveTintAndStopWinsOverQueuedRefresh() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        var provider = CoreSettings.ServiceProvider;
        var service = new SettingsService();
        var (skip, query, hold) = (PinkFilterOverlay.SkipPlatformChecksForTests, ScreenList.QueryOverride, PinkFilterOverlay.PulseHold);
        var host = new Window();
        try
        {
            PinkFilterOverlay.Stop();
            CoreSettings.ServiceProvider = () => service;
            PinkFilterOverlay.SkipPlatformChecksForTests = true;
            PinkFilterOverlay.PulseHold = true;
            var screen = (global::Avalonia.Platform.Screen)Activator.CreateInstance(typeof(global::Avalonia.Platform.PlatformScreen),
                new object[] { new global::Avalonia.Platform.PlatformHandle(new IntPtr(1), "headless-test") })!;
            typeof(global::Avalonia.Platform.Screen).GetProperty("Scaling")!.SetValue(screen, 1.0);
            typeof(global::Avalonia.Platform.Screen).GetProperty("Bounds")!.SetValue(screen, new PixelRect(0, 0, 800, 600));
            typeof(global::Avalonia.Platform.Screen).GetProperty("WorkingArea")!.SetValue(screen, new PixelRect(0, 0, 800, 600));
            typeof(global::Avalonia.Platform.Screen).GetProperty("IsPrimary")!.SetValue(screen, true);
            ScreenList.QueryOverride = _ => new[] { screen };
            service.Current.PinkFilterEnabled = true;
            service.Current.GentleVisuals = false;
            host.Show();
            PinkFilterOverlay.Refresh(host);
            Assert.Single(PinkFilterOverlay.Shown);
            service.RestoreFrom(new AppSettings { PinkFilterEnabled = false, GentleVisuals = false });
            Dispatcher.UIThread.RunJobs();
            Assert.Empty(PinkFilterOverlay.Shown);

            // Off to on: no tint showing, a restore that enables the filter shows it (WPF OverlayService.cs:191-207).
            service.RestoreFrom(new AppSettings { PinkFilterEnabled = true, GentleVisuals = false });
            Dispatcher.UIThread.RunJobs();
            Assert.Single(PinkFilterOverlay.Shown);

            service.RestoreFrom(new AppSettings { PinkFilterEnabled = true, GentleVisuals = false });
            PinkFilterOverlay.Stop();
            Dispatcher.UIThread.RunJobs();
            Assert.Empty(PinkFilterOverlay.Shown);
        }
        finally
        {
            PinkFilterOverlay.Stop(); host.Close();
            (PinkFilterOverlay.SkipPlatformChecksForTests, ScreenList.QueryOverride, PinkFilterOverlay.PulseHold) = (skip, query, hold);
            CoreSettings.ServiceProvider = provider;
        }
    });

    // WPF OverlayService: only the compositor PinkTintLayer wears the shop Two-tone (:252 WearsLooks = true); the legacy
    // per-screen windows used with the compositor off paint a flat Border (CreatePinkFilterForScreen, :1533-1597). A
    // window that stands in for a refused shared stage (unified host on) is the compositor layer's stand-in and wears it.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Per_screen_tint_wears_two_tone_only_as_the_unified_stage_stand_in(bool unified) => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        var provider = CoreSettings.ServiceProvider;
        var service = new SettingsService();
        var (skip, query, configure) = (PinkFilterOverlay.SkipPlatformChecksForTests, ScreenList.QueryOverride, SharedOverlayHost.Configure);
        var host = new Window();
        try
        {
            PinkFilterOverlay.CloseAll();
            CoreSettings.ServiceProvider = () => service;
            PinkFilterOverlay.SkipPlatformChecksForTests = true;
            SharedOverlayHost.Configure = (_, _) => false;   // the shared stage refuses: the tint takes a window
            var screen = (global::Avalonia.Platform.Screen)Activator.CreateInstance(typeof(global::Avalonia.Platform.PlatformScreen),
                new object[] { new global::Avalonia.Platform.PlatformHandle(new IntPtr(1), "headless-test") })!;
            typeof(global::Avalonia.Platform.Screen).GetProperty("Scaling")!.SetValue(screen, 1.0);
            typeof(global::Avalonia.Platform.Screen).GetProperty("Bounds")!.SetValue(screen, new PixelRect(0, 0, 800, 600));
            typeof(global::Avalonia.Platform.Screen).GetProperty("WorkingArea")!.SetValue(screen, new PixelRect(0, 0, 800, 600));
            typeof(global::Avalonia.Platform.Screen).GetProperty("IsPrimary")!.SetValue(screen, true);
            ScreenList.QueryOverride = _ => new[] { screen };
            (service.Current.PinkFilterEnabled, service.Current.GentleVisuals, service.Current.UnifiedOverlayHost) = (true, false, unified);
            host.Show();
            PinkFilterOverlay.Refresh(host);
            var tint = Assert.Single(PinkFilterOverlay.Shown);
            Assert.Equal(unified, tint.WearsLooks);
            await Task.CompletedTask;
        }
        finally
        {
            PinkFilterOverlay.CloseAll(); host.Close();
            (PinkFilterOverlay.SkipPlatformChecksForTests, ScreenList.QueryOverride, SharedOverlayHost.Configure) = (skip, query, configure);
            CoreSettings.ServiceProvider = provider;
        }
    });
}
