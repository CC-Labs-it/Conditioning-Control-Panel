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

/// <summary>
/// The ledge snow's life on this head, as WPF Services/Season/SnowScene.cs runs it (lane G5, 2026-12-09): the pointer
/// ploughs the cap under it on the fast clock and lets the layer idle again after, falling flakes land and melt into
/// the caps only while snow falls, a stood-down panel never ploughs and starts no clock, the knock still works on a
/// ploughed cap, and a layout hint brings the next edge walk within 0.4 s.
/// </summary>
public sealed class WinterLedgeLifeTests
{
    private static Border Tile(double left = 40, double top = 60, double w = 220) => new()
    {
        Name = "FeatureCard", Width = w, Height = 80, CornerRadius = new(12), Background = global::Avalonia.Media.Brushes.SlateBlue,
        HorizontalAlignment = global::Avalonia.Layout.HorizontalAlignment.Left, VerticalAlignment = global::Avalonia.Layout.VerticalAlignment.Top, Margin = new(left, top, 0, 0),
    };

    private static (Window win, WinterLayer layer, Border card, Func<double> now, Action<double> advance) Setup(WinterSettingsCardTests.WinterScope scope, bool snowfall)
    {
        var s = CoreSettings.Current; (s.WinterLook, s.WinterSnowfall, s.WinterHeavySnow, s.GentleVisuals) = (true, snowfall, false, false);
        WinterSeason.AllowAmbientLoopsProvider = () => true;
        var card = Tile(); var root = new Grid { Width = 640, Height = 360, Children = { card } }; var win = scope.Show(root);
        double t = 10; var layer = WinterLayer.Attach(win, root, WinterWindowKind.Panel)!; layer.Clock = () => t; layer.Wake();
        return (win, layer, card, () => t, d => t += d);
    }

    private static void Settle(WinterLayer layer, Action<double> advance) { for (int i = 0; i < 100 && (layer.TimerRunning || !layer.IdleRunning); i++) { advance(0.1); layer.Tick(0.1f); } }

    [Fact]
    public void The_pointer_ploughs_the_cap_on_the_fast_clock_then_the_layer_idles_and_the_knock_still_works() => AvaloniaTestDispatcher.Run(() =>
    {
        using var scope = new WinterSettingsCardTests.WinterScope(new DateTime(2026, 12, 20));
        var (_, layer, card, _, advance) = Setup(scope, snowfall: false);
        Settle(layer, advance); Assert.True(layer.IdleRunning && !layer.TimerRunning);
        var l = layer.Ledges.Single(x => ReferenceEquals(x.Key, card)); for (int i = 0; i < l.H.Length; i++) l.H[i] = l.MaxH * 0.9f;
        float full = l.H[l.CellAt(l.X0 + 110)];
        // a stroke along the top of the cap, 18 DIP a frame at 30 fps (WPF SnowSceneFrameTests), 4 DIP above the edge
        float x = l.X0 + 30; layer.PointerAt(x, l.Y - 4);
        Assert.True(layer.TimerRunning && !layer.IdleRunning);   // WPF WinterLayer.cs:652: over a cap the plough runs at frame rate
        for (int f = 0; f < 8; f++) { advance(1 / 30.0); x += 18; layer.PointerAt(x, l.Y - 4); layer.Tick(1 / 30f); }
        Assert.True(l.H[l.CellAt(l.X0 + 110)] < full * 0.6f, "the pointer left no furrow");
        Assert.InRange(l.H[l.CellAt(l.X1 - 2)], full - 0.5f, full + 0.5f); // past the stroke and its berm: as it was
        Assert.True(layer.PloughBusy && layer.TimerRunning);
        Assert.False(layer.Airborne);                              // calm (no snowfall): no powder off the furrow
        // the pointer leaves: the 0.35 s hold runs out and the layer goes back to its idle clock
        layer.PointerAt(x, l.Y - 200); Settle(layer, advance); Assert.False(layer.PloughBusy || layer.TimerRunning);
        // the click knock-off still works on a ploughed cap
        for (int i = 0; i < l.H.Length; i++) l.H[i] = Math.Max(l.H[i], l.MaxH * 0.5f);
        float before = l.H.Sum(); layer.Knock(l, 1f, l.X0 + 110); Assert.True(l.H.Sum() < before && layer.Airborne && layer.TimerRunning);
    });

    [Fact]
    public void Stood_down_the_pointer_never_ploughs_and_starts_no_clock() => AvaloniaTestDispatcher.Run(() =>
    {
        using var scope = new WinterSettingsCardTests.WinterScope(new DateTime(2026, 12, 20));
        var (_, layer, card, _, advance) = Setup(scope, snowfall: true);
        for (int i = 0; i < 20; i++) { advance(1 / 30.0); layer.Tick(1 / 30f); }
        var l = layer.Ledges.Single(x => ReferenceEquals(x.Key, card)); for (int i = 0; i < l.H.Length; i++) l.H[i] = l.MaxH * 0.9f;
        // the show starts (engine, session or Lockdown): the panel stands down
        WinterSeason.AllowAmbientLoopsProvider = () => false; WinterSeason.RaiseChanged();
        Assert.False(layer.TimerRunning);
        float[] had = (float[])l.H.Clone(); float x = l.X0 + 30;
        for (int f = 0; f < 8; f++) { x += 18; layer.PointerAt(x, l.Y - 4); Assert.False(layer.TimerRunning || layer.MouseInside); advance(1.0); layer.Tick(1f); }
        Assert.False(layer.PloughBusy || layer.Airborne || layer.TimerRunning); Assert.Equal(0, layer.Melts);
        // nothing ploughed (the stood-down ledges may still build up by Grow, never lose snow)
        for (int i = 0; i < had.Length; i++) Assert.True(l.H[i] >= had[i] - 0.01f, $"cell {i} lost snow while stood down");
        // back from the stand-down the plough works again
        WinterSeason.AllowAmbientLoopsProvider = () => true; WinterSeason.RaiseChanged();
        x = l.X0 + 30; layer.PointerAt(x, l.Y - 4); Assert.True(layer.TimerRunning && layer.MouseInside);
    });

    [Fact]
    public void Falling_flakes_land_and_melt_into_the_caps_only_while_snow_falls() => AvaloniaTestDispatcher.Run(() =>
    {
        using var scope = new WinterSettingsCardTests.WinterScope(new DateTime(2026, 12, 20));
        var (_, layer, card, _, advance) = Setup(scope, snowfall: true);
        int maxMelts = 0;
        for (int i = 0; i < 300; i++) { advance(1 / 30.0); layer.Tick(1 / 30f); maxMelts = Math.Max(maxMelts, layer.Melts); }
        Assert.True(maxMelts > 0, "no flake landed on a 220 DIP cap in 10 s of snowfall");
        using (var surf = SKSurface.Create(new SKImageInfo(640, 360, SKColorType.Bgra8888, SKAlphaType.Premul))) { surf.Canvas.Clear(SKColors.Transparent); layer.Draw(surf, surf.Canvas); }
        // snowfall off (the switch, Gentle visuals): the air empties over 1.4 s and nothing lands after
        CoreSettings.Current.WinterSnowfall = false; WinterSeason.RaiseChanged();
        for (int i = 0; i < 90; i++) { advance(1 / 30.0); layer.Tick(1 / 30f); }   // 1.4 s fade, then the last melt (1.1 s at most)
        Assert.Equal(0, layer.FlakeCount); Assert.Equal(0, layer.Melts);
        Settle(layer, advance); Assert.True(layer.IdleRunning && !layer.TimerRunning);
    });

    [Fact]
    public void A_layout_hint_brings_the_next_walk_within_0_4_s_and_never_while_stood_down() => AvaloniaTestDispatcher.Run(() =>
    {
        using var scope = new WinterSettingsCardTests.WinterScope(new DateTime(2026, 12, 20));
        var (_, layer, card, _, advance) = Setup(scope, snowfall: false);
        for (int i = 0; i < 60; i++) { advance(0.1); layer.Tick(0.1f); }   // past the show's settle window
        advance(1.3); layer.Tick(0.1f);                                     // a regular walk now (1.2 s cadence)
        int before = layer.WalkCount;
        card.Width = 230; Dispatcher.UIThread.RunJobs();                    // some layout ran
        advance(0.45); layer.Tick(0.1f);                                    // well inside the 1.2 s cadence: only the hint walks
        Assert.Equal(before + 1, layer.WalkCount);
        WinterSeason.AllowAmbientLoopsProvider = () => false; WinterSeason.RaiseChanged(); before = layer.WalkCount;
        card.Width = 240; Dispatcher.UIThread.RunJobs(); advance(0.45); layer.Tick(0.1f);
        Assert.Equal(before, layer.WalkCount);
        WinterSeason.AllowAmbientLoopsProvider = () => true;
    });
}
