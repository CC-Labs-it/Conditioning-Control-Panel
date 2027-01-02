using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Controls;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using Xunit;

namespace CCP.Avalonia.Tests;

public sealed class VaultMotesTests
{
    [Fact]
    public Task MotesSpawnInTierColoursRespectGatesAndClearOnStop() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        if (Application.Current is null)
            ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp().UseSkia()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        var s = CoreSettings.Current;
        s.MotionLevel = MotionLevel.Full; s.PerformanceMode = false; s.AutoPerformanceMode = false;
        var fx = new AmbientFxCanvas();
        fx.Arrange(new Rect(0, 0, 600, 400));
        fx.StartLayers(AmbientFxLayers.VaultMotes);
        fx.SetVaultZones(new[] { new VaultZone(new Rect(50, 100, 300, 150), Color.Parse("#6FE8FF"), true) });
        for (int i = 0; i < 30; i++) fx.StepVault(0.05f);
        Assert.InRange(fx.VaultMoteCount, 30, 40);
        var motes = ((Array)Field(fx, "_vault")).Cast<object>().Take(fx.VaultMoteCount).ToList();
        Assert.Contains(motes, m => (uint)Field(m, "Rgb") == 0x6FE8FF && (bool)Field(m, "Diamond"));
        using (var bitmap = new global::Avalonia.Media.Imaging.RenderTargetBitmap(new PixelSize(600, 400)))
        {
            bitmap.Render(fx);
            var pixels = new byte[600 * 400 * 4];
            var pin = System.Runtime.InteropServices.GCHandle.Alloc(pixels, System.Runtime.InteropServices.GCHandleType.Pinned);
            try { bitmap.CopyPixels(new PixelRect(0, 0, 600, 400), pin.AddrOfPinnedObject(), pixels.Length, 600 * 4); }
            finally { pin.Free(); }
            Assert.Contains(pixels, b => b != 0);
        }
        Set(fx, "_liveBudget", 3);
        fx.StepVault(0.05f);
        Assert.Equal(6, fx.VaultMoteCount);
        Set(fx, "_fogOnly", true);
        fx.StepVault(0.05f);
        Assert.Equal(0, fx.VaultMoteCount);
        Set(fx, "_fogOnly", false); Set(fx, "_liveBudget", 60);
        s.MotionLevel = MotionLevel.Reduced;
        for (int i = 0; i < 80; i++) fx.StepVault(0.05f);
        Assert.InRange(fx.VaultMoteCount, 1, 14);
        Assert.True((bool)typeof(AmbientFxCanvas).GetMethod("ReducedVaultMayRun", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(fx, null)!);
        s.MotionLevel = MotionLevel.Off;
        fx.StepVault(0.05f); Assert.Equal(0, fx.VaultMoteCount);
        s.MotionLevel = MotionLevel.Full;
        fx.StepVault(0.5f); Assert.True(fx.VaultMoteCount > 0);
        fx.Stop(); Assert.Equal(0, fx.VaultMoteCount); Assert.False(fx.IsTicking);
        fx.StartLayers(AmbientFxLayers.DustField);
        fx.StepVault(1); Assert.Equal(0, fx.VaultMoteCount);
        return Task.CompletedTask;
    });

    [Fact]
    public Task VaultLayerGuardSkipsDrawWhenFlagCleared() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        EnsureSkiaHeadless();
        var provider = CoreSettings.ServiceProvider;
        var dir = Directory.CreateTempSubdirectory("ccp-vault-guard");
        var settings = new SettingsService(Path.Combine(dir.FullName, "settings.json"));
        try
        {
            CoreSettings.ServiceProvider = () => settings;
            var s = settings.Current;
            s.MotionLevel = MotionLevel.Full; s.PerformanceMode = false; s.AutoPerformanceMode = false;
            var fx = new AmbientFxCanvas();
            fx.Arrange(new Rect(0, 0, 200, 200));
            var cfg = new AmbientFxConfig { Layers = AmbientFxLayers.VaultMotes };
            fx.StartLayers(cfg);
            for (int i = 0; i < 30; i++) fx.StepVault(0.05f);
            Assert.True(fx.VaultMoteCount > 0);
            cfg.Layers = AmbientFxLayers.None;
            var pixels = RenderPixels(fx, 200, 200);
            Assert.DoesNotContain(pixels, b => b != 0);
            fx.Stop();
        }
        finally
        {
            CoreSettings.ServiceProvider = provider;
            dir.Delete(true);
        }
        return Task.CompletedTask;
    });

    [Fact]
    public Task VaultMotesAddHaloCoreAndGlintInIsolatedSkiaLayer() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        EnsureSkiaHeadless();
        var fx = new AmbientFxCanvas();
        fx.Arrange(new Rect(0, 0, 100, 100));
        fx.StartLayers(AmbientFxLayers.VaultMotes);

        // A mote at the end of its life (envelope 0) adds no draw operation.
        var spent = MakeMote(fx, 0.5f, 0.5f, 10f, 0f, 0f, 0xFFD27A, false);
        spent.GetType().GetField("Life")!.SetValue(spent, 2f);
        SeedMotes(fx, spent);
        Assert.DoesNotContain(RenderPixels(fx, 100, 100), b => b != 0);

        // Circle mote: additive halo + core alpha exceeds SrcOver (~161) and lands near 191.
        SeedMotes(fx, MakeMote(fx, 0.5f, 0.5f, 10f, 0f, 0f, 0xFFD27A, false));
        var circleCenter = PixelAt(RenderPixels(fx, 100, 100), 100, 50, 50);
        Assert.InRange(circleCenter.A, 188, 195);

        // Two overlapping circle motes: halo-only pixels outside the core double additively.
        SeedMotes(fx, MakeMote(fx, 0.5f, 0.5f, 10f, 1.0f, 0f, 0xFFD27A, false));
        var oneHalo = PixelAt(RenderPixels(fx, 100, 100), 100, 58, 50);
        SeedMotes(fx,
            MakeMote(fx, 0.5f, 0.5f, 10f, 1.0f, 0f, 0xFFD27A, false),
            MakeMote(fx, 0.5f, 0.5f, 10f, 1.0f, 0f, 0xFFD27A, false));
        var twoHalo = PixelAt(RenderPixels(fx, 100, 100), 100, 58, 50);
        Assert.InRange(twoHalo.A, oneHalo.A * 2 - 2, oneHalo.A * 2 + 2);
        Assert.True(twoHalo.A > oneHalo.A + oneHalo.A * (255 - oneHalo.A) / 255 + 4);

        // Diamond mote without glint: taller than wide, additive center.
        SeedMotes(fx, MakeMote(fx, 0.5f, 0.5f, 10f, 0f, 0f, 0x6FE8FF, true));
        var diamondPixels = RenderPixels(fx, 100, 100);
        Assert.InRange(PixelAt(diamondPixels, 100, 50, 50).A, 188, 195);
        Assert.True(PixelAt(diamondPixels, 100, 50, 42).A >= 150);
        Assert.True(PixelAt(diamondPixels, 100, 58, 50).A < 60);

        // Diamond mote at peak twinkle: 4-point glint adds onto halo and saturates center R.
        SeedMotes(fx, MakeMote(fx, 0.5f, 0.5f, 10f, MathF.PI / 2f, 0f, 0x6FE8FF, true));
        var glintPixels = RenderPixels(fx, 100, 100);
        Assert.Equal(255, PixelAt(glintPixels, 100, 50, 50).R);
        Assert.True(PixelAt(glintPixels, 100, 60, 50).A >= 235);
        var glintTip = PixelAt(glintPixels, 100, 50, 72);
        Assert.True(glintTip.A >= 170);
        Assert.Equal(glintTip.R, glintTip.G);
        Assert.Equal(glintTip.G, glintTip.B);

        // Layer isolation: motes composite SrcOver an opaque background instead of adding to it.
        var host = new Grid { Width = 100, Height = 100 };
        host.Children.Add(new Border { Background = new SolidColorBrush(Color.FromRgb(30, 80, 140)) });
        host.Children.Add(fx);
        host.Measure(new Size(100, 100));
        host.Arrange(new Rect(0, 0, 100, 100));
        SeedMotes(fx, MakeMote(fx, 0.5f, 0.5f, 10f, 0f, 0f, 0xC86432, false));
        var overBg = PixelAt(RenderPixels(host, 100, 100), 100, 50, 50);
        Assert.True(overBg.B < 100);
        Assert.True(overBg.R > 100);
        return Task.CompletedTask;
    });

    private static void EnsureSkiaHeadless()
    {
        if (Application.Current is null)
            ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp().UseSkia()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
    }

    private static byte[] RenderPixels(Control control, int width, int height)
    {
        using var bitmap = new global::Avalonia.Media.Imaging.RenderTargetBitmap(new PixelSize(width, height));
        bitmap.Render(control);
        var pixels = new byte[width * height * 4];
        var pin = System.Runtime.InteropServices.GCHandle.Alloc(pixels, System.Runtime.InteropServices.GCHandleType.Pinned);
        try { bitmap.CopyBgraPixels(new PixelRect(0, 0, width, height), pin.AddrOfPinnedObject(), pixels.Length, width * 4); }
        finally { pin.Free(); }
        return pixels;
    }

    private static (byte R, byte G, byte B, byte A) PixelAt(byte[] pixels, int width, int x, int y)
    {
        int i = (y * width + x) * 4;
        return (pixels[i + 2], pixels[i + 1], pixels[i], pixels[i + 3]);
    }

    private static object MakeMote(AmbientFxCanvas fx, float x, float y, float sizePx, float phase, float spin, uint rgb, bool diamond)
    {
        var type = typeof(AmbientFxCanvas).GetNestedType("VMote", BindingFlags.NonPublic)!;
        object mote = Activator.CreateInstance(type)!;
        type.GetField("X")!.SetValue(mote, x);
        type.GetField("Y")!.SetValue(mote, y);
        type.GetField("Life")!.SetValue(mote, 1f);
        type.GetField("Max")!.SetValue(mote, 2f);
        type.GetField("SizePx")!.SetValue(mote, sizePx);
        type.GetField("Phase")!.SetValue(mote, phase);
        type.GetField("Spin")!.SetValue(mote, spin);
        type.GetField("Rgb")!.SetValue(mote, rgb);
        type.GetField("Diamond")!.SetValue(mote, diamond);
        return mote;
    }

    private static void SeedMotes(AmbientFxCanvas fx, params object[] motes)
    {
        var type = typeof(AmbientFxCanvas).GetNestedType("VMote", BindingFlags.NonPublic)!;
        var array = Array.CreateInstance(type, motes.Length);
        for (int i = 0; i < motes.Length; i++) array.SetValue(motes[i], i);
        Set(fx, "_vault", array);
        Set(fx, "_vaultN", motes.Length);
    }

    private static object Field(object o, string name) => o.GetType().GetField(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!.GetValue(o)!;
    private static void Set(object o, string name, object value) => o.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(o, value);
}
