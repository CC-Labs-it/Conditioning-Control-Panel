using System;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using ConditioningControlPanel.Services.Season;
using SkiaSharp;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>Lane y28 (GAPS row Y6-R): the snow layer's leftovers against WPF 7.4.5 Services/Season/WinterLayer.cs and SnowScene.cs.</summary>
public sealed class WinterLayerParityTests
{
    private static Border Tile(double left, double width = 140) => new()
    {
        Name = "FeatureCard", Width = width, Height = 80, CornerRadius = new(12), Background = global::Avalonia.Media.Brushes.SlateBlue,
        HorizontalAlignment = global::Avalonia.Layout.HorizontalAlignment.Left, VerticalAlignment = global::Avalonia.Layout.VerticalAlignment.Top,
        Margin = new(left, 60, 0, 0),
    };

    private static void Season(bool snowfall)
    {
        var s = CoreSettings.Current; (s.WinterLook, s.WinterSnowfall, s.WinterHeavySnow, s.GentleVisuals) = (true, snowfall, false, false);
        WinterSeason.AllowAmbientLoopsProvider = () => true;
    }

    private static void Settle(WinterLayer layer, ref double now) { for (int i = 0; i < 100 && (layer.TimerRunning || !layer.IdleRunning); i++) { now += 0.1; layer.Tick(0.1f); } }

    private static void SetField(WinterLayer layer, string name, object value) =>
        typeof(WinterLayer).GetField(name, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.SetValue(layer, value);

    private static double AlphaSum(SKSurface s) { using var img = s.Snapshot(); using var pm = img.PeekPixels(); var sp = pm.GetPixelSpan(); double sum = 0; for (int i = 3; i < sp.Length; i += 4) sum += sp[i]; return sum; }

    /// <summary>WPF WinterLayer.cs:295-303: an edge leaving the screen (a page switch) is walked again in the same tick, so the
    /// new page's edges have their snow in the frame that shows them.</summary>
    [Fact]
    public void A_page_switch_is_walked_again_in_the_same_tick() => AvaloniaTestDispatcher.Run(() =>
    {
        Assert.Contains("if (active && _walkSoon && now - _lastWalk >= 0.1)", WpfMotionParityTests.Wpf("Services/Season/WinterLayer.cs"));
        using var scope = new WinterSettingsCardTests.WinterScope(new DateTime(2026, 12, 20)); Season(snowfall: false);
        var a = Tile(40); var b = Tile(240); b.IsVisible = false;
        var root = new Grid { Width = 640, Height = 360, Children = { a, b } }; var win = scope.Show(root); double now = 10;
        var layer = WinterLayer.Attach(win, root, WinterWindowKind.Panel)!; layer.Clock = () => now; layer.Wake(); Settle(layer, ref now);
        now += 5; layer.Tick(0.1f); // a regular walk, past every settle window
        Assert.Single(layer.Ledges);
        a.IsVisible = false; b.IsVisible = true; Dispatcher.UIThread.RunJobs();
        now += 0.2; SetField(layer, "_lastWalk", now - 0.2); SetField(layer, "_layoutSoon", false);
        int walks = layer.WalkCount;
        layer.Tick(0.033f);
        Assert.Equal(walks + 1, layer.WalkCount);
        Assert.Contains(layer.Ledges, l => ReferenceEquals(l.Key, b) && l.Found);
    });

    /// <summary>WPF WinterLayer.cs:446: shortly after a show (8 s) a window with no edges found yet keeps the fast walk.</summary>
    [Fact]
    public void An_empty_window_keeps_the_fast_walk_for_eight_seconds_after_a_show() => AvaloniaTestDispatcher.Run(() =>
    {
        Assert.Contains("else if (nowFound == 0 && now - _showAt < 8)", WpfMotionParityTests.Wpf("Services/Season/WinterLayer.cs"));
        using var scope = new WinterSettingsCardTests.WinterScope(new DateTime(2026, 12, 20)); Season(snowfall: false);
        var root = new Grid { Width = 640, Height = 360 }; var win = scope.Show(root); double now = 10;
        var layer = WinterLayer.Attach(win, root, WinterWindowKind.Panel)!; layer.Clock = () => now; layer.Wake(show: true);
        while (now < 14) { now += 0.11; layer.Tick(0.11f); }
        int before = layer.WalkCount;
        for (int i = 0; i < 10; i++) { now += 0.11; layer.Tick(0.11f); }
        Assert.InRange(layer.WalkCount - before, 8, 10); // past the 2.5 s show window, still ten a second
        while (now < 20) { now += 0.11; layer.Tick(0.11f); }
        before = layer.WalkCount;
        for (int i = 0; i < 10; i++) { now += 0.11; layer.Tick(0.11f); }
        Assert.InRange(layer.WalkCount - before, 0, 1); // the slow 1.2 s walk again
    });

    /// <summary>WPF WinterLayer.cs:421,539-551: an edge whose size changed after the walk ran out of time is queued and
    /// measured a few a tick, then its edge takes the new contour.</summary>
    [Fact]
    public void A_resized_edge_past_the_walk_budget_is_measured_from_the_queue() => AvaloniaTestDispatcher.Run(() =>
    {
        Assert.Contains("else if (_queued.Add(fe)) _queue.Add(fe);", WpfMotionParityTests.Wpf("Services/Season/WinterLayer.cs"));
        using var scope = new WinterSettingsCardTests.WinterScope(new DateTime(2026, 12, 20)); Season(snowfall: false);
        var card = Tile(40); var root = new Grid { Width = 640, Height = 360, Children = { card } }; var win = scope.Show(root); double now = 10;
        var layer = WinterLayer.Attach(win, root, WinterWindowKind.Panel)!; layer.Clock = () => now; layer.Wake(); Settle(layer, ref now);
        var l = layer.Ledges.Single(); Assert.Equal(140, l.GroundSrc!.Length);
        layer.BudgetScale = 0; card.Width = 200; Dispatcher.UIThread.RunJobs();
        now += 1.3; layer.Tick(0.1f);
        Assert.Equal(1, layer.QueuedMeasures);
        now += 0.033; layer.Tick(0.033f);
        Assert.Equal(0, layer.QueuedMeasures);
        Assert.Equal(200, l.GroundSrc!.Length);
    });

    /// <summary>WPF SnowScene.Step (:177-205) steps the juice whatever the season does: knocked snow keeps falling while the
    /// caps fade out, and the layer parks only once the air is empty (SnowScene.Busy).</summary>
    [Fact]
    public void Knocked_snow_keeps_moving_when_the_season_goes_off() => AvaloniaTestDispatcher.Run(() =>
    {
        using var scope = new WinterSettingsCardTests.WinterScope(new DateTime(2026, 12, 20)); Season(snowfall: false);
        var card = Tile(40, 200); var root = new Grid { Width = 640, Height = 360, Children = { card } }; var win = scope.Show(root); double now = 10;
        var layer = WinterLayer.Attach(win, root, WinterWindowKind.Panel)!; layer.Clock = () => now; layer.Wake(); Settle(layer, ref now);
        var l = layer.Ledges.Single(); for (int i = 0; i < l.H.Length; i++) l.H[i] = l.MaxH * 0.8f;
        CoreSettings.Current.WinterSnowfall = true; WinterSeason.RaiseChanged(); now += 0.033; layer.Tick(0.033f);
        layer.Knock(l, 1f, l.X0 + 100); now += 0.033; layer.Tick(0.033f); Assert.True(layer.Airborne);
        CoreSettings.Current.WinterLook = false; WinterSeason.RaiseChanged();
        for (int i = 0; i < 10; i++) { now += 0.1; layer.Tick(0.1f); } // the caps are gone after 0.6 s; the dust lives 2.4 s at least
        Assert.True(layer.Airborne && layer.TimerRunning);
        for (int i = 0; i < 80; i++) { now += 0.1; layer.Tick(0.1f); }
        Assert.False(layer.Airborne || layer.TimerRunning); Assert.Equal(0, layer.LedgeCount);
    });

    /// <summary>WPF WinterLayer.cs:194,266: a hidden or minimised window only stops the clocks; the snow in the air is kept.</summary>
    [Fact]
    public void A_minimised_window_freezes_the_air_instead_of_emptying_it() => AvaloniaTestDispatcher.Run(() =>
    {
        using var scope = new WinterSettingsCardTests.WinterScope(new DateTime(2026, 12, 20)); Season(snowfall: true);
        var root = new Grid { Width = 640, Height = 360 }; var win = scope.Show(root); double now = 10;
        var layer = WinterLayer.Attach(win, root, WinterWindowKind.Panel)!; layer.Clock = () => now; Dispatcher.UIThread.RunJobs();
        for (int i = 0; i < 20; i++) { now += 0.033; layer.Tick(0.033f); }
        int flakes = layer.FlakeCount; Assert.True(flakes > 0);
        win.WindowState = WindowState.Minimized; Dispatcher.UIThread.RunJobs();
        Assert.False(layer.TimerRunning || layer.IdleRunning);
        Assert.Equal(flakes, layer.FlakeCount);
    });

    /// <summary>WPF WinterLayer.cs:128-139: panic zeroes the caps, lights and frost; the twinkle is left as it was, so the
    /// bulbs come back twinkling when the hold ends (no 0.8 s twinkle fade-in afterwards).</summary>
    [Fact]
    public void Panic_leaves_the_twinkle_where_it_was() => AvaloniaTestDispatcher.Run(() =>
    {
        Assert.Contains("_aCaps = _aLights = _aFrost = 0;", WpfMotionParityTests.Wpf("Services/Season/WinterLayer.cs"));
        using var scope = new WinterSettingsCardTests.WinterScope(new DateTime(2026, 12, 20)); Season(snowfall: true);
        var root = new Grid { Width = 640, Height = 360 }; var win = scope.Show(root); double now = 10;
        var layer = WinterLayer.Attach(win, root, WinterWindowKind.Panel)!; layer.Clock = () => now; Dispatcher.UIThread.RunJobs();
        for (int i = 0; i < 40; i++) { now += 0.033; layer.Tick(0.033f); }
        Assert.Equal(1f, layer.TwinkleAlpha);
        WinterSeason.RaisePanic();
        Assert.Equal(0f, layer.LightsAlpha); Assert.Equal(0f, layer.FrostAlpha); Assert.Equal(1f, layer.TwinkleAlpha);
        now += 21; layer.Wake(); now += 0.033; layer.Tick(0.033f);
        Assert.Equal(1f, layer.TwinkleAlpha);
    });

    /// <summary>WPF SnowScene.DrawCap (:588-602) lets a cross-fade run out even while the cap draws at nothing. The outgoing
    /// picture keeps its own band here; WPF RenderCap (:646-654) stretches it over the new one (a WPF defect, not ported).</summary>
    [Fact]
    public void A_cap_swap_keeps_the_old_picture_on_its_band_and_survives_a_zero_alpha_frame() => AvaloniaTestDispatcher.Run(() =>
    {
        using var scope = new WinterSettingsCardTests.WinterScope(new DateTime(2026, 12, 20)); Season(snowfall: false);
        var card = Tile(40, 200); var root = new Grid { Width = 640, Height = 360, Children = { card } }; var win = scope.Show(root); double now = 10;
        var layer = WinterLayer.Attach(win, root, WinterWindowKind.Panel)!; layer.Clock = () => now; layer.Wake(); Settle(layer, ref now);
        var l = layer.Ledges.Single(); for (int i = 0; i < l.H.Length; i++) l.H[i] = l.MaxH * 0.8f; l.Version++; l.Urgent = true;
        using var surf = SKSurface.Create(new SKImageInfo(640, 360, SKColorType.Bgra8888, SKAlphaType.Premul));
        layer.Draw(surf, surf.Canvas); Assert.NotNull(l.Cap);
        float oldTop = l.CapTop;
        var lower = l.GroundSrc!.Select(v => float.IsNaN(v) ? v : v + 6f).ToArray();
        l.SetGround(lower, 80);
        layer.Draw(surf, surf.Canvas);
        Assert.NotNull(l.CapOld); Assert.NotEqual(oldTop, l.CapTop); Assert.Equal(oldTop, l.CapOldTop);
        l.Fade = 0; layer.Draw(surf, surf.Canvas);
        Assert.NotNull(l.CapOld);
    });

    /// <summary>WPF SnowSilhouette.Measure renders the element through a VisualBrush over its own box, so a card that is
    /// moved or turned by a RenderTransform is measured as its untransformed picture (the edge's position carries the
    /// transform). A moved card must read the same contour as an unmoved one.</summary>
    [Fact]
    public void A_render_transform_does_not_move_the_measured_contour() => AvaloniaTestDispatcher.Run(() =>
    {
        using var scope = new WinterSettingsCardTests.WinterScope(new DateTime(2026, 12, 20));
        Border Card() => new() { Width = 100, Height = 60, CornerRadius = new(14), Background = global::Avalonia.Media.Brushes.SlateBlue };
        var still = Card(); var moved = Card(); moved.RenderTransform = new global::Avalonia.Media.TranslateTransform(6, 20);
        Canvas.SetLeft(still, 40); Canvas.SetTop(still, 90); Canvas.SetLeft(moved, 240); Canvas.SetTop(moved, 90);
        scope.Show(new Canvas { Width = 640, Height = 360, Children = { still, moved } }); Dispatcher.UIThread.RunJobs();
        var a = SnowSilhouette.Measure(still); var b = SnowSilhouette.Measure(moved);
        Assert.NotNull(a); Assert.NotNull(b);
        Assert.InRange(b![50], a![50] - 0.5f, a[50] + 0.5f);
        Assert.InRange(b[10], a[10] - 0.5f, a[10] + 0.5f);
    });

    /// <summary>WPF SnowScene.StableHash (:504-507) and the 17 seed: an edge has the same shape seed on both heads.</summary>
    [Fact]
    public void The_edge_seed_hash_is_WPFs()
    {
        Assert.Contains("unchecked { int h = 17; foreach (char c in s) h = h * 31 + c; return h & 0x7FFFFFFF; }", WpfMotionParityTests.Wpf("Services/Season/SnowScene.cs"));
        Assert.Contains("private int _nextSeed = 17;", WpfMotionParityTests.Wpf("Services/Season/SnowScene.cs"));
        foreach (var id in new[] { "panel/RootGrid/Border#0", "launcher/ContentRoot/Button#3/FeatureCard", "" })
        {
            int h = 17; unchecked { foreach (char c in id) h = h * 31 + c; }
            Assert.Equal(h & 0x7FFFFFFF, WinterLayer.StableHash(id));
        }
    }

    /// <summary>WPF draws every fine dot through SnowSplat.Dot; the GPU atlas path here draws the splat's own kernel with the
    /// same radius and the same total light, so the snow reads the same on a GPU renderer.</summary>
    [Fact]
    public void The_gpu_dot_carries_the_splats_footprint_and_light() => AvaloniaTestDispatcher.Run(() =>
    {
        using var scope = new WinterSettingsCardTests.WinterScope(new DateTime(2026, 12, 20));
        var (cell, diam, a) = WinterLayer.GpuDotFor(1f, 1f, 1f);
        Assert.Equal(2.7f, diam, 3); Assert.Equal(0.785398f * 3f / (MathF.PI * 1.8225f), a, 3); Assert.Equal(0, cell.Left);
        (cell, diam, a) = WinterLayer.GpuDotFor(4f, 0.5f, 1f);
        Assert.Equal(6f, diam, 3); Assert.Equal(0.5f, a, 3); Assert.True(cell.Left > 0);
        var layer = new WinterLayer(); // RenderProof: mid-fall snow over 1100 x 780, no caps, lights or frost
        using var cpu = SKSurface.Create(new SKImageInfo(1100, 780, SKColorType.Bgra8888, SKAlphaType.Premul));
        using var gpu = SKSurface.Create(new SKImageInfo(1100, 780, SKColorType.Bgra8888, SKAlphaType.Premul));
        cpu.Canvas.Clear(SKColors.Transparent); layer.Draw(cpu, cpu.Canvas); Assert.True(layer.SplatDots > 0);
        gpu.Canvas.Clear(SKColors.Transparent); layer.Draw(null, gpu.Canvas, gpuLease: true); Assert.True(layer.GpuAtlasDots > 0);
        double ratio = AlphaSum(gpu) / AlphaSum(cpu);
        Assert.InRange(ratio, 0.8, 1.25);
    });
}
