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
        double now = 100; layer.Clock = () => now; // past the show's settle window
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
    public void GpuAtlasDraw_RendersFineSnowDirectlyWithoutCpuOffscreenSurface() => AvaloniaTestDispatcher.Run(() =>
    {
        using var scope = new WinterSettingsCardTests.WinterScope(new DateTime(2026, 12, 20));
        var (win, layer) = ShowLayer(scope); layer.Tick(0.033f); Assert.True(layer.FlakeCount > 0);
        using var surf = SKSurface.Create(new SKImageInfo(640, 360, SKColorType.Bgra8888, SKAlphaType.Premul));
        surf.Canvas.Clear(SKColors.Transparent);
        layer.Draw(null, surf.Canvas, gpuLease: true);
        Assert.True(layer.GpuAtlasDots > 0);
        Assert.True(AlphaSum(surf) > 0);
        Assert.Equal(0, layer.SplatDots);
        Assert.False(layer.HasCpuOffscreen);
        Assert.True(layer.HasGpuDot);
        int dotsBefore = layer.GpuAtlasDots;
        surf.Canvas.Clear(SKColors.Transparent);
        layer.DrawFlakesGpu(surf.Canvas);
        Assert.True(layer.GpuAtlasDots > dotsBefore);
        win.Close();
        Dispatcher.UIThread.RunJobs();
        Assert.False(layer.HasGpuDot);
    });

    [Fact]
    public void SnowfallOff_FadesOutOver1400ms_ThenClears() => AvaloniaTestDispatcher.Run(() =>
    {
        using var scope = new WinterSettingsCardTests.WinterScope(new DateTime(2026, 12, 20));
        var (_, layer) = ShowLayer(scope); layer.Clock = () => 100; // past the show's settle window
        for (int i = 0; i < 60; i++) layer.Tick(0.033f);
        CoreSettings.Current.GentleVisuals = true; WinterSeason.RaiseChanged();
        Assert.True(layer.IsVisible && layer.TimerRunning && layer.FlakeCount > 0);
        for (int i = 0; i < 40; i++) layer.Tick(0.033f); // 1.32 s: still fading
        Assert.True(layer.TimerRunning && layer.FlakeCount > 0);
        for (int i = 0; i < 6; i++) layer.Tick(0.033f); // past 1.4 s
        Assert.True(!layer.TimerRunning && layer.FlakeCount == 0);
    });

    [Fact]
    public void SnowEdges_FiltersAutoEdgesLeavesAndAttachedLedge() => AvaloniaTestDispatcher.Run(() =>
    {
        using var scope = new WinterSettingsCardTests.WinterScope(new DateTime(2026, 12, 20));
        var hand = new Border { Width = 120, Height = 60, CornerRadius = new(8), Cursor = new(global::Avalonia.Input.StandardCursorType.Hand), Background = global::Avalonia.Media.Brushes.SlateBlue };
        var plain = new Border { Width = 120, Height = 60, CornerRadius = new(8), Background = global::Avalonia.Media.Brushes.SlateBlue };
        var forced = new Border { Width = 28, Height = 24, Background = global::Avalonia.Media.Brushes.SlateBlue }; SnowEdges.SetLedge(forced, true);
        var skip = new Border { Width = 120, Height = 60, Child = new Button { Width = 80, Height = 44, Content = "No" } }; SnowEdges.SetLedge(skip, false);
        var star = new Button { Name = "PremiumStar", Width = 60, Height = 44 }; var btn = new Button { Width = 90, Height = 44 };
        var tog = new global::Avalonia.Controls.Primitives.ToggleButton { Width = 70, Height = 44 }; var chk = new CheckBox { Width = 70, Height = 44 }; var rep = new RepeatButton { Width = 70, Height = 44 };
        var row = new Border { Name = "RowCard", Width = 320, Height = 120, Child = new StackPanel { Orientation = global::Avalonia.Layout.Orientation.Horizontal, Spacing = 10, Children = { new Border { Name = "LeftTile", Width = 140, Height = 90 }, new Border { Name = "RightTile", Width = 140, Height = 90 } } } };
        var tab = new Border { Child = new Button { Width = 80, Height = 44 } };
        var stack = new StackPanel { Children = { hand, plain, forced, skip, star, btn, tog, chk, rep, row, tab } };
        var layer = new Border { IsHitTestVisible = false }; var root = new Grid { Width = 640, Height = 360, Children = { stack, layer } }; scope.Show(root);
        tab.IsVisible = false; Dispatcher.UIThread.RunJobs(); Assert.Equal(default, SnowEdges.BoundsIn((Control)tab.Child!, layer));
        Assert.True(SnowEdges.IsAutoEdge(hand) && SnowEdges.IsAutoEdge(btn) && SnowEdges.IsAutoEdge(tog));
        Assert.False(SnowEdges.IsAutoEdge(plain) || SnowEdges.IsAutoEdge(star) || SnowEdges.IsAutoEdge(chk) || SnowEdges.IsAutoEdge(rep) || SnowEdges.IsAutoEdge(stack));
        Assert.True(SnowEdges.IsDecoration("TierBadge") && SnowEdges.IsDecoration("premium_star") && SnowEdges.GetLedge(forced) == true && SnowEdges.GetLedge(skip) == false);
        Assert.Equal(new[] { 1, 2 }, SnowEdges.Leaves(new[] { new SnowEdges.Cand(new(0, 0, 320, 120), false, false), new SnowEdges.Cand(new(10, 10, 140, 90), false, false), new SnowEdges.Cand(new(160, 10, 140, 90), false, false), new SnowEdges.Cand(new(16, 16, 40, 40), false, true) }));
        var found = new System.Collections.Generic.List<SnowEdges.Found>(); SnowEdges.Find(root, layer, found); var els = found.Select(f => f.Element).ToHashSet();
        Assert.True(els.Contains(hand) && els.Contains(forced) && els.Contains(btn) && els.Contains(tog));
        Assert.False(els.Contains(plain) || els.Contains(star) || els.Contains(skip.Child!) || els.Contains(row));
    });

    [Fact]
    public void SnowSilhouette_ReadsContourOffsetControlAndWordDusting() => AvaloniaTestDispatcher.Run(() =>
    {
        using var scope = new WinterSettingsCardTests.WinterScope(new DateTime(2026, 12, 20));
        using (var s = SKSurface.Create(new SKImageInfo(110, 110, SKColorType.Bgra8888, SKAlphaType.Premul)))
        {
            s.Canvas.Clear(SKColors.Transparent); using var p = new SKPaint { IsAntialias = true, Color = new SKColor(0x3A, 0x26, 0x5E) };
            s.Canvas.DrawCircle(55, 60, 38, p); s.Canvas.DrawRect(2, 95, 10, 10, p);
            using var img = s.Snapshot(); using var pm = img.PeekPixels();
            var g = SnowSilhouette.FromPixels(pm.GetPixelSpan(), 110, 110, pm.RowBytes, 1f);
            Assert.InRange(g[55], 19f, 25f); Assert.True(float.IsNaN(g[5]));
        }
        var hidWrap = new Border { Child = new TextBlock { Text = "HIDDEN", FontSize = 20, Foreground = global::Avalonia.Media.Brushes.White } };
        var card = new Border { Width = 100, Height = 60, CornerRadius = new(14), Background = global::Avalonia.Media.Brushes.SlateBlue, Child = hidWrap }; Canvas.SetLeft(card, 140); Canvas.SetTop(card, 90);
        var words = new Border { Width = 120, Height = 44, Child = new TextBlock { Text = "WINTER", FontSize = 20, Foreground = global::Avalonia.Media.Brushes.White } }; Canvas.SetLeft(words, 260); Canvas.SetTop(words, 90);
        scope.Show(new Canvas { Width = 640, Height = 360, Children = { card, words } });
        hidWrap.IsVisible = false; Dispatcher.UIThread.RunJobs();
        var cg = SnowSilhouette.Measure(card); Assert.NotNull(cg); Assert.True(SnowSilhouette.LastMaxAlpha >= 200);
        Assert.InRange(cg![50], -0.5f, 2f); Assert.True(float.IsNaN(cg[0]) || cg[0] > 3f); Assert.Null(SnowSilhouette.HoldScale(cg));
        var wg = SnowSilhouette.Measure(words); Assert.NotNull(wg); Assert.Contains(SnowLedge.OnWords, SnowSilhouette.HoldScale(wg!)!);
    });

    [Fact]
    public void Ledges_DiscoverRenderCalmRetryFading_AndPanicClearsLedges() => AvaloniaTestDispatcher.Run(() =>
    {
        using var scope = new WinterSettingsCardTests.WinterScope(new DateTime(2026, 12, 20));
        var s = CoreSettings.Current; (s.WinterLook, s.WinterSnowfall, s.WinterHeavySnow, s.GentleVisuals) = (false, true, false, true); WinterSeason.AllowAmbientLoopsProvider = () => true;
        var card = new Border { Name = "FeatureCard", Width = 140, Height = 80, CornerRadius = new(12), Background = global::Avalonia.Media.Brushes.SlateBlue, HorizontalAlignment = global::Avalonia.Layout.HorizontalAlignment.Left, VerticalAlignment = global::Avalonia.Layout.VerticalAlignment.Top, Margin = new(40, 60, 0, 0) };
        var fade = new Border { Name = "FadeTile", Width = 120, Height = 70, CornerRadius = new(18), Opacity = 0.06, Background = global::Avalonia.Media.Brushes.SlateBlue, HorizontalAlignment = global::Avalonia.Layout.HorizontalAlignment.Left, VerticalAlignment = global::Avalonia.Layout.VerticalAlignment.Top, Margin = new(240, 60, 0, 0) };
        var root = new Grid { Width = 640, Height = 360, Children = { card, fade } }; var win = scope.Show(root); double now = 10;
        var layer = WinterLayer.Attach(win, root, WinterWindowKind.Panel)!; layer.Clock = () => now;
        s.WinterLook = true; WinterSeason.RaiseChanged(); layer.Tick(0.033f);
        // WPF WinterLayer.cs:314,331: the caps fade in together on the 33 ms clock, never in 250 ms steps
        Assert.True(layer.IsVisible && layer.TimerRunning && !layer.IdleRunning && layer.FlakeCount == 0 && layer.LedgeCount == 2);
        Settle(layer, ref now);
        Assert.True(layer.IsVisible && !layer.TimerRunning && layer.FlakeCount == 0 && layer.LedgeCount == 2);
        // calm caps keep following layout on the WPF idle clock (250 ms, 1000 ms stood down: WPF WinterLayer.cs:156-168)
        Assert.True(layer.IdleRunning); Assert.Equal(TimeSpan.FromMilliseconds(250), layer.IdleInterval);
        using (var surf = SKSurface.Create(new SKImageInfo(640, 360, SKColorType.Bgra8888, SKAlphaType.Premul))) { surf.Canvas.Clear(SKColors.Transparent); layer.Draw(surf, surf.Canvas); Assert.True(AlphaSum(surf) > 0); }
        var fl = layer.Ledges.Single(l => ReferenceEquals(l.Key, fade)); var g0 = fl.GroundSrc; Assert.NotNull(g0); Assert.True(fl.Fade < 0.5f);
        // the due retry is re-measured on the next regular walk (WPF WinterLayer.cs:290,416)
        fade.Opacity = 1; now += 1.2; layer.Tick(0.033f); Assert.NotSame(g0, fl.GroundSrc); Assert.Equal(1f, fl.Fade);
        WinterSeason.AllowAmbientLoopsProvider = () => false; WinterSeason.RaiseChanged(); Assert.True(layer.IdleRunning && !layer.TimerRunning); Assert.Equal(TimeSpan.FromMilliseconds(1000), layer.IdleInterval);
        // stood down a hidden edge's cap goes at once, never a 1 Hz fade (WPF SnowScene.cs:477-488 Still)
        var cardLedge = layer.Ledges.Single(l => ReferenceEquals(l.Key, card)); Assert.Equal(1f, cardLedge.Alpha);
        card.IsVisible = false; now += 0.1; layer.Tick(0.1f); Assert.Equal(0f, cardLedge.Alpha);
        card.IsVisible = true; Dispatcher.UIThread.RunJobs(); now += 4.1; layer.Tick(0.1f); Assert.Equal(1f, cardLedge.Alpha);
        WinterSeason.AllowAmbientLoopsProvider = () => true; WinterSeason.RaiseChanged(); Assert.Equal(TimeSpan.FromMilliseconds(250), layer.IdleInterval);
        // WPF WinterLayer.cs:128-139: panic hides the caps and stops the clocks; the ledges keep their snow
        Dispatcher.UIThread.Post(() => layer.Wake(show: true)); WinterSeason.RaisePanic(); Assert.False(layer.IsVisible || layer.IdleRunning || layer.TimerRunning);
        Dispatcher.UIThread.RunJobs(); Assert.False(layer.IsVisible || layer.IdleRunning || layer.TimerRunning); Assert.Equal(2, layer.LedgeCount);
        now += 21; layer.Wake(); Assert.True(layer.IsVisible && layer.TimerRunning);
        Settle(layer, ref now); Assert.True(layer.IdleRunning && !layer.TimerRunning && layer.LedgeCount == 2);
        // season off: the caps fade out together over 0.6 s, then the layer parks
        s.WinterLook = false; WinterSeason.RaiseChanged(); Assert.True(layer.IsVisible && layer.TimerRunning);
        Settle(layer, ref now); Assert.False(layer.IsVisible || layer.TimerRunning || layer.IdleRunning); Assert.Equal(0, layer.LedgeCount);
    });

    [Fact]
    public void BuiltUpSnow_SurvivesHideMinimisePanicAndSeasonOff() => AvaloniaTestDispatcher.Run(() =>
    {
        using var scope = new WinterSettingsCardTests.WinterScope(new DateTime(2026, 12, 20));
        var s = CoreSettings.Current; (s.WinterLook, s.WinterSnowfall, s.WinterHeavySnow, s.GentleVisuals) = (true, false, false, false); WinterSeason.AllowAmbientLoopsProvider = () => true;
        var card = new Border { Name = "FeatureCard", Width = 140, Height = 80, CornerRadius = new(12), Background = global::Avalonia.Media.Brushes.SlateBlue, HorizontalAlignment = global::Avalonia.Layout.HorizontalAlignment.Left, VerticalAlignment = global::Avalonia.Layout.VerticalAlignment.Top, Margin = new(40, 60, 0, 0) };
        var root = new Grid { Width = 640, Height = 360, Children = { card } }; var win = scope.Show(root); double now = 10;
        var layer = WinterLayer.Attach(win, root, WinterWindowKind.Panel)!; layer.Clock = () => now; layer.Wake(); Settle(layer, ref now);
        float Built() => layer.Ledges.Single(l => ReferenceEquals(l.Key, card)).Coverage();
        var cl = layer.Ledges.Single(l => ReferenceEquals(l.Key, card)); for (int i = 0; i < cl.H.Length; i++) cl.H[i] *= 0.1f; // a bare edge
        float first = Built(); now += 10; layer.Tick(10f); float built = Built(); Assert.InRange(built, first + 0.05f, 0.9f); // part built up
        win.WindowState = WindowState.Minimized; Dispatcher.UIThread.RunJobs(); win.WindowState = WindowState.Normal; Dispatcher.UIThread.RunJobs(); layer.Tick(0f);
        Assert.Equal(built, Built(), 3);
        win.Hide(); Dispatcher.UIThread.RunJobs(); win.Show(); Dispatcher.UIThread.RunJobs(); layer.Tick(0f);
        Assert.Equal(built, Built(), 3);
        // panic and season off keep it too; the caps fade back in on the frame clock, so the edge builds a little more meanwhile
        WinterSeason.RaisePanic(); Assert.Equal(built, Built(), 3); now += 21; layer.Wake(); Settle(layer, ref now);
        Assert.InRange(Built(), built - 0.001f, built + 0.05f); built = Built();
        s.WinterLook = false; WinterSeason.RaiseChanged(); Settle(layer, ref now); Assert.Equal(0, layer.LedgeCount);
        s.WinterLook = true; WinterSeason.RaiseChanged(); Settle(layer, ref now);
        Assert.InRange(Built(), built - 0.001f, built + 0.05f);
    });

    [Fact]
    public void PendingRetry_ForRemovedTile_DoesNotWalkEveryTick() => AvaloniaTestDispatcher.Run(() =>
    {
        using var scope = new WinterSettingsCardTests.WinterScope(new DateTime(2026, 12, 20));
        var s = CoreSettings.Current; (s.WinterLook, s.WinterSnowfall, s.WinterHeavySnow, s.GentleVisuals) = (true, false, false, false); WinterSeason.AllowAmbientLoopsProvider = () => true;
        var fade = new Border { Name = "FadeTile", Width = 120, Height = 70, CornerRadius = new(18), Opacity = 0.06, Background = global::Avalonia.Media.Brushes.SlateBlue, HorizontalAlignment = global::Avalonia.Layout.HorizontalAlignment.Left, VerticalAlignment = global::Avalonia.Layout.VerticalAlignment.Top, Margin = new(240, 60, 0, 0) };
        var root = new Grid { Width = 640, Height = 360, Children = { fade } }; var win = scope.Show(root); double now = 10;
        var layer = WinterLayer.Attach(win, root, WinterWindowKind.Panel)!; layer.Clock = () => now; layer.Wake();
        Assert.Equal(1, layer.LedgeCount); // measured while fading: a retry is pending
        root.Children.Remove(fade); Dispatcher.UIThread.RunJobs();
        for (int i = 0; i < 40; i++) { now += 0.1; layer.Tick(0.1f); } // past the settle window
        // WPF WinterLayer.cs:290-291: calm walks come every 1.2 s; the stale retry never schedules one
        int before = layer.WalkCount; for (int i = 0; i < 10; i++) { now += 0.25; layer.Tick(0.25f); }
        Assert.InRange(layer.WalkCount - before, 1, 3);
    });

    [Fact]
    public void KnockOff_PuffsAndChunksRunOnTheFastClock_PanicAndStandDownClearThem_CardNeverKnocks() => AvaloniaTestDispatcher.Run(() =>
    {
        using var scope = new WinterSettingsCardTests.WinterScope(new DateTime(2026, 12, 20));
        var s = CoreSettings.Current; (s.WinterLook, s.WinterSnowfall, s.WinterHeavySnow, s.GentleVisuals) = (true, false, false, false); WinterSeason.AllowAmbientLoopsProvider = () => true;
        Border Tile() => new() { Name = "FeatureCard", Width = 200, Height = 80, CornerRadius = new(12), Background = global::Avalonia.Media.Brushes.SlateBlue, HorizontalAlignment = global::Avalonia.Layout.HorizontalAlignment.Left, VerticalAlignment = global::Avalonia.Layout.VerticalAlignment.Top, Margin = new(40, 60, 0, 0) };
        var card = Tile(); var root = new Grid { Width = 640, Height = 360, Children = { card } }; var win = scope.Show(root); double now = 10;
        var layer = WinterLayer.Attach(win, root, WinterWindowKind.Panel)!; layer.Clock = () => now; layer.Wake(); Settle(layer, ref now);
        var l = layer.Ledges.Single(x => ReferenceEquals(x.Key, card)); for (int i = 0; i < l.H.Length; i++) l.H[i] = l.MaxH * 0.8f;
        int knocks = 0; Action<double, double> onKnock = (_, _) => knocks++; SeasonCues.SnowKnocked += onKnock;
        try
        {
            // calm (no snowfall): a soft puff on the fast clock, then back to the idle clock
            float before = l.H.Sum(); layer.Knock(l, 1f, l.X0 + 100);
            Assert.True(l.H.Sum() < before && layer.Airborne && layer.TimerRunning && knocks == 1);
            Settle(layer, ref now); Assert.False(layer.Airborne || layer.TimerRunning);
            // WPF WinterLayer.cs:128-139: panic empties the air at once
            s.WinterSnowfall = true; WinterSeason.RaiseChanged(); layer.Tick(0.033f);
            layer.Knock(l, 1f, l.X0 + 100); layer.Tick(0.033f); Assert.True(layer.Airborne);
            WinterSeason.RaisePanic(); Assert.False(layer.Airborne || layer.TimerRunning);
            // stood down (engine or session running): nothing stays in the air and no fast clock
            now += 21; layer.Wake(); layer.Tick(0.033f); for (int i = 0; i < l.H.Length; i++) l.H[i] = l.MaxH * 0.8f;
            layer.Knock(l, 1f, l.X0 + 100); Assert.True(layer.Airborne);
            WinterSeason.AllowAmbientLoopsProvider = () => false; WinterSeason.RaiseChanged(); Assert.False(layer.Airborne);
            for (int i = 0; i < 50; i++) { now += 0.033; layer.Tick(0.033f); } // the snowfall's own 1.4 s fade-out ends too
            Assert.False(layer.Airborne || layer.TimerRunning);
        }
        finally { SeasonCues.SnowKnocked -= onKnock; WinterSeason.AllowAmbientLoopsProvider = () => true; }

        // WPF 0a44206f78: the holiday card's cap is a picture, a click never knocks it (closing the card made a snow sound)
        var card2 = Tile(); var root2 = new Grid { Width = 640, Height = 360, Children = { card2 } }; var win2 = new Window { Content = root2 }; win2.Show();
        try
        {
            s.WinterSnowfall = false; WinterSeason.RaiseChanged();
            var cardLayer = WinterLayer.Attach(win2, root2, WinterWindowKind.Card)!; cardLayer.Clock = () => now; cardLayer.Wake(); Settle(cardLayer, ref now);
            var cl = cardLayer.Ledges.Single(x => ReferenceEquals(x.Key, card2)); float had = cl.H.Sum();
            cardLayer.Knock(cl, 1f, cl.X0 + 100); Assert.Equal(had, cl.H.Sum()); Assert.False(cardLayer.Airborne);
        }
        finally { win2.Close(); }
    });

    [Fact]
    public void PointerPlow_FurrowsCapPreservesClickThrough_AndStandDownPanicWinterOffClearCleanly() => AvaloniaTestDispatcher.Run(() =>
    {
        using var scope = new WinterSettingsCardTests.WinterScope(new DateTime(2026, 12, 20));
        var s = CoreSettings.Current; (s.WinterLook, s.WinterSnowfall, s.WinterHeavySnow, s.GentleVisuals) = (true, false, false, false);
        WinterSeason.AllowAmbientLoopsProvider = () => true;
        var card = new Border { Name = "FeatureCard", Width = 200, Height = 80, CornerRadius = new(12), Background = global::Avalonia.Media.Brushes.SlateBlue, HorizontalAlignment = global::Avalonia.Layout.HorizontalAlignment.Left, VerticalAlignment = global::Avalonia.Layout.VerticalAlignment.Top, Margin = new(340, 348, 0, 0) };
        int childMoves = 0;
        card.PointerMoved += (_, e) => { childMoves++; e.Handled = true; };
        var root = new Grid { Width = 900, Height = 700, Children = { card } }; var win = scope.Show(root); double now = 10;
        var layer = WinterLayer.Attach(win, root, WinterWindowKind.Panel)!; Dispatcher.UIThread.RunJobs(); layer.Clock = () => now; layer.Wake(); Settle(layer, ref now);
        Assert.False(layer.IsHitTestVisible || layer.Focusable);
        Assert.True(layer.IdleRunning && !layer.TimerRunning);

        var l = layer.Ledges.Single(x => ReferenceEquals(x.Key, card));
        for (int i = 0; i < l.H.Length; i++) l.H[i] = l.MaxH * 0.75f;
        int midCell = l.CellAt(l.X0 + 100f);
        float before = l.H[midCell];

        // non-finite pointer coordinates are ignored before CapNear/Plow can corrupt l.H[0]
        layer.HandlePointerMove(float.NaN, l.Y - 2f);
        layer.HandlePointerMove(float.PositiveInfinity, l.Y - 2f);
        layer.Tick(0.033f);
        Assert.Equal(l.MaxH * 0.75f, l.H[0]);
        Assert.False(layer.Plowing || layer.TimerRunning);

        // sweep pointer via real Avalonia PointerMoved event on the child (handled by child, still seen by window handler)
        var ptr = new global::Avalonia.Input.Pointer(1, global::Avalonia.Input.PointerType.Mouse, true);
        var props = new global::Avalonia.Input.PointerPointProperties(global::Avalonia.Input.RawInputModifiers.LeftMouseButton, global::Avalonia.Input.PointerUpdateKind.Other);
        for (int step = 0; step < 8; step++)
        {
            float lx = l.X0 + 50f + step * 12f;
            var winPos = global::Avalonia.VisualExtensions.TranslatePoint(layer, new global::Avalonia.Point(lx, l.Y - 2f), win)!.Value;
            var ev = new global::Avalonia.Input.PointerEventArgs(global::Avalonia.Input.InputElement.PointerMovedEvent, card, ptr, win, winPos, (ulong)(step + 1), props, global::Avalonia.Input.KeyModifiers.None);
            card.RaiseEvent(ev);
            now += 0.033;
            layer.Tick(0.033f);
        }

        Assert.Equal(8, childMoves); // overlay handler never swallowed child pointer events
        Assert.True(l.H[midCell] < before * 0.75f);
        Assert.True(layer.Plowing && layer.TimerRunning);
        Assert.False(layer.Airborne); // calm mode plows without powder spray

        // exit pointer and advance past the 0.35 s plow hold: fast clock drops back to idle
        layer.HandlePointerExit();
        for (int i = 0; i < 20; i++) { now += 0.033; layer.Tick(0.033f); }
        Assert.False(layer.Plowing || layer.TimerRunning);
        Assert.True(layer.IdleRunning);

        // snowfall on: plowing lifts powder spray motes into the air
        s.WinterSnowfall = true; WinterSeason.RaiseChanged(); layer.Tick(0.033f);
        for (int i = 0; i < l.H.Length; i++) l.H[i] = l.MaxH * 0.75f;
        for (int step = 0; step < 8; step++)
        {
            layer.HandlePointerMove(l.X0 + 50f + step * 12f, l.Y - 2f);
            now += 0.033; layer.Tick(0.033f);
        }
        Assert.True(layer.Plowing && layer.Airborne);

        // stand-down clears plowing and spray immediately and ignores pointer moves (caps may only grow slowly, never plow down)
        WinterSeason.AllowAmbientLoopsProvider = () => false; WinterSeason.RaiseChanged();
        Assert.False(layer.Plowing || layer.Airborne || layer.TimerRunning);
        int stoodCell = l.CellAt(l.X0 + 90f);
        float stoodBefore = l.H[stoodCell];
        layer.HandlePointerMove(l.X0 + 90f, l.Y - 2f);
        now += 0.033; layer.Tick(0.033f);
        Assert.False(layer.TimerRunning || layer.Plowing);
        Assert.True(l.H[stoodCell] >= stoodBefore);

        // resume, trigger plow again, verify panic clears cleanly
        WinterSeason.AllowAmbientLoopsProvider = () => true; WinterSeason.RaiseChanged(); layer.Tick(0.033f);
        for (int i = 0; i < l.H.Length; i++) l.H[i] = l.MaxH * 0.75f;
        for (int step = 0; step < 4; step++) { layer.HandlePointerMove(l.X0 + 60f + step * 14f, l.Y - 2f); now += 0.033; layer.Tick(0.033f); }
        Assert.True(layer.Plowing);
        WinterSeason.RaisePanic();
        Assert.False(layer.Plowing || layer.Airborne || layer.TimerRunning || layer.IdleRunning || layer.IsVisible);

        // recover past panic hold (caps ease back in over 0.6 s; plow activates once capsA > 0.5), then verify minimize and WinterLook = false clear cleanly
        now += 21; layer.Wake();
        for (int i = 0; i < 12; i++) { now += 0.033; layer.Tick(0.033f); }
        for (int i = 0; i < l.H.Length; i++) l.H[i] = l.MaxH * 0.75f;
        for (int step = 0; step < 3; step++) { layer.HandlePointerMove(l.X0 + 70f + step * 14f, l.Y - 2f); now += 0.033; layer.Tick(0.033f); }
        Assert.True(layer.Plowing);
        win.WindowState = WindowState.Minimized; Dispatcher.UIThread.RunJobs();
        Assert.False(layer.Plowing || layer.Airborne || layer.TimerRunning || layer.IdleRunning || layer.IsVisible);
        win.WindowState = WindowState.Normal; Dispatcher.UIThread.RunJobs();
        layer.HandlePointerMove(l.X0 + 80f, l.Y - 2f); now += 0.033; layer.Tick(0.033f);
        s.WinterLook = false; WinterSeason.RaiseChanged();
        for (int i = 0; i < 60; i++) { now += 0.033; layer.Tick(0.033f); }
        Assert.False(layer.Plowing || layer.Airborne || layer.TimerRunning || layer.IdleRunning || layer.IsVisible);
    });

    [Fact]
    public void FlakesLandOnCapsAndMelt_GlintsAndPackedGrainRender_CardAndCalmSkipGlints() => AvaloniaTestDispatcher.Run(() =>
    {
        using var scope = new WinterSettingsCardTests.WinterScope(new DateTime(2026, 12, 20));
        var s = CoreSettings.Current; (s.WinterLook, s.WinterSnowfall, s.WinterHeavySnow, s.GentleVisuals) = (true, true, true, false);
        WinterSeason.AllowAmbientLoopsProvider = () => true;
        var card = new Border { Name = "FeatureCard", Width = 280, Height = 80, CornerRadius = new(12), Background = global::Avalonia.Media.Brushes.SlateBlue, HorizontalAlignment = global::Avalonia.Layout.HorizontalAlignment.Left, VerticalAlignment = global::Avalonia.Layout.VerticalAlignment.Top, Margin = new(60, 140, 0, 0) };
        var root = new Grid { Width = 640, Height = 360, Children = { card } }; var win = scope.Show(root); double now = 10;
        var layer = WinterLayer.Attach(win, root, WinterWindowKind.Panel)!; layer.Clock = () => now; layer.Wake(show: true);

        int maxMelts = 0;
        for (int i = 0; i < 120; i++)
        {
            now += 1.0 / 30.0;
            layer.Tick(1f / 30f);
            if (layer.MeltCount > maxMelts) maxMelts = layer.MeltCount;
        }
        Assert.True(maxMelts > 0); // falling flakes landed on the cap and spawned melts

        // verify GPU fast-path draw still renders without creating CPU offscreen surface while caps/melts/glints are active
        var l = layer.Ledges.Single(x => ReferenceEquals(x.Key, card));
        for (int i = 0; i < l.H.Length; i++) l.H[i] = l.MaxH * 0.8f;
        l.Version++; l.Urgent = true;
        var g = l.Glints[0];
        double k = Math.Ceiling((now * g.Sp + g.Ph - MathF.PI * 0.5f) / (2 * MathF.PI));
        now = (MathF.PI * 0.5f + k * 2 * MathF.PI - g.Ph) / g.Sp;
        layer.Tick(0f);

        using (var surf = SKSurface.Create(new SKImageInfo(640, 360, SKColorType.Bgra8888, SKAlphaType.Premul)))
        {
            surf.Canvas.Clear(SKColors.Transparent);
            int glintsBefore = layer.GlintsDrawn;
            layer.Draw(null, surf.Canvas, gpuLease: true);
            Assert.True(layer.GlintsDrawn > glintsBefore);
            Assert.True(layer.GpuAtlasDots > 0);
            Assert.False(layer.HasCpuOffscreen);
            Assert.True(AlphaSum(surf) > 0);
        }

        // packed-snow grain: interior horizontal scanline of the cached cap image is textured (not horizontally uniform)
        Assert.NotNull(l.Cap);
        using (var bmp = SKBitmap.FromImage(l.Cap!))
        {
            int y = (int)MathF.Round(-l.CapTop - l.MaxH * 0.35f);
            int x0 = (int)MathF.Round(-l.CapLeft + 30f), x1 = (int)MathF.Round(-l.CapLeft + l.Width - 30f);
            var rowColors = new System.Collections.Generic.HashSet<uint>();
            for (int x = x0; x <= x1; x++)
            {
                var px = bmp.GetPixel(x, y);
                if (px.Alpha > 200) rowColors.Add((uint)px);
            }
            Assert.True(rowColors.Count > 3);
        }

        // calm (snowfall off): glints stop drawing and active melts age out cleanly
        s.WinterSnowfall = false; WinterSeason.RaiseChanged();
        int glintsCalmBefore = layer.GlintsDrawn;
        using (var surf = SKSurface.Create(new SKImageInfo(640, 360, SKColorType.Bgra8888, SKAlphaType.Premul)))
        {
            surf.Canvas.Clear(SKColors.Transparent);
            layer.Draw(surf, surf.Canvas);
        }
        Assert.Equal(glintsCalmBefore, layer.GlintsDrawn);

        // 1.4 s snowfall fade-out + up to 1.1 s melt lifetime = 2.5 s max before all melts finish
        for (int i = 0; i < 85; i++) { now += 0.033; layer.Tick(0.033f); }
        Assert.Equal(0, layer.MeltCount);
        Assert.False(layer.TimerRunning);

        // Card window never draws glints even when snowfall is enabled
        s.WinterSnowfall = true; WinterSeason.RaiseChanged();
        var card2 = new Border { Name = "FeatureCard", Width = 200, Height = 80, CornerRadius = new(12), Background = global::Avalonia.Media.Brushes.SlateBlue, HorizontalAlignment = global::Avalonia.Layout.HorizontalAlignment.Left, VerticalAlignment = global::Avalonia.Layout.VerticalAlignment.Top, Margin = new(40, 60, 0, 0) };
        var root2 = new Grid { Width = 640, Height = 360, Children = { card2 } }; var win2 = new Window { Content = root2 }; win2.Show();
        try
        {
            double cardNow = now;
            var cardLayer = WinterLayer.Attach(win2, root2, WinterWindowKind.Card)!; cardLayer.Clock = () => cardNow; cardLayer.Wake(show: true);
            var cl = cardLayer.Ledges.Single(x => ReferenceEquals(x.Key, card2));
            for (int i = 0; i < cl.H.Length; i++) cl.H[i] = cl.MaxH * 0.8f;
            var cg = cl.Glints[0];
            cardNow = (MathF.PI * 0.5f + 2 * MathF.PI - cg.Ph) / cg.Sp;
            cardLayer.Tick(0f);
            using var surf = SKSurface.Create(new SKImageInfo(640, 360, SKColorType.Bgra8888, SKAlphaType.Premul));
            cardLayer.Draw(surf, surf.Canvas);
            Assert.Equal(0, cardLayer.GlintsDrawn);
        }
        finally { win2.Close(); }
    });

    [Fact]
    public void LayoutPassWalkHint_DiscoversNewTileWithinLayoutWalkEvery_IgnoredWhenStoodDown() => AvaloniaTestDispatcher.Run(() =>
    {
        using var scope = new WinterSettingsCardTests.WinterScope(new DateTime(2026, 12, 20));
        var s = CoreSettings.Current; (s.WinterLook, s.WinterSnowfall, s.WinterHeavySnow, s.GentleVisuals) = (true, false, false, false);
        WinterSeason.AllowAmbientLoopsProvider = () => true;
        Border MakeCard(string name, double left) => new() { Name = name, Width = 120, Height = 70, CornerRadius = new(12), Background = global::Avalonia.Media.Brushes.SlateBlue, HorizontalAlignment = global::Avalonia.Layout.HorizontalAlignment.Left, VerticalAlignment = global::Avalonia.Layout.VerticalAlignment.Top, Margin = new(left, 60, 0, 0) };
        var root = new Grid { Width = 640, Height = 360, Children = { MakeCard("CardA", 20) } };
        var win = scope.Show(root); double now = 10;
        var layer = WinterLayer.Attach(win, root, WinterWindowKind.Panel)!; Dispatcher.UIThread.RunJobs(); layer.Clock = () => now; layer.Wake(); Settle(layer, ref now);
        // align to a fresh regular walk
        now += 1.3; layer.Tick(0.1f);
        int walksBefore = layer.WalkCount;
        Assert.Equal(1, layer.LedgeCount);

        // without a layout pass, 0.5 s (< WalkEvery 1.2 s) does not trigger a walk
        now += 0.5; layer.Tick(0.1f);
        Assert.Equal(walksBefore, layer.WalkCount);

        // adding a tile triggers root.LayoutUpdated (walk hint): discovered within LayoutWalkEvery (0.4 s), well before 1.2 s
        root.Children.Add(MakeCard("CardB", 180));
        Dispatcher.UIThread.RunJobs();
        now += 0.1; layer.Tick(0.1f); // 0.6 s since last walk (>= 0.4 s, < 1.2 s)
        Assert.Equal(walksBefore + 1, layer.WalkCount);
        Assert.Equal(2, layer.LedgeCount);

        // stood down: layout hint is ignored until QuietWalkEvery (4.0 s)
        WinterSeason.AllowAmbientLoopsProvider = () => false; WinterSeason.RaiseChanged();
        now += 4.1; layer.Tick(0.1f);
        int quietWalks = layer.WalkCount;
        root.Children.Add(MakeCard("CardC", 340));
        Dispatcher.UIThread.RunJobs();
        now += 0.6; layer.Tick(0.1f);
        Assert.Equal(quietWalks, layer.WalkCount);
        Assert.Equal(2, layer.LedgeCount);
        now += 3.6; layer.Tick(0.1f); // past 4.0 s quiet walk interval
        Assert.Equal(quietWalks + 1, layer.WalkCount);
        Assert.Equal(3, layer.LedgeCount);
    });

    private static void Settle(WinterLayer layer, ref double now) { for (int i = 0; i < 100 && (layer.TimerRunning || !layer.IdleRunning); i++) { now += 0.1; layer.Tick(0.1f); } }

    private static double AlphaSum(SKSurface s) { using var img = s.Snapshot(); using var pm = img.PeekPixels(); var sp = pm.GetPixelSpan(); double sum = 0; for (int i = 3; i < sp.Length; i += 4) sum += sp[i]; return sum; }
}
