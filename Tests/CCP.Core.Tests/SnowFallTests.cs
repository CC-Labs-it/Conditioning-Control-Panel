using System;
using System.Collections.Generic;
using System.Linq;
using ConditioningControlPanel.Services.Season;
using SkiaSharp;
using Xunit;

namespace CCP.Core.Tests;

[Collection(SessionStatics.Name)]
public sealed class SnowFallTests
{
    [Fact]
    public void WantFor_Step_And_Wind_ScaleAdvanceGustAndStir()
    {
        var (d1, p1, c1) = SnowFall.WantFor(1920, 1080, 1f); var (d2, p2, c2) = SnowFall.WantFor(1920, 1080, SnowFall.Heavy);
        Assert.Equal((0, 0, 0), SnowFall.WantFor(0, 1080, 1f));
        Assert.True(d1 > 700 && p1 > 700 && c1 > 0 && d2 > d1 && p2 > p1 && c2 >= c1);
        Assert.Equal(70, SnowFall.WantFor(20000, 10000, SnowFall.Heavy).close);
        var fall = new SnowFall(new Random(42), 0);
        fall.Step(0.033, 0.033f, 1280, 720, spawn: true, start: true, false, 0, 0, null);
        var (w0, w1, w2) = SnowFall.WantFor(1280, 720, 1f); Assert.Equal(w0 + w1 + w2, fall.Count);
        float y0 = fall.Flakes[0].Y; fall.Step(0.2, 0.1f, 1280, 720, spawn: false, start: false, false, 0, 0, null);
        Assert.NotEqual(y0, fall.Flakes[0].Y); fall.Clear(); Assert.Equal(0, fall.Count);
        double? gust = null; Action<double> onGust = s => gust = s; SeasonCues.Gust += onGust;
        try
        {
            var wind = new SnowWind(new Random(7), 0);
            for (int i = 1; i <= 400 && !wind.GustOn; i++) wind.Step(i * 0.05, 0.05f, 1280, 720, falling: true);
            Assert.True(wind.GustOn && wind.GustLevel > 0 && gust is > 0 and <= 1);
            wind.Pointer(true, 200, 200, 0.033f, 10.0); wind.Pointer(true, 260, 200, 0.033f, 10.033);
            wind.Local(230, 200, out float lx, out float ly); Assert.True(wind.Stirring && (lx != 0 || ly != 0));
        }
        finally { SeasonCues.Gust -= onGust; }
    }

    [Fact]
    public void SpritesBatchAndSplat_DrawPixels_AndFineSplatStaysSteady()
    {
        Assert.True(SnowSprites.Atlas.Width == 128 && SnowSprites.Atlas.Height >= 66 * 11);
        Assert.Equal(16, SnowSprites.Pick(SnowSprites.Flake, 12f, out float scale).Width); Assert.InRange(scale, 0.5f, 1f);
        using var surf = SKSurface.Create(new SKImageInfo(64, 64, SKColorType.Bgra8888, SKAlphaType.Premul));
        var cv = surf.Canvas; var batch = new SpriteBatch(); cv.Clear(SKColors.Transparent); batch.Begin(cv);
        batch.Add(SnowSprites.Clump0, 32, 32, 14f, 0.4f, SKColors.White); batch.Add(SnowSprites.Bokeh, 20, 20, 18f, 0f, SKColors.White.WithAlpha(180));
        batch.Flush(); Assert.Equal(2, batch.Drawn); Assert.True(AlphaSum(surf) > 0);
        var splat = new SnowSplat(); var sums = new List<double>();
        for (int f = 0; f < 45; f++) { cv.Clear(SKColors.Transparent); Assert.True(splat.Begin(surf, cv)); splat.Dot(20 + f * 0.137f, 20 + f * 0.31f, 1.6f, 0.6f, 255, 255, 255); splat.End(); sums.Add(AlphaSum(surf)); }
        double mean = sums.Average(); Assert.True(mean > 0 && (sums.Max() - sums.Min()) / mean < 0.1);
    }

    /// <summary>The rects are filled when the atlas is built, and the batch picks before it flushes: the first batch of a
    /// process once drew empty rects, so the first frame's sprites were missing (WinterLayerParityTests, CI run 49105447693).</summary>
    [Fact]
    public void A_pick_before_anything_read_the_atlas_still_finds_its_sprite()
    {
        var type = typeof(SnowSprites);
        var flags = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static;
        var gate = type.GetField("Gate", flags)!.GetValue(null)!;
        lock (gate)
        {
            var atlas = type.GetField("_atlas", flags)!;
            var rects = (SKRect[,])type.GetField("_rects", flags)!.GetValue(null)!;
            atlas.SetValue(null, null);
            Array.Clear(rects);
        }
        Assert.Equal(16, SnowSprites.Pick(SnowSprites.Flake, 12f, out _).Width);
        using var surf = SKSurface.Create(new SKImageInfo(64, 64, SKColorType.Bgra8888, SKAlphaType.Premul));
        var batch = new SpriteBatch(); surf.Canvas.Clear(SKColors.Transparent); batch.Begin(surf.Canvas);
        batch.Add(SnowSprites.Clump0, 32, 32, 14f, 0.4f, SKColors.White); batch.Flush();
        Assert.True(AlphaSum(surf) > 0);
    }

    private static double AlphaSum(SKSurface s) { using var img = s.Snapshot(); using var pm = img.PeekPixels(); var sp = pm.GetPixelSpan(); double sum = 0; for (int i = 3; i < sp.Length; i += 4) sum += sp[i]; return sum; }
}
