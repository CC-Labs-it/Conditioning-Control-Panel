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
}
