using System;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Controls;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Models;
using Xunit;

namespace CCP.Avalonia.Tests;

public class AmbientFxSkiaCompositingTests
{
    private const int Size = 200;
    private static readonly MethodInfo StepDust = typeof(AmbientFxCanvas).GetMethod("StepDust", BindingFlags.Instance | BindingFlags.NonPublic)!;
    private static readonly MethodInfo StepBurst = typeof(AmbientFxCanvas).GetMethod("StepBurst", BindingFlags.Instance | BindingFlags.NonPublic)!;
    private static readonly FieldInfo SheenT = typeof(AmbientFxCanvas).GetField("_sheenT", BindingFlags.Instance | BindingFlags.NonPublic)!;
    private static readonly FieldInfo Faults = typeof(AmbientFxCanvas).GetField("_faults", BindingFlags.Instance | BindingFlags.NonPublic)!;

    private static Task WithFullMotion(Action body) => AvaloniaTestDispatcher.RunAsync(() =>
    {
        LifecycleTestPump.Setup();
        var s = CoreSettings.Current;
        var prev = (s.MotionLevel, s.PerformanceMode, s.AutoPerformanceMode, s.GentleVisuals, UiMotionPreference.OsProbe);
        try
        {
            (s.MotionLevel, s.PerformanceMode, s.AutoPerformanceMode, s.GentleVisuals) = (MotionLevel.Full, false, false, false);
            UiMotionPreference.OsProbe = () => true;
            body();
        }
        finally { (s.MotionLevel, s.PerformanceMode, s.AutoPerformanceMode, s.GentleVisuals, UiMotionPreference.OsProbe) = prev; }
        return Task.CompletedTask;
    });

    private static byte[] RenderPixels(Control host)
    {
        using var bmp = new RenderTargetBitmap(new PixelSize(Size, Size));
        bmp.Render(host);
        var px = new byte[Size * Size * 4];
        var pin = GCHandle.Alloc(px, GCHandleType.Pinned);
        try { bmp.CopyBgraPixels(new PixelRect(0, 0, Size, Size), pin.AddrOfPinnedObject(), px.Length, Size * 4); }
        finally { pin.Free(); }
        return px;
    }

    private static (AmbientFxCanvas Canvas, Border Host) CreateHost()
    {
        var canvas = new AmbientFxCanvas { Width = Size, Height = Size };
        var host = new Border { Width = Size, Height = Size, Background = Brushes.Transparent, Child = canvas };
        host.Measure(new Size(Size, Size)); host.Arrange(new Rect(0, 0, Size, Size));
        return (canvas, host);
    }
    private static void StepLayer(AmbientFxCanvas canvas, AmbientFxLayers layer, bool burst)
    {
        canvas.PrimeEdgeForTests(60);
        if ((layer & AmbientFxLayers.DustField) != 0) for (int i = 0; i < 16; i++) StepDust.Invoke(canvas, new object[] { 0.25f });
        if ((layer & AmbientFxLayers.Embers) != 0) for (int i = 0; i < 20; i++) canvas.StepEmbers(0.25f);
        if ((layer & AmbientFxLayers.EdgeDrift) != 0) for (int i = 0; i < 10; i++) canvas.StepEdge(0.65f);
        if ((layer & AmbientFxLayers.SheenSweep) != 0) SheenT.SetValue(canvas, 0.75f);
        if (burst) { canvas.Burst(Size / 2.0, Size / 2.0, Colors.White, 60); StepBurst.Invoke(canvas, new object[] { 0.20f }); }
    }

    [Theory]
    [InlineData(AmbientFxLayers.AuroraWash, false), InlineData(AmbientFxLayers.FogDrift, false)]
    [InlineData(AmbientFxLayers.DustField, false), InlineData(AmbientFxLayers.Embers, false)]
    [InlineData(AmbientFxLayers.EdgeDrift, false), InlineData(AmbientFxLayers.SheenSweep, false)]
    [InlineData(AmbientFxLayers.None, true)]
    public Task LayerSharesSkiaPlusCompositingWithGlowBreath(AmbientFxLayers layer, bool burst) => WithFullMotion(() =>
    {
        var (canvas, host) = CreateHost();
        var cfg = new AmbientFxConfig { Layers = AmbientFxLayers.GlowBreath | layer, GlowRadius = 1.5, Intensity = 1.5, Tint = Colors.White };
        canvas.StartLayers(cfg); StepLayer(canvas, layer, burst);
        var both = RenderPixels(host);
        cfg.Layers = layer; var onlyLayer = RenderPixels(host);
        if (burst) canvas.Stop();
        cfg.Layers = AmbientFxLayers.GlowBreath;
        if (burst) canvas.StartLayers(cfg);
        var onlyGlow = RenderPixels(host);

        int bestIdx = -1, bestScore = 0;
        for (int i = 3; i < both.Length; i += 4)
            if (onlyLayer[i] >= 20 && onlyGlow[i] >= 40 && onlyLayer[i] + onlyGlow[i] <= 235 && onlyLayer[i] * onlyGlow[i] > bestScore)
                (bestScore, bestIdx) = (onlyLayer[i] * onlyGlow[i], i);
        Assert.True(bestIdx >= 0, $"no overlap pixel for layer={layer} burst={burst}");
        int aL = onlyLayer[bestIdx], aG = onlyGlow[bestIdx], aB = both[bestIdx];
        int expectedPlus = aL + aG, expectedOver = aL + aG - (aL * aG) / 255;
        Assert.True(expectedPlus - expectedOver >= 6);
        Assert.InRange(aB, expectedPlus - 3, expectedPlus + 3);
        Assert.True(aB > expectedOver + 3, $"layer={layer} burst={burst} composited SourceOver ({aB}) instead of Plus ({expectedPlus})");
    });

    [Fact]
    public Task SharedPlusLayerIsolatesBackgroundGlowCoreAndSheenAngle() => WithFullMotion(() =>
    {
        var (canvas, host) = CreateHost();
        var all = AmbientFxLayers.AuroraWash | AmbientFxLayers.FogDrift | AmbientFxLayers.GlowBreath
                | AmbientFxLayers.DustField | AmbientFxLayers.Embers | AmbientFxLayers.EdgeDrift | AmbientFxLayers.SheenSweep;
        canvas.StartLayers(new AmbientFxConfig { Layers = all, GlowRadius = 0.8, Intensity = 1.0, Tint = Colors.White });
        StepLayer(canvas, all, burst: true);

        var fg = RenderPixels(host);
        var bg = Color.FromRgb(30, 80, 140);
        host.Background = new SolidColorBrush(bg);
        var onBg = RenderPixels(host);
        Assert.Equal(0, (int)Faults.GetValue(canvas)!);
        int idx = (Size / 2 * Size + Size / 2) * 4, fgA = fg[idx + 3];
        Assert.InRange(fgA, 80, 245);
        byte[] bgC = { bg.B, bg.G, bg.R };
        for (int c = 0; c < 3; c++) Assert.InRange(onBg[idx + c], fg[idx + c] + bgC[c] * (255 - fgA) / 255 - 3, fg[idx + c] + bgC[c] * (255 - fgA) / 255 + 3);

        // GlowBreath uses WPF 0.28 core stop (AmbientFxCanvas.cs:1460) and SheenSweep tilts 18 deg (AmbientFxCanvas.cs:1369).
        host.Background = Brushes.Transparent; canvas.Stop();
        canvas.StartLayers(new AmbientFxConfig { Layers = AmbientFxLayers.GlowBreath, GlowRadius = 0.5, Intensity = 1.0, Tint = Colors.White });
        var glow = RenderPixels(host);
        int centerA = glow[(100 * Size + 100) * 4 + 3];
        Assert.True(centerA >= 55);
        Assert.InRange(glow[(100 * Size + 124) * 4 + 3], centerA - 2, centerA + 2);
        canvas.StartLayers(new AmbientFxConfig { Layers = AmbientFxLayers.SheenSweep, Intensity = 1.5 });
        SheenT.SetValue(canvas, 0.75f);
        var sheen = RenderPixels(host);
        Assert.True(sheen[(20 * Size + 126) * 4 + 3] > sheen[(20 * Size + 74) * 4 + 3] + 20);
    });
}
