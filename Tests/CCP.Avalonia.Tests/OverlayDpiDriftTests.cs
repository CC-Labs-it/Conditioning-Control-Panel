using System;
using System.Linq;
using System.Reflection;
using System.Collections.Generic;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using ConditioningControlPanel.Avalonia.Views.Features;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services.UI;
using Xunit;

namespace CCP.Avalonia.Tests;

public sealed class OverlayDpiDriftTests
{
    [Fact]
    public Task Bouncing_text_uses_target_screen_scale_before_show() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        if (Application.Current == null)
            ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp().UseSkia()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        var saved = (ScreenList.QueryOverride, BouncingTextOverlay.SkipPlatformChecksForTests, BouncingTextOverlay.ManualFramesForTests);
        var settings = ConditioningControlPanel.CoreSettings.Current;
        var old = (settings.GlobalTargetMonitor, settings.DualMonitorEnabled);
        var host = new Window();
        try
        {
            var screens = new[] { Screen(0, 1, true), Screen(800, 2, false) };
            ScreenList.QueryOverride = _ => screens;
            BouncingTextOverlay.SkipPlatformChecksForTests = true;
            BouncingTextOverlay.ManualFramesForTests = true;
            settings.DualMonitorEnabled = true;
            settings.GlobalTargetMonitor = MonitorTarget.All;
            host.Show();
            BouncingTextOverlay.Start(host);
            var windows = (List<BouncingTextOverlayWindow>)typeof(BouncingTextOverlay)
                .GetField("Windows", BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null)!;
            var secondary = windows[1];
            Assert.Equal(0.5, Assert.IsType<ScaleTransform>(secondary.Canvas.RenderTransform).ScaleX);
        }
        finally
        {
            BouncingTextOverlay.Stop(); host.Close();
            (ScreenList.QueryOverride, BouncingTextOverlay.SkipPlatformChecksForTests, BouncingTextOverlay.ManualFramesForTests) = saved;
            (settings.GlobalTargetMonitor, settings.DualMonitorEnabled) = old;
        }
        return Task.CompletedTask;
    });

    [Fact]
    public Task Scaling_change_restores_the_physical_monitor_bounds() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        if (Application.Current == null)
            ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp().UseSkia()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        var saved = ScreenList.QueryOverride;
        var w = new TintOverlayWindow();
        DisplayChangeCoordinator.ResetForTests();
        try
        {
            var screens = new[] { Screen(800, 1, false) };
            ScreenList.QueryOverride = _ => screens;
            w.PlaceOn(screens[0]);
            w.Show();
            w.Width = 37; w.Height = 21; w.Position = new PixelPoint(5, 5);
            TintOverlayWindow.RestoreBoundsAfterScaling(w, new PixelRect(800, 0, 800, 600));
            global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.Equal((800d, 600d, new PixelPoint(800, 0)), (w.Width, w.Height, w.Position));

            // The monitor changed resolution with the scale: its old rect is gone, so nothing is stamped.
            screens = new[] { Screen(0, 1, true) };
            w.Width = 37; w.Height = 21; w.Position = new PixelPoint(5, 5);
            TintOverlayWindow.RestoreBoundsAfterScaling(w, new PixelRect(800, 0, 800, 600));
            global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.Equal((37d, 21d, new PixelPoint(5, 5)), (w.Width, w.Height, w.Position));
        }
        finally { w.Close(); ScreenList.QueryOverride = saved; }
        return Task.CompletedTask;
    });

    [Fact]
    public Task Restore_skipped_during_a_display_change_retries_after_the_quiet_window() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        if (Application.Current == null)
            ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp().UseSkia()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        var saved = ScreenList.QueryOverride;
        var w = new TintOverlayWindow();
        try
        {
            var screens = new[] { Screen(800, 1, false) };
            ScreenList.QueryOverride = _ => screens;
            w.PlaceOn(screens[0]);
            w.Show();
            w.Width = 37; w.Height = 21; w.Position = new PixelPoint(5, 5);
            DisplayChangeCoordinator.NotifyDisplayChange("dpi drift test");
            TintOverlayWindow.RestoreBoundsAfterScaling(w, new PixelRect(800, 0, 800, 600));
            global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.Equal((37d, 21d, new PixelPoint(5, 5)), (w.Width, w.Height, w.Position));

            var deadline = System.Diagnostics.Stopwatch.StartNew();
            while (w.Width != 800 && deadline.Elapsed < TimeSpan.FromSeconds(5)) await Task.Delay(20);
            Assert.Equal((800d, 600d, new PixelPoint(800, 0)), (w.Width, w.Height, w.Position));
        }
        finally { w.Close(); ScreenList.QueryOverride = saved; DisplayChangeCoordinator.ResetForTests(); }
    });

    private static global::Avalonia.Platform.Screen Screen(int x, double scale, bool primary)
    {
        var s = (global::Avalonia.Platform.Screen)Activator.CreateInstance(typeof(global::Avalonia.Platform.PlatformScreen),
            new object[] { new global::Avalonia.Platform.PlatformHandle(new IntPtr(x + 1), "test") })!;
        typeof(global::Avalonia.Platform.Screen).GetProperty("Scaling")!.SetValue(s, scale);
        typeof(global::Avalonia.Platform.Screen).GetProperty("Bounds")!.SetValue(s, new PixelRect(x, 0, 800, 600));
        typeof(global::Avalonia.Platform.Screen).GetProperty("WorkingArea")!.SetValue(s, new PixelRect(x, 0, 800, 600));
        typeof(global::Avalonia.Platform.Screen).GetProperty("IsPrimary")!.SetValue(s, primary);
        return s;
    }
}
