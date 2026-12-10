using System;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using ConditioningControlPanel.Services.Season;
using SkiaSharp;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>Corner frost and light strings (WPF Services/Season/WinterLayer.Paint.cs).</summary>
public sealed class WinterFrostLightsTests
{
    private static readonly SKRect Wallet = SKRect.Create(400, 5, 120, 30);

    // a calm panel: snowfall off, so only the frost and the steady lights are on
    private static WinterLayer Calm(WinterSettingsCardTests.WinterScope scope, Func<double> clock)
    {
        var s = CoreSettings.Current; (s.WinterLook, s.WinterSnowfall, s.WinterHeavySnow, s.GentleVisuals) = (true, false, false, false);
        WinterSeason.AllowAmbientLoopsProvider = () => true;
        var root = new Grid { Width = 640, Height = 360 };
        root.Children.Add(new Border { Name = "TitleBarBorder", Height = 40, VerticalAlignment = VerticalAlignment.Top });
        root.Children.Add(new Border { Name = "HeaderSparkleWallet", Width = Wallet.Width, Height = Wallet.Height, VerticalAlignment = VerticalAlignment.Top, HorizontalAlignment = HorizontalAlignment.Left, Margin = new(Wallet.Left, Wallet.Top, 0, 0) });
        var win = scope.Show(root);
        var layer = WinterLayer.Attach(win, root, WinterWindowKind.Panel)!;
        Dispatcher.UIThread.RunJobs(); layer.Wake(show: true);
        layer.Clock = clock; // jump to caller's clock (10 s), past the show's 2.5 s settle window
        layer.Tick(0.033f); layer.Tick(0.033f);
        return layer;
    }

    [Fact]
    public void MakeString_LeavesKeepClearBoxBare_AndKeepsOtherBulbsTwinkle()
    {
        var open = WinterLayer.MakeString(0, 1000, 30, 17.6f, 4, 11);
        var gapped = WinterLayer.MakeString(0, 1000, 30, 17.6f, 4, 11, new[] { Wallet });
        Assert.Equal(20, open.Bulbs.Count); Assert.Empty(open.Gaps);
        var gap = Assert.Single(gapped.Gaps); Assert.Equal(SKRect.Inflate(Wallet, WinterLayer.GapPad, WinterLayer.GapPad), gap);
        Assert.InRange(gapped.Bulbs.Count, 1, 19);
        Assert.DoesNotContain(gapped.Bulbs, b => gap.IntersectsWith(WinterLayer.BulbFootprint(b.X, b.Y)));
        foreach (var b in gapped.Bulbs) Assert.Contains(open.Bulbs, o => o.X == b.X && o.Ph == b.Ph && o.Sp == b.Sp);
    }

    [Fact]
    public void CalmPanel_PaintsFrostAndLights_GapsTheWallet_AndFadesOutWithTheSeason() => AvaloniaTestDispatcher.Run(() =>
    {
        using var scope = new WinterSettingsCardTests.WinterScope(new DateTime(2026, 12, 20));
        double now = 10; var layer = Calm(scope, () => now);
        Assert.True(layer.IsVisible && layer.LightsAlpha == 1 && layer.FrostAlpha == 1 && layer.FlakeCount == 0);
        Assert.False(layer.TimerRunning); // steady lights and still frost need no 30 fps clock
        var top = layer.Strings[0];
        Assert.Equal(SKRect.Inflate(Wallet, WinterLayer.GapPad, WinterLayer.GapPad), Assert.Single(top.Gaps));
        Assert.Equal(39f, top.Wire[0].Y, 0.01f); // under the title bar
        using (var surf = SKSurface.Create(new SKImageInfo(640, 360, SKColorType.Bgra8888, SKAlphaType.Premul)))
        {
            surf.Canvas.Clear(SKColors.Transparent); layer.Draw(surf, surf.Canvas);
            using var img = surf.Snapshot(); using var bmp = SKBitmap.FromImage(img);
            Assert.True(bmp.GetPixel(6, 354).Alpha > 0); // bottom-left frost
            Assert.Equal(0, bmp.GetPixel(320, 200).Alpha); // middle stays clear
        }
        CoreSettings.Current.WinterLook = false; WinterSeason.RaiseChanged();
        Assert.True(layer.IsVisible && layer.TimerRunning && layer.LightsAlpha > 0);
        for (int i = 0; i < 30; i++) layer.Tick(0.033f);
        Assert.True(layer.LightsAlpha == 0 && layer.FrostAlpha == 0 && !layer.IsVisible && !layer.TimerRunning && !layer.IdleRunning);
    });

    [Fact]
    public void BulbGlow_OverOpaqueContent_BlendsLikeAnOverlay_NotAddedToTheWindow() => AvaloniaTestDispatcher.Run(() =>
    {
        using var scope = new WinterSettingsCardTests.WinterScope(new DateTime(2026, 12, 20));
        double now = 10; var layer = Calm(scope, () => now);
        SKColor Paint(SKColor under)
        {
            using var surf = SKSurface.Create(new SKImageInfo(640, 360, SKColorType.Bgra8888, SKAlphaType.Premul));
            surf.Canvas.Clear(under); layer.Draw(surf, surf.Canvas);
            using var img = surf.Snapshot(); using var bmp = SKBitmap.FromImage(img);
            var b = layer.Strings[0].Bulbs.First(o => o.X is > 260 and < 380); // clear of the corner frost and the wallet
            return bmp.GetPixel((int)b.X + 10, (int)(b.Y + 6.4f)); // in the glow, beside the lamp
        }
        var glow = Paint(SKColors.Transparent); var grey = new SKColor(128, 128, 128);
        Assert.InRange((int)glow.Alpha, 20, 254);
        var got = Paint(grey); float a = glow.Alpha / 255f;
        // glow (unpremultiplied by GetPixel) laid SrcOver on grey, as WPF composites its own surface over the window
        int Over(byte c, byte g) => (int)MathF.Round(c * a + g * (1 - a));
        Assert.InRange((int)got.Red, Over(glow.Red, 128) - 3, Over(glow.Red, 128) + 3);
        Assert.InRange((int)got.Green, Over(glow.Green, 128) - 3, Over(glow.Green, 128) + 3);
        Assert.InRange((int)got.Blue, Over(glow.Blue, 128) - 3, Over(glow.Blue, 128) + 3);
    });

    [Fact]
    public void PointerWipe_HolesTheFrost_ThenItFreezesBackAfterTheDelay() => AvaloniaTestDispatcher.Run(() =>
    {
        using var scope = new WinterSettingsCardTests.WinterScope(new DateTime(2026, 12, 20));
        double now = 10; var layer = Calm(scope, () => now);
        using (var surf = SKSurface.Create(new SKImageInfo(640, 360, SKColorType.Bgra8888, SKAlphaType.Premul))) layer.Draw(surf, surf.Canvas); // builds the frost
        Assert.True(layer.WipeFrost(20, 20));
        int hole = layer.FrostHoleSum(0); Assert.True(hole > 0); Assert.Equal(0, layer.FrostHoleSum(3));
        for (int i = 0; i < 12; i++) { now += 0.25; layer.Tick(0.25f); } // 3 s: still inside RefreezeDelaySecs
        Assert.Equal(hole, layer.FrostHoleSum(0)); Assert.True(layer.IdleRunning && !layer.TimerRunning); // WPF WinterLayer.cs:331: the refreeze rides the idle clock
        for (int i = 0; i < 8; i++) { now += 0.25; layer.Tick(0.25f); }
        Assert.InRange(layer.FrostHoleSum(0), 1, hole - 1);
        for (int i = 0; i < 130; i++) { now += 0.25; layer.Tick(0.25f); }
        Assert.Equal(0, layer.FrostHoleSum(0)); Assert.False(layer.TimerRunning);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void UnhealedHole_DoesNotKeepTheClockRunning_OnceTheLookIsOff(bool stoodDown) => AvaloniaTestDispatcher.Run(() =>
    {
        using var scope = new WinterSettingsCardTests.WinterScope(new DateTime(2026, 12, 20));
        double now = 10; var layer = Calm(scope, () => now);
        using (var surf = SKSurface.Create(new SKImageInfo(640, 360, SKColorType.Bgra8888, SKAlphaType.Premul))) layer.Draw(surf, surf.Canvas); // builds the frost
        Assert.True(layer.WipeFrost(20, 20)); Assert.True(layer.FrostHoleSum(0) > 0);
        if (stoodDown) WinterSeason.AllowAmbientLoopsProvider = () => false;
        CoreSettings.Current.WinterLook = false; WinterSeason.RaiseChanged();
        for (int i = 0; i < 30; i++) { now += 0.033; layer.Tick(0.033f); }
        Assert.True(layer.FrostAlpha == 0 && layer.FrostHoleSum(0) > 0); // the hole never healed
        Assert.False(layer.TimerRunning || layer.IdleRunning || layer.IsVisible);
    });

    [Fact]
    public void UnhealedHole_WaitsWhileStoodDown_AndHealsAfterTheWake() => AvaloniaTestDispatcher.Run(() =>
    {
        using var scope = new WinterSettingsCardTests.WinterScope(new DateTime(2026, 12, 20));
        double now = 10; var layer = Calm(scope, () => now);
        using (var surf = SKSurface.Create(new SKImageInfo(640, 360, SKColorType.Bgra8888, SKAlphaType.Premul))) layer.Draw(surf, surf.Canvas); // builds the frost
        Assert.True(layer.WipeFrost(20, 20)); int hole = layer.FrostHoleSum(0); Assert.True(hole > 0);
        WinterSeason.AllowAmbientLoopsProvider = () => false; WinterSeason.RaiseChanged();
        Assert.True(layer.IsVisible && layer.FrostAlpha == 1);
        Assert.False(layer.TimerRunning); // WPF WinterLayer.cs:151-155: stood down, no fast clock
        WinterSeason.AllowAmbientLoopsProvider = () => true; now += 5; WinterSeason.RaiseChanged();
        Assert.True(layer.IdleRunning || layer.TimerRunning); // awake again; the refreeze itself rides whichever clock runs (WPF WinterLayer.cs:331)
        for (int i = 0; i < 4; i++) { now += 0.25; layer.Tick(0.25f); }
        Assert.InRange(layer.FrostHoleSum(0), 0, hole - 1);
    });

    /// <summary>WPF WinterLayer.cs:323-324 runs HealFrost on every tick, stood down included (the slow 1 s clock, dt
    /// capped at 0.1), so a wiped hole freezes back over slowly with no fast clock (audit c4 item 16).</summary>
    [Fact]
    public void WipedFrost_HealsSlowlyWhileStoodDown_OnTheSlowClock() => AvaloniaTestDispatcher.Run(() =>
    {
        var wpf = WpfMotionParityTests.Wpf("Services/Season/WinterLayer.cs");
        Assert.Contains("if (_aFrost > 0 && HealFrost(now, dt)) _dirty = true;", wpf);
        using var scope = new WinterSettingsCardTests.WinterScope(new DateTime(2026, 12, 20));
        double now = 10; var layer = Calm(scope, () => now);
        using (var surf = SKSurface.Create(new SKImageInfo(640, 360, SKColorType.Bgra8888, SKAlphaType.Premul))) layer.Draw(surf, surf.Canvas); // builds the frost
        Assert.True(layer.WipeFrost(20, 20)); int hole = layer.FrostHoleSum(0); Assert.True(hole > 0);
        WinterSeason.AllowAmbientLoopsProvider = () => false; WinterSeason.RaiseChanged();
        for (int i = 0; i < 12; i++) { now += 1; layer.Tick(0.1f); }    // the slow clock: one tick a second
        Assert.InRange(layer.FrostHoleSum(0), 1, hole - 1);
        Assert.False(layer.TimerRunning);
    });

    /// <summary>WPF WinterLayer.Paint.cs:349-353 paints the far dust (SnowScene.PaintBack) before the caps and the light
    /// strings, and only the near snow after them; audit c4 item 15 found every flake here in one pass over the lights.
    /// The layer's own frame must equal "dust, then lights" drawn as two passes, never "lights, then dust".</summary>
    [Fact]
    public void FarDust_DrawsUnderTheLightStrings_AsWpfPaintsIt() => AvaloniaTestDispatcher.Run(() =>
    {
        var wpf = WpfMotionParityTests.Wpf("Services/Season/WinterLayer.Paint.cs");
        Assert.True(wpf.IndexOf("_scene.PaintBack(e.Surface, cv);", StringComparison.Ordinal) < wpf.IndexOf("if (_aLights > 0) foreach (var st in _strings) DrawString(", StringComparison.Ordinal));
        using var scope = new WinterSettingsCardTests.WinterScope(new DateTime(2026, 12, 20));
        double now = 10; var layer = Calm(scope, () => now);
        const System.Reflection.BindingFlags F = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        void Set(string name, object v) => typeof(WinterLayer).GetField(name, F)!.SetValue(layer, v);
        var fall = (SnowFall)typeof(WinterLayer).GetField("_fall", F)!.GetValue(layer)!;
        var b = layer.Strings[0].Bulbs.First(o => o.X is > 260 and < 380);   // clear of the corner frost and the wallet
        float px = b.X - MathF.Sin(b.Ang) * 10 * SnowLedge.P, py = b.Y + MathF.Cos(b.Ang) * 10 * SnowLedge.P;   // in the lamp
        SKColor Render(params (bool Dust, bool Lights)[] passes)
        {
            using var surf = SKSurface.Create(new SKImageInfo(640, 360, SKColorType.Bgra8888, SKAlphaType.Premul));
            surf.Canvas.Clear(SKColors.Transparent);
            foreach (var (dust, lights) in passes)
            {
                fall.Count = dust ? 1 : 0;
                fall.Flakes[0] = new SnowFlake { X = px, Y = py, Size = 6, A = 1, Band = 0 };
                Set("_fallA", dust ? 1f : 0f); Set("_aLights", lights ? 1f : 0f); Set("_aFrost", 0f); Set("_capsA", 0f);
                layer.Draw(surf, surf.Canvas);
            }
            using var img = surf.Snapshot(); using var bmp = SKBitmap.FromImage(img);
            return bmp.GetPixel((int)px, (int)py);
        }
        var frame = Render((true, true));
        var dustThenLights = Render((true, false), (false, true));
        var lightsThenDust = Render((false, true), (true, false));
        int Diff(SKColor x, SKColor y) => Math.Max(Math.Max(Math.Abs(x.Red - y.Red), Math.Abs(x.Green - y.Green)), Math.Max(Math.Abs(x.Blue - y.Blue), Math.Abs(x.Alpha - y.Alpha)));
        Assert.True(Diff(dustThenLights, lightsThenDust) > 20, $"the two orders must differ here: {dustThenLights} vs {lightsThenDust}");
        Assert.InRange(Diff(frame, dustThenLights), 0, 3);
    });

    [Fact]
    public void Panic_DropsFrostAndLightsAtOnce_AndTheyEaseBackAfterTheHold() => AvaloniaTestDispatcher.Run(() =>
    {
        using var scope = new WinterSettingsCardTests.WinterScope(new DateTime(2026, 12, 20));
        double now = 10; var layer = Calm(scope, () => now);
        WinterSeason.RaisePanic();
        Assert.True(layer.LightsAlpha == 0 && layer.FrostAlpha == 0 && !layer.IsVisible);
        using (var surf = SKSurface.Create(new SKImageInfo(640, 360, SKColorType.Bgra8888, SKAlphaType.Premul)))
        {
            surf.Canvas.Clear(SKColors.Transparent); layer.Draw(surf, surf.Canvas);
            using var img = surf.Snapshot(); using var bmp = SKBitmap.FromImage(img);
            Assert.True(bmp.Pixels.All(p => p.Alpha == 0));
        }
        now += 5; layer.Wake(show: true); Assert.True(layer.LightsAlpha == 0 && !layer.IsVisible);
        now += 20; layer.Wake(); Assert.True(layer.IsVisible && layer.TimerRunning);
    });
}
