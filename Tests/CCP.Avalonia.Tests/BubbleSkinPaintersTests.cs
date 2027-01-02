using System;
using System.Linq;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.BubbleCore;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using SkiaSharp;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>The shop bubble skins on the shared skin path (WPF Services/Compositor/BubbleLayer.Skins.cs and
/// BubbleLayer.Skins.{Heart,Spiral,Marble,Disco,Frost}.cs): a worn skin reaches a new bubble, its painter draws
/// something other than the soap sprite, its pop hands exactly one burst over that paints, and panic clears it.</summary>
public sealed class BubbleSkinPaintersTests
{
    private const int Seed = 20261117;

    /// <summary>A plain grey glass disc standing in for bubble.png, the size of the sprite at glass radius 60.</summary>
    private static SKImage Sprite()
    {
        using var surface = SKSurface.Create(new SKImageInfo(168, 168, SKColorType.Rgba8888, SKAlphaType.Premul));
        using var p = new SKPaint { IsAntialias = true, Color = new SKColor(200, 200, 200, 120) };
        surface.Canvas.Clear(SKColors.Transparent);
        surface.Canvas.DrawCircle(84, 84, 80, p);
        return surface.Snapshot();
    }

    private static SKBitmap Pixels(SKSurface s) { using var img = s.Snapshot(); return SKBitmap.FromImage(img); }

    private static int Differs(SKBitmap a, SKBitmap b) =>
        Enumerable.Range(0, a.Width * a.Height).Count(i =>
        {
            SKColor p = a.GetPixel(i % a.Width, i / a.Width), q = b.GetPixel(i % a.Width, i / a.Width);
            return Math.Abs(p.Red - q.Red) + Math.Abs(p.Green - q.Green) + Math.Abs(p.Blue - q.Blue) + Math.Abs(p.Alpha - q.Alpha) > 12;
        });

    [Theory]
    [InlineData(BubbleSkinIds.Champagne)]
    [InlineData(BubbleSkinIds.Heart)]
    [InlineData(BubbleSkinIds.Spiral)]
    [InlineData(BubbleSkinIds.Marble)]
    [InlineData(BubbleSkinIds.Disco)]
    [InlineData(BubbleSkinIds.Frost)]
    public void TheSkinIsWornDrawnAndItsPopBurstsOnce(string skin) => AvaloniaTestDispatcher.Run(() =>
    {
        EnsureApp();
        var oldWorn = BubbleSkinChoice.Worn;
        using var sprite = Sprite();
        var paint = new BubbleOverlay.SkinPainter();
        using var surface = SKSurface.Create(new SKImageInfo(240, 240, SKColorType.Rgba8888, SKAlphaType.Premul));
        var c = surface.Canvas;
        try
        {
            // Worn: a new ambient bubble wears it (and Disco takes the mod's hues).
            BubbleSkinChoice.Worn = () => skin;
            var spawned = BubbleOverlay.CreateAmbient(0, new PixelRect(0, 0, 1280, 720), 1, new AppSettings { BubbleTriggersEnabled = false }, null, true, new Random(1));
            Assert.Equal(skin, spawned.Skin);
            Assert.Equal(skin == BubbleSkinIds.Disco, spawned.SkinPalette != null);

            // Drawn: the living body is not the soap sprite.
            c.Clear(SKColors.Transparent);
            c.DrawImage(sprite, new SKRect(36, 36, 204, 204), new SKSamplingOptions(SKFilterMode.Linear), null);
            using var soap = Pixels(surface);
            using var art = skin == BubbleSkinIds.Spiral ? BubbleOverlay.SkinPainter.SpiralArt(Seed, 60) : null;
            c.Clear(SKColors.Transparent);
            paint.DrawBody(c, skin, Seed, 1.3, 1, 120, 120, 60, 1, art, sprite, skin == BubbleSkinIds.Disco ? DiscoPalette.Fallback : null);
            using var body = Pixels(surface);
            int changed = Differs(soap, body);
            Assert.True(changed > 300, $"{skin}: {changed} pixels differ from the soap sprite");

            // Bursts once: a real pop hands one burst over, with the Spiral's weave.
            BubbleOverlay.Field.Bubbles.Clear();
            var b = new AmbientBubble { X = 100, Y = 100, Size = 160, Screen = 0, Skin = skin, SkinSeed = Seed, SkinStartMs = Environment.TickCount64 };
            BubbleOverlay.Field.Bubbles.Add(b);
            var weave = BubbleOverlay.ArtFor(b, 57);
            Assert.Equal(skin == BubbleSkinIds.Spiral, weave != null);
            b.Popping = true;
            BubbleOverlay.StepSkins();
            BubbleOverlay.StepSkins();
            var fx = Assert.Single(BubbleOverlay.SkinBursts);
            Assert.Equal(BubbleSkins.PreBurst(skin, false) > 0, b.SkinBodyHanded);
            if (weave != null) { Assert.Same(weave, fx.Art); Assert.Empty(BubbleOverlay.SkinArts); }

            // The burst paints: the dying body through its pre-burst, then its particles.
            if (fx.Pre > 0)
            {
                c.Clear(SKColors.Transparent);
                new BubbleOverlay.SkinOp(fx, fx.Pre * .6, 120, 120, 60, new Rect(0, 0, 240, 240)).Paint(c, 1);
                using var dying = Pixels(surface);
                Assert.Contains(dying.Pixels, p => p.Alpha > 0);
            }
            c.Clear(SKColors.Transparent);
            new BubbleOverlay.SkinOp(fx, fx.Pre + .15, 120, 120, 60, new Rect(0, 0, 240, 240)).Paint(c, 1);
            using var burst = Pixels(surface);
            int lit = burst.Pixels.Count(p => p.Alpha > 0);
            Assert.True(lit > 40, $"{skin}: burst pixels: {lit}");

            // Panic clears the burst and frees its weave.
            PanicSurfaces.All.Single(p => p.Id == "bubble-host").Stop(null);
            Assert.Empty(BubbleOverlay.SkinBursts);
            if (weave != null) Assert.Null(weave.A);
        }
        finally
        {
            BubbleSkinChoice.Worn = oldWorn;
            BubbleOverlay.Stop();
            BubbleOverlay.Field.Bubbles.Clear();
            BubbleOverlay.ClearSkinFx();
        }
    });

    [Fact]
    public void TheFieldDrawsAChampagneBubbleOnItsGoldTintedSprite() => AvaloniaTestDispatcher.Run(() =>
    {
        EnsureApp();
        var oldImage = BubbleOverlay.Image;
        var w = new BubbleOverlayWindow(0, new PixelRect(0, 0, 300, 300), 1);
        try
        {
            // A grey opaque sprite: soap draws it grey, the gold film warms it (WPF ShellTint, SrcATop).
            var grey = new WriteableBitmap(new PixelSize(100, 100), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
            using (var fb = grey.Lock())
                for (int i = 0; i < 100 * 100; i++) Marshal.WriteInt32(fb.Address, i * 4, unchecked((int)0xFFC8C8C8));
            BubbleOverlay.Image = grey;
            BubbleOverlay.Field.Bubbles.Clear();
            BubbleOverlay.Field.Bubbles.Add(new AmbientBubble { X = 50, Y = 50, Size = 200, Screen = 0, Skin = BubbleSkinIds.Champagne, SkinSeed = Seed, SkinStartMs = Environment.TickCount64 });
            var layer = (Control)w.Content!;
            layer.Measure(new Size(300, 300)); layer.Arrange(new Rect(0, 0, 300, 300));
            using var image = new RenderTargetBitmap(new PixelSize(300, 300));
            image.Render(layer);
            var buf = Marshal.AllocHGlobal(4);
            try
            {
                image.CopyBgraPixels(new PixelRect(70, 150, 1, 1), buf, 4, 4);   // inside the sprite, outside the wine
                var v = unchecked((uint)Marshal.ReadInt32(buf));   // BGRA premultiplied
                byte a = (byte)(v >> 24), r = (byte)(v >> 16), b = (byte)v;
                Assert.True(a > 200 && r > b + 25, $"gold-tinted sprite, got A{a} R{r} B{b}");
            }
            finally { Marshal.FreeHGlobal(buf); }
        }
        finally
        {
            BubbleOverlay.Image = oldImage;
            BubbleOverlay.Field.Bubbles.Clear();
            w.Close();
        }
    });

    private static void EnsureApp()
    {
        if (Application.Current is null)
            AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>().UseSkia().WithInterFont().With(AppFonts.Options()).ConfigureFonts(AppFonts.Register)
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
    }
}
