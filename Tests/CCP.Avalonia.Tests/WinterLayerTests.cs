using System;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Services.Season;
using SkiaSharp;
using Xunit;

namespace CCP.Avalonia.Tests;

public sealed class WinterLayerTests
{
    private static (Window win, WinterLayer layer) ShowLayer(WinterSettingsCardTests.WinterScope scope)
    {
        var s = CoreSettings.Current; (s.WinterLook, s.WinterSnowfall, s.WinterHeavySnow, s.GentleVisuals) = (true, true, false, false);
        WinterSeason.AllowAmbientLoopsProvider = () => true;
        var root = new Grid { Width = 640, Height = 360 }; var win = scope.Show(root);
        var layer = WinterLayer.Attach(win, root, WinterWindowKind.Panel)!; Dispatcher.UIThread.RunJobs(); return (win, layer);
    }

    [Fact]
    public void Attach_StandDown_And_Skia3Draw_HonorsGatesAndShellWiring() => AvaloniaTestDispatcher.Run(() =>
    {
        using var scope = new WinterSettingsCardTests.WinterScope(new DateTime(2026, 6, 1));
        var (win, layer) = ShowLayer(scope);
        Assert.False(layer.IsHitTestVisible || layer.Focusable || layer.IsVisible || layer.TimerRunning);
        Assert.Equal(9990, layer.ZIndex); Assert.True(Grid.GetRowSpan(layer) >= 99 && Grid.GetColumnSpan(layer) >= 99);
        int gusts = 0; Action<double> onGust = _ => gusts++; SeasonCues.Gust += onGust;
        try { Assert.InRange(layer.Clock(), 0, 2); WinterSeason.Clock = () => new DateTime(2026, 12, 20); WinterSeason.RaiseChanged(); layer.Tick(0.033f); Assert.Equal(0, gusts); }
        finally { SeasonCues.Gust -= onGust; }
        Assert.True(layer.IsVisible && layer.TimerRunning && layer.FlakeCount > 0 && layer.Density == 1f);
        var shell = new MainShellWindow(); var launcher = new LauncherWindow();
        try { Assert.Single(shell.FindControl<Grid>("RootGrid")!.Children.OfType<WinterLayer>()); Assert.Single(launcher.FindControl<Panel>("RootGrid")!.Children.OfType<WinterLayer>()); }
        finally { shell.Close(); launcher.Close(); Dispatcher.UIThread.RunJobs(); }
        using (var surf = SKSurface.Create(new SKImageInfo(640, 360, SKColorType.Bgra8888, SKAlphaType.Premul)))
        {
            surf.Canvas.Clear(SKColors.Transparent); layer.Draw(surf, surf.Canvas); Assert.True(AlphaSum(surf) > 0);
            surf.Canvas.Clear(SKColors.Transparent); layer.Draw(null, surf.Canvas); Assert.True(AlphaSum(surf) > 0);
        }
        CoreSettings.Current.WinterHeavySnow = true; WinterSeason.RaiseChanged(); layer.Tick(0.033f); Assert.Equal(SnowFall.Heavy, layer.Density);
        CoreSettings.Current.GentleVisuals = true; WinterSeason.RaiseChanged(); Assert.True(layer.IsVisible && layer.TimerRunning && layer.FlakeCount > 0);
        for (int i = 0; i < 50; i++) layer.Tick(0.033f); Assert.True(layer.IsVisible && !layer.TimerRunning && layer.FlakeCount == 0);
        CoreSettings.Current.GentleVisuals = false; WinterSeason.AllowAmbientLoopsProvider = () => false; WinterSeason.RaiseChanged(); Assert.True(!layer.TimerRunning && layer.FlakeCount == 0);
        WinterSeason.AllowAmbientLoopsProvider = () => true; WinterSeason.RaiseChanged(); Assert.True(layer.TimerRunning);
        win.WindowState = WindowState.Minimized; Dispatcher.UIThread.RunJobs(); Assert.False(layer.IsVisible || layer.TimerRunning);
        win.WindowState = WindowState.Normal; CoreSettings.Current.WinterLook = false; WinterSeason.RaiseChanged(); Assert.True(layer.IsVisible && layer.TimerRunning);
        for (int i = 0; i < 50; i++) layer.Tick(0.033f); Assert.False(layer.IsVisible || layer.TimerRunning);
    });

    [Fact]
    public void StandDown_ClearsTheSnowAtOnce_WithoutAFastClockFade() => AvaloniaTestDispatcher.Run(() =>
    {
        using var scope = new WinterSettingsCardTests.WinterScope(new DateTime(2026, 12, 20));
        double now = 10; var (_, layer) = ShowLayer(scope); layer.Clock = () => now;
        for (int i = 0; i < 10; i++) { now += 0.033; layer.Tick(0.033f); }
        Assert.True(layer.TimerRunning && layer.FlakeCount > 0);
        WinterSeason.AllowAmbientLoopsProvider = () => false; now += 0.033; WinterSeason.RaiseChanged();
        Assert.False(layer.TimerRunning); Assert.Equal(0, layer.FlakeCount); // WPF WinterLayer.cs:329-331: Still, then not animating
    });

    [Fact]
    public void Panic_HidesClearsStopsTimer_AndStopWinsOverQueuedWake() => AvaloniaTestDispatcher.Run(() =>
    {
        using var scope = new WinterSettingsCardTests.WinterScope(new DateTime(2026, 12, 20));
        double now = 10; var (_, layer) = ShowLayer(scope); layer.Clock = () => now;
        layer.Tick(0.033f); Assert.True(layer.IsVisible && layer.TimerRunning && layer.FlakeCount > 0);
        Dispatcher.UIThread.Post(() => layer.Wake(show: true)); WinterSeason.RaisePanic();
        Assert.False(layer.IsVisible || layer.TimerRunning || layer.FlakeCount > 0);
        Dispatcher.UIThread.RunJobs(); Assert.False(layer.IsVisible || layer.TimerRunning || layer.FlakeCount > 0);
        now += 5; layer.Wake(show: true); Assert.False(layer.IsVisible || layer.TimerRunning);
        now += 20; layer.Wake(show: true); Assert.True(layer.IsVisible && layer.TimerRunning);
    });

    [Fact]
    public void OffThreadPanic_AndClose_StopAndDetachTheLayer() => AvaloniaTestDispatcher.Run(() =>
    {
        using var scope = new WinterSettingsCardTests.WinterScope(new DateTime(2026, 12, 20));
        double now = 10; var (win, layer) = ShowLayer(scope); layer.Clock = () => now;
        layer.Tick(0.033f); Assert.True(layer.TimerRunning);
        System.Threading.Tasks.Task.Run(WinterSeason.RaisePanic).Wait(); Dispatcher.UIThread.RunJobs();
        Assert.False(layer.IsVisible || layer.TimerRunning || layer.FlakeCount > 0);
        now += 25; layer.Wake(show: true); Assert.True(layer.TimerRunning);
        win.Close(); Dispatcher.UIThread.RunJobs();
        Assert.False(layer.TimerRunning || layer.IsVisible); Assert.Null(layer.Parent);
        WinterSeason.RaiseChanged(); Assert.False(layer.TimerRunning);
    });

    [Fact]
    public void NonReadableSurface_SplatsFineSnowThroughReusableCpuSurface() => AvaloniaTestDispatcher.Run(() =>
    {
        using var scope = new WinterSettingsCardTests.WinterScope(new DateTime(2026, 12, 20));
        var (_, layer) = ShowLayer(scope); layer.Tick(0.033f); Assert.True(layer.FlakeCount > 0);
        using var surf = SKSurface.Create(new SKImageInfo(640, 360, SKColorType.Bgra8888, SKAlphaType.Premul));
        int before = layer.SplatDots; surf.Canvas.Clear(SKColors.Transparent);
        layer.Draw(null, surf.Canvas); // no readable lease surface, as on the GPU renderer
        Assert.True(layer.SplatDots > before); Assert.True(AlphaSum(surf) > 0);
    });

    [Fact]
    public void SnowfallOff_FadesOutOver1400ms_ThenClears() => AvaloniaTestDispatcher.Run(() =>
    {
        using var scope = new WinterSettingsCardTests.WinterScope(new DateTime(2026, 12, 20));
        var (_, layer) = ShowLayer(scope);
        for (int i = 0; i < 60; i++) layer.Tick(0.033f);
        CoreSettings.Current.GentleVisuals = true; WinterSeason.RaiseChanged();
        Assert.True(layer.IsVisible && layer.TimerRunning && layer.FlakeCount > 0);
        for (int i = 0; i < 40; i++) layer.Tick(0.033f); // 1.32 s: still fading
        Assert.True(layer.TimerRunning && layer.FlakeCount > 0);
        for (int i = 0; i < 6; i++) layer.Tick(0.033f); // past 1.4 s
        Assert.True(!layer.TimerRunning && layer.FlakeCount == 0);
    });

    private static double AlphaSum(SKSurface s) { using var img = s.Snapshot(); using var pm = img.PeekPixels(); var sp = pm.GetPixelSpan(); double sum = 0; for (int i = 3; i < sp.Length; i += 4) sum += sp[i]; return sum; }
}
