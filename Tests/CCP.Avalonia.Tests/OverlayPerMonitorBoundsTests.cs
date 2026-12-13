using System;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Features;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using Xunit;

namespace CCP.Avalonia.Tests;

public class OverlayPerMonitorBoundsTests
{
    [Fact]
    public Task BoundsUseTargetScreenScale() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        var old = ScreenList.QueryOverride;
        var bounds = new PixelRect(800, 0, 1200, 900);
        ScreenList.QueryOverride = _ => new[] {
            MultiMonitorResultTests.MakeScreen(1, new PixelRect(0, 0, 800, 600), new PixelRect(0, 0, 800, 600), true),
            MultiMonitorResultTests.MakeScreen(1.5, bounds, bounds, false) };
        var window = new Window();
        try
        {
            X11Overlay.SetOverrideRedirect(window, bounds);
            Assert.Equal(800, window.Width);
            Assert.Equal(600, window.Height);
        }
        finally { window.Close(); ScreenList.QueryOverride = old; }
        return Task.CompletedTask;
    });

    [Fact]
    public Task TintReplacesChangedGeometryButReusesForOpacity() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        var provider = CoreSettings.ServiceProvider;
        var settings = new ConditioningControlPanel.Services.SettingsService();
        CoreSettings.ServiceProvider = () => settings;
        var (skip, query, hold) = (PinkFilterOverlay.SkipPlatformChecksForTests, ScreenList.QueryOverride, PinkFilterOverlay.PulseHold);
        var host = new Window();
        var bounds = new PixelRect(0, 0, 800, 600);
        var scale = 1.0;
        try
        {
            PinkFilterOverlay.Stop();
            PinkFilterOverlay.SkipPlatformChecksForTests = true;
            PinkFilterOverlay.PulseHold = true;
            ScreenList.QueryOverride = _ => new[] { MultiMonitorResultTests.MakeScreen(scale, bounds, bounds, true) };
            settings.Current.PinkFilterEnabled = true;
            settings.Current.GentleVisuals = false;
            host.Show();
            PinkFilterOverlay.Refresh(host);
            var first = Assert.Single(PinkFilterOverlay.Shown);
            settings.Current.PinkFilterOpacity = 30;
            PinkFilterOverlay.Refresh(host);
            Assert.Same(first, Assert.Single(PinkFilterOverlay.Shown));
            bounds = new PixelRect(20, 30, 900, 750);
            typeof(PinkFilterOverlay).GetMethod("OnScreensChanged", BindingFlags.NonPublic | BindingFlags.Static)!.Invoke(null, new object?[] { host.Screens, EventArgs.Empty });
            var second = Assert.Single(PinkFilterOverlay.Shown);
            Assert.NotSame(first, second);
            Assert.False(first.IsVisible);
            Assert.Equal(bounds.Position, second.Position);
            Assert.Equal(900, second.Width);
            scale = 1.5;
            typeof(PinkFilterOverlay).GetMethod("OnScreensChanged", BindingFlags.NonPublic | BindingFlags.Static)!.Invoke(null, new object?[] { host.Screens, EventArgs.Empty });
            var third = Assert.Single(PinkFilterOverlay.Shown);
            Assert.NotSame(second, third);
            Assert.False(second.IsVisible);
            Assert.Equal(600, third.Width);
            Assert.Equal(500, third.Height);
        }
        finally
        {
            PinkFilterOverlay.Stop(); host.Close();
            (PinkFilterOverlay.SkipPlatformChecksForTests, ScreenList.QueryOverride, PinkFilterOverlay.PulseHold) = (skip, query, hold);
            CoreSettings.ServiceProvider = provider;
        }
        return Task.CompletedTask;
    });

    [Fact]
    public Task BouncingTextRebuildsOnScreenChange() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        var provider = CoreSettings.ServiceProvider;
        var dir = Directory.CreateTempSubdirectory("ccp-bt-screens-");
        var settings = new ConditioningControlPanel.Services.SettingsService(Path.Combine(dir.FullName, "settings.json"));
        CoreSettings.ServiceProvider = () => settings;
        var (skip, manual, query) = (BouncingTextOverlay.SkipPlatformChecksForTests, BouncingTextOverlay.ManualFramesForTests, ScreenList.QueryOverride);
        var host = new Window();
        var bounds = new PixelRect(0, 0, 800, 600);
        try
        {
            BouncingTextOverlay.SkipPlatformChecksForTests = true;
            BouncingTextOverlay.ManualFramesForTests = true;
            ScreenList.QueryOverride = _ => new[] { MultiMonitorResultTests.MakeScreen(1, bounds, bounds, true) };
            host.Show();
            BouncingTextOverlay.Start(host);
            Assert.True(BouncingTextOverlay.IsRunning);
            var windows = (System.Collections.IList)typeof(BouncingTextOverlay).GetField("Windows", BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null)!;
            var first = Assert.IsAssignableFrom<Window>(Assert.Single(windows));
            BouncingTextOverlay.PauseForVideo(true);
            Assert.True(BouncingTextOverlay.IsPaused);
            bounds = new PixelRect(20, 30, 900, 750);
            var handler = typeof(BouncingTextOverlay).GetMethod("OnScreensChanged", BindingFlags.NonPublic | BindingFlags.Static);
            Assert.NotNull(handler);
            handler.Invoke(null, new object?[] { host.Screens, EventArgs.Empty });
            var second = Assert.IsAssignableFrom<Window>(Assert.Single(windows));
            Assert.NotSame(first, second);
            Assert.False(first.IsVisible);
            Assert.True(BouncingTextOverlay.IsRunning);
            Assert.True(BouncingTextOverlay.IsPaused);
            BouncingTextOverlay.Stop();
            Assert.Null(typeof(BouncingTextOverlay).GetField("_screenOwner", BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null));
        }
        finally
        {
            BouncingTextOverlay.Stop(); host.Close(); dir.Delete(true);
            (BouncingTextOverlay.SkipPlatformChecksForTests, BouncingTextOverlay.ManualFramesForTests, ScreenList.QueryOverride) = (skip, manual, query);
            CoreSettings.ServiceProvider = provider;
        }
        return Task.CompletedTask;
    });

    [Fact]
    public Task TintOverlayWindow_RestoreBoundsAfterScaling_UsesWindowDesktopScaling() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        SubliminalSilentHintTests.EnsureAvalonia();
        var oldQuery = ScreenList.QueryOverride;
        var bounds = new PixelRect(1440, 1404, 3328, 1872);
        ScreenList.QueryOverride = _ => new[]
        {
            MultiMonitorResultTests.MakeScreen(124.0 / 96.0, bounds, bounds, true),
        };
        var tint = new TintOverlayWindow();
        try
        {
            var screen = ScreenList.Enumerate(tint)[0];
            tint.PlaceOn(screen);
            Assert.Equal(bounds.Width / (124.0 / 96.0), tint.Width, 2);

            tint.Show();
            TintOverlayWindow.RestoreBoundsAfterScaling(tint, bounds);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(bounds.Position, tint.Position);
            var scale = tint.DesktopScaling > 0 ? tint.DesktopScaling : 1.0;
            Assert.Equal(bounds.Width / scale, tint.Width, 2);
            Assert.Equal(bounds.Height / scale, tint.Height, 2);
        }
        finally
        {
            tint.Close();
            ScreenList.QueryOverride = oldQuery;
        }
        return Task.CompletedTask;
    });

    [Fact]
    public Task X11Overlay_MoveResize_HandlesHeadlessAndEmptyBoundsSafely() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        SubliminalSilentHintTests.EnsureAvalonia();
        var w = new Window();
        try
        {
            Assert.False(X11Overlay.MoveResize(w, new PixelRect(0, 0, 0, 100)));
            Assert.False(X11Overlay.MoveResize(w, new PixelRect(0, 0, 800, 600)));
        }
        finally { w.Close(); }
        return Task.CompletedTask;
    });
}
