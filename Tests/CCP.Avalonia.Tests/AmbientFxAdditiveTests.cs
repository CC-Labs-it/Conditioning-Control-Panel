using System;
using Avalonia.Media;
using ConditioningControlPanel.Avalonia.Controls;
using SkiaSharp;
using Xunit;

namespace CCP.Avalonia.Tests;

public class AmbientFxAdditiveTests
{
    [Fact]
    public void OverlappingFogPuffsAddTheirPixels()
    {
        var puff = new AmbientFxCanvas.FogSprite(32, 32, 48, 0.25f);
        SKColor Pixel(params AmbientFxCanvas.FogSprite[] sprites)
        {
            using var surface = SKSurface.Create(new SKImageInfo(64, 64));
            surface.Canvas.Clear(SKColors.Transparent);
            AmbientFxCanvas.PaintFog(surface.Canvas, sprites, Colors.White, new SKRect(0, 0, 64, 64));
            using var image = surface.Snapshot();
            using var bitmap = SKBitmap.FromImage(image);
            return bitmap.GetPixel(32, 32);
        }
        var one = Pixel(puff);
        var two = Pixel(puff, puff);
        Assert.InRange(two.Alpha, one.Alpha * 2 - 1, one.Alpha * 2 + 1);
        Assert.True(two.Alpha > one.Alpha + one.Alpha * (255 - one.Alpha) / 255 + 4);
    }
    [Fact]
    public void FogCompositesOverOpaqueBackgroundRatherThanAddingToIt()
    {
        var puff = new AmbientFxCanvas.FogSprite(32, 32, 48, 0.25f);
        var bounds = new SKRect(0, 0, 64, 64);
        var background = new SKColor(30, 80, 140);
        using var layer = SKSurface.Create(new SKImageInfo(64, 64));
        layer.Canvas.Clear(SKColors.Transparent);
        AmbientFxCanvas.PaintFog(layer.Canvas, new[] { puff, puff }, Colors.White, bounds);
        using var fog = layer.Snapshot();
        using var expected = SKSurface.Create(new SKImageInfo(64, 64));
        expected.Canvas.Clear(background);
        expected.Canvas.DrawImage(fog, 0, 0);
        using var actual = SKSurface.Create(new SKImageInfo(64, 64));
        actual.Canvas.Clear(background);
        AmbientFxCanvas.PaintFog(actual.Canvas, new[] { puff, puff }, Colors.White, bounds);
        using var expectedImage = expected.Snapshot();
        using var actualImage = actual.Snapshot();
        using var expectedBitmap = SKBitmap.FromImage(expectedImage);
        using var actualBitmap = SKBitmap.FromImage(actualImage);
        Assert.Equal(expectedBitmap.GetPixel(32, 32), actualBitmap.GetPixel(32, 32));
        Assert.NotEqual(background, actualBitmap.GetPixel(32, 32));
    }

    [Fact]
    public void UpscaledSpriteSamplesSmoothlyLikeWpfMediumQuality()
    {
        // WPF FilterQuality.Medium (AmbientFxCanvas.cs:363); nearest sampling leaves 5 px steps at 5x scale.
        using var surface = SKSurface.Create(new SKImageInfo(640, 640));
        surface.Canvas.Clear(SKColors.Transparent);
        AmbientFxCanvas.PaintFog(surface.Canvas, new[] { new AmbientFxCanvas.FogSprite(320, 320, 640, 1f) }, Colors.White, new SKRect(0, 0, 640, 640));
        using var image = surface.Snapshot();
        using var bitmap = SKBitmap.FromImage(image);
        int run = 1, maxRun = 1;
        for (int x = 341; x < 560; x++)
        {
            run = bitmap.GetPixel(x, 320).Alpha == bitmap.GetPixel(x - 1, 320).Alpha ? run + 1 : 1;
            maxRun = Math.Max(maxRun, run);
        }
        Assert.InRange(maxRun, 1, 3);
    }

    [Fact]
    public void BankTokenCoreAndHaloAddOnTransparentSurface()
    {
        var sprites = new System.Collections.Generic.List<AmbientFxCanvas.FogSprite>();
        AmbientFxCanvas.AddTokenSprites(sprites, 32, 32, 24, 0.3f, 0.5f);
        Assert.Equal(2, sprites.Count);
        Assert.True(sprites[0].Size > sprites[1].Size);
        using var surface = SKSurface.Create(new SKImageInfo(64, 64));
        surface.Canvas.Clear(SKColors.Transparent);
        AmbientFxCanvas.PaintFog(surface.Canvas, sprites.ToArray(), Colors.White, new SKRect(0, 0, 64, 64));
        using var image = surface.Snapshot();
        using var bitmap = SKBitmap.FromImage(image);
        var combined = bitmap.GetPixel(32, 32).Alpha;
        using var single = SKSurface.Create(new SKImageInfo(64, 64));
        single.Canvas.Clear(SKColors.Transparent);
        AmbientFxCanvas.PaintFog(single.Canvas, new[] { sprites[1] }, Colors.White, new SKRect(0, 0, 64, 64));
        using var singleImage = single.Snapshot();
        using var singleBitmap = SKBitmap.FromImage(singleImage);
        var coreAlpha = singleBitmap.GetPixel(32, 32).Alpha;
        using var halo = SKSurface.Create(new SKImageInfo(64, 64));
        halo.Canvas.Clear(SKColors.Transparent);
        AmbientFxCanvas.PaintFog(halo.Canvas, new[] { sprites[0] }, Colors.White, new SKRect(0, 0, 64, 64));
        using var haloImage = halo.Snapshot();
        using var haloBitmap = SKBitmap.FromImage(haloImage);
        var haloAlpha = haloBitmap.GetPixel(32, 32).Alpha;
        Assert.InRange(combined, coreAlpha + haloAlpha - 1, coreAlpha + haloAlpha + 1);
    }

    private static SKBitmap RenderReferenceWithFullBoundsSaveLayer(int w, int h, SKColor background, AmbientFxCanvas.PlusSprite[] sprites, SKRect bounds)
    {
        var dot = (Lazy<SKImage>)typeof(AmbientFxCanvas).GetField("DotSprite", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!.GetValue(null)!;
        var glow = (Lazy<SKImage>)typeof(AmbientFxCanvas).GetField("GlowDotSprite", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!.GetValue(null)!;
        var sampling = new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear);
        using var surface = SKSurface.Create(new SKImageInfo(w, h));
        var canvas = surface.Canvas;
        canvas.Clear(background);
        canvas.SaveLayer(bounds, null);
        try
        {
            using var paint = new SKPaint { IsAntialias = true, BlendMode = SKBlendMode.Plus };
            foreach (var sprite in sprites)
            {
                byte alpha = (byte)Math.Clamp(sprite.Alpha * 255f, 0f, 255f);
                if (alpha == 0 || sprite.Width <= 0f || sprite.Height <= 0f) continue;
                using var filter = SKColorFilter.CreateBlendMode(new SKColor(sprite.Color.R, sprite.Color.G, sprite.Color.B), SKBlendMode.Modulate);
                paint.ColorFilter = filter;
                paint.Color = SKColors.White.WithAlpha(alpha);
                var img = sprite.SoftGlow ? glow.Value : dot.Value;
                float hw = sprite.Width * 0.5f, hh = sprite.Height * 0.5f;
                if (sprite.Angle != 0f)
                {
                    int save = canvas.Save();
                    canvas.Translate(sprite.X, sprite.Y);
                    canvas.RotateDegrees(sprite.Angle);
                    canvas.DrawImage(img, new SKRect(-hw, -hh, hw, hh), sampling, paint);
                    canvas.RestoreToCount(save);
                }
                else canvas.DrawImage(img, new SKRect(sprite.X - hw, sprite.Y - hh, sprite.X + hw, sprite.Y + hh), sampling, paint);
            }
        }
        finally { canvas.Restore(); }
        using var snap = surface.Snapshot();
        return SKBitmap.FromImage(snap);
    }

    private static void AssertBitmapsEqual(SKBitmap expected, SKBitmap actual, int channelTolerance = 0)
    {
        Assert.Equal(expected.Width, actual.Width);
        Assert.Equal(expected.Height, actual.Height);
        for (int y = 0; y < expected.Height; y++)
            for (int x = 0; x < expected.Width; x++)
            {
                var e = expected.GetPixel(x, y);
                var a = actual.GetPixel(x, y);
                if (channelTolerance == 0)
                {
                    Assert.Equal(e, a);
                }
                else
                {
                    Assert.InRange(Math.Abs(e.Red - a.Red), 0, channelTolerance);
                    Assert.InRange(Math.Abs(e.Green - a.Green), 0, channelTolerance);
                    Assert.InRange(Math.Abs(e.Blue - a.Blue), 0, channelTolerance);
                    Assert.InRange(Math.Abs(e.Alpha - a.Alpha), 0, channelTolerance);
                }
            }
    }

    [Fact]
    public void DisjointSpritesSkipSaveLayerAndMatchFullBoundsReference()
    {
        var bounds = new SKRect(10, 10, 118, 118);
        var background = new SKColor(28, 52, 96);
        var sprites = new[]
        {
            // First sprite straddles the top-left bounds edge to verify bounds clipping without SaveLayer.
            new AmbientFxCanvas.PlusSprite(12, 12, 32, 32, 0.55f, Color.FromRgb(255, 110, 199), null),
            new AmbientFxCanvas.PlusSprite(90, 92, 36, 28, 0.65f, Color.FromRgb(120, 210, 255), null, SoftGlow: true),
        };
        using var expected = RenderReferenceWithFullBoundsSaveLayer(128, 128, background, sprites, bounds);
        using var surface = SKSurface.Create(new SKImageInfo(128, 128));
        surface.Canvas.Clear(background);
        AmbientFxCanvas.PaintPlusSprites(surface.Canvas, sprites, bounds);

        Assert.False(AmbientFxCanvas.LastPaintUsedSaveLayer);
        Assert.True(AmbientFxCanvas.LastSaveLayerRect.IsEmpty);
        using var snap = surface.Snapshot();
        using var actual = SKBitmap.FromImage(snap);
        // Eliminating the intermediate 8-bit offscreen surface removes one 8-bit quantization step (<= 1 LSB per channel).
        AssertBitmapsEqual(expected, actual, channelTolerance: 1);
    }

    [Fact]
    public void OverlappingSpritesUseTightClippedSaveLayerAndMatchReference()
    {
        var bounds = new SKRect(0, 0, 200, 200);
        var background = new SKColor(20, 40, 70);
        var sprites = new[]
        {
            new AmbientFxCanvas.PlusSprite(30, 30, 24, 24, 0.45f, Colors.White, null),
            new AmbientFxCanvas.PlusSprite(40, 35, 24, 24, 0.45f, Color.FromRgb(255, 160, 220), null),
        };
        using var expected = RenderReferenceWithFullBoundsSaveLayer(200, 200, background, sprites, bounds);
        using var surface = SKSurface.Create(new SKImageInfo(200, 200));
        surface.Canvas.Clear(background);
        AmbientFxCanvas.PaintPlusSprites(surface.Canvas, sprites, bounds);

        Assert.True(AmbientFxCanvas.LastPaintUsedSaveLayer);
        Assert.Equal(new SKRect(17, 17, 53, 48), AmbientFxCanvas.LastSaveLayerRect);
        Assert.True(AmbientFxCanvas.LastSaveLayerRect.Width < bounds.Width / 2);
        using var snap = surface.Snapshot();
        using var actual = SKBitmap.FromImage(snap);
        AssertBitmapsEqual(expected, actual);
    }

    [Fact]
    public void EmptyZeroAlphaAndOffscreenSpritesNoOpWithoutSaveLayer()
    {
        var bounds = new SKRect(0, 0, 64, 64);
        var background = new SKColor(15, 25, 35);
        using var surface = SKSurface.Create(new SKImageInfo(64, 64));
        surface.Canvas.Clear(background);

        AmbientFxCanvas.PaintPlusSprites(surface.Canvas, Array.Empty<AmbientFxCanvas.PlusSprite>(), bounds);
        Assert.False(AmbientFxCanvas.LastPaintUsedSaveLayer);

        AmbientFxCanvas.PaintPlusSprites(surface.Canvas, new[]
        {
            new AmbientFxCanvas.PlusSprite(32, 32, 24, 24, 0f, Colors.White, null),
            new AmbientFxCanvas.PlusSprite(200, 200, 24, 24, 0.8f, Colors.White, null),
        }, bounds);
        Assert.False(AmbientFxCanvas.LastPaintUsedSaveLayer);
        Assert.True(AmbientFxCanvas.LastSaveLayerRect.IsEmpty);

        using var snap = surface.Snapshot();
        using var bitmap = SKBitmap.FromImage(snap);
        Assert.Equal(background, bitmap.GetPixel(32, 32));
    }

    [Fact]
    public void RotatedSpritesBalanceSaveCountAndMatchReference()
    {
        var bounds = new SKRect(0, 0, 128, 128);
        var background = new SKColor(22, 33, 55);
        var sprites = new[]
        {
            new AmbientFxCanvas.PlusSprite(50, 50, 40, 12, 0.6f, Color.FromRgb(255, 200, 120), null, Angle: 45f),
            new AmbientFxCanvas.PlusSprite(62, 62, 40, 12, 0.6f, Color.FromRgb(120, 200, 255), null, Angle: -30f),
        };
        using var expected = RenderReferenceWithFullBoundsSaveLayer(128, 128, background, sprites, bounds);
        using var surface = SKSurface.Create(new SKImageInfo(128, 128));
        surface.Canvas.Clear(background);
        int saveBefore = surface.Canvas.SaveCount;
        AmbientFxCanvas.PaintPlusSprites(surface.Canvas, sprites, bounds);
        Assert.Equal(saveBefore, surface.Canvas.SaveCount);
        Assert.True(AmbientFxCanvas.LastPaintUsedSaveLayer);
        using var snap = surface.Snapshot();
        using var actual = SKBitmap.FromImage(snap);
        AssertBitmapsEqual(expected, actual);

        // Single rotated sprite also balances SaveCount and skips SaveLayer.
        int saveBeforeSingle = surface.Canvas.SaveCount;
        AmbientFxCanvas.PaintPlusSprites(surface.Canvas, new[] { sprites[0] }, bounds);
        Assert.Equal(saveBeforeSingle, surface.Canvas.SaveCount);
        Assert.False(AmbientFxCanvas.LastPaintUsedSaveLayer);
    }

    [Fact]
    public void ColorFilterCacheRemainsBoundedForArbitraryDynamicColors()
    {
        AmbientFxCanvas.ResetColorFilterCacheForTests();
        try
        {
            var bounds = new SKRect(0, 0, 64, 64);
            using var surface = SKSurface.Create(new SKImageInfo(64, 64));
            for (int i = 0; i < 80; i++)
            {
                var c = Color.FromRgb((byte)(i * 3), (byte)(255 - i * 2), (byte)(i + 10));
                AmbientFxCanvas.PaintPlusSprites(surface.Canvas, new[] { new AmbientFxCanvas.PlusSprite(32, 32, 24, 24, 0.5f, c, null) }, bounds);
            }
            Assert.InRange(AmbientFxCanvas.ColorFilterCacheCount, 1, 64);
        }
        finally
        {
            AmbientFxCanvas.ResetColorFilterCacheForTests();
        }
        Assert.Equal(0, AmbientFxCanvas.ColorFilterCacheCount);
    }

    [Fact]
    public void NonFiniteBoundsAndSpritesAreIgnoredAndAdjacentSpritesUseSaveLayer()
    {
        var bounds = new SKRect(0, 0, 100, 100);
        var background = new SKColor(18, 28, 44);
        using var surface = SKSurface.Create(new SKImageInfo(100, 100));
        surface.Canvas.Clear(background);
        int saveBefore = surface.Canvas.SaveCount;

        // Non-finite bounds are rejected cleanly without touching canvas state.
        AmbientFxCanvas.PaintPlusSprites(surface.Canvas, new[]
        {
            new AmbientFxCanvas.PlusSprite(50, 50, 20, 20, 0.8f, Colors.White, null),
        }, new SKRect(0, 0, float.PositiveInfinity, 100));
        AmbientFxCanvas.PaintPlusSprites(surface.Canvas, new[]
        {
            new AmbientFxCanvas.PlusSprite(50, 50, 20, 20, 0.8f, Colors.White, null),
        }, new SKRect(float.NaN, 0, 100, 100));
        Assert.Equal(saveBefore, surface.Canvas.SaveCount);
        Assert.False(AmbientFxCanvas.LastPaintUsedSaveLayer);

        // Sprites with any NaN/Infinity field are skipped safely.
        AmbientFxCanvas.PaintPlusSprites(surface.Canvas, new[]
        {
            new AmbientFxCanvas.PlusSprite(float.NaN, 50, 20, 20, 0.8f, Colors.White, null),
            new AmbientFxCanvas.PlusSprite(50, float.PositiveInfinity, 20, 20, 0.8f, Colors.White, null),
            new AmbientFxCanvas.PlusSprite(50, 50, float.NaN, 20, 0.8f, Colors.White, null),
            new AmbientFxCanvas.PlusSprite(50, 50, 20, float.PositiveInfinity, 0.8f, Colors.White, null),
            new AmbientFxCanvas.PlusSprite(50, 50, 20, 20, float.NaN, Colors.White, null),
            new AmbientFxCanvas.PlusSprite(50, 50, 20, 20, 0.8f, Colors.White, null, Angle: float.PositiveInfinity),
        }, bounds);
        Assert.Equal(saveBefore, surface.Canvas.SaveCount);
        using (var snap = surface.Snapshot())
        using (var bmp = SKBitmap.FromImage(snap))
            Assert.Equal(background, bmp.GetPixel(50, 50));

        // Adjacent sprites separated by 1 px overlap under the 1 px AA pad and use SaveLayer.
        var adjacent = new[]
        {
            new AmbientFxCanvas.PlusSprite(20, 50, 20, 20, 0.5f, Colors.White, null),
            new AmbientFxCanvas.PlusSprite(41, 50, 20, 20, 0.5f, Color.FromRgb(255, 140, 210), null),
        };
        using var expected = RenderReferenceWithFullBoundsSaveLayer(100, 100, background, adjacent, bounds);
        AmbientFxCanvas.PaintPlusSprites(surface.Canvas, adjacent, bounds);
        Assert.Equal(saveBefore, surface.Canvas.SaveCount);
        Assert.True(AmbientFxCanvas.LastPaintUsedSaveLayer);
        using var actualSnap = surface.Snapshot();
        using var actual = SKBitmap.FromImage(actualSnap);
        AssertBitmapsEqual(expected, actual);
    }

    /// <summary>WPF AmbientFxCanvas.cs:1226-1228 draws the vault motes with Plus on the same canvas as the fog, so
    /// a mote crossing a fog puff adds light to it; drawn in a layer of their own they only blended over it.</summary>
    [Fact]
    public void VaultMotesAddLightWhereTheyCrossTheFog()
    {
        var bounds = new SKRect(0, 0, 64, 64);
        var fog = new[] { new AmbientFxCanvas.PlusSprite(32, 32, 48, 48, 0.15f, Colors.White, null) };
        var mote = new[] { new AmbientFxCanvas.VaultSprite(32, 32, 8, 0.5f, 0, 0xFFFFFF, false, false) };
        byte Alpha(Action<SKCanvas> paint)
        {
            using var surface = SKSurface.Create(new SKImageInfo(64, 64));
            surface.Canvas.Clear(SKColors.Transparent);
            paint(surface.Canvas);
            using var image = surface.Snapshot();
            using var bitmap = SKBitmap.FromImage(image);
            return bitmap.GetPixel(32, 32).Alpha;
        }
        int a = Alpha(c => AmbientFxCanvas.PaintPlusSprites(c, fog, bounds));
        int b = Alpha(c => AmbientFxCanvas.PaintVault(c, mote, bounds));
        int both = Alpha(c => AmbientFxCanvas.PaintAdditive(c, fog, mote, bounds));
        Assert.True(a > 10 && b > 10 && a + b < 250, $"fog {a}, mote {b}");
        Assert.InRange(both, a + b - 2, a + b + 2);                 // added, not blended
        Assert.True(both > b + a * (255 - b) / 255 + 4, $"{both} reads as a blend");
        Assert.Equal(a, Alpha(c => AmbientFxCanvas.PaintAdditive(c, fog, null, bounds)));   // no motes: the plain path
    }
}
