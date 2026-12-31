using System;
using System.Linq;
using System.Runtime.CompilerServices;
using ConditioningControlPanel.Services.Season;
using SkiaSharp;
using Xunit;

namespace CCP.Core.Tests;

/// <summary>WPF SnowScene knock juice (fb31f148bf): knocked chunks fall in front of their own edge and settle on the one below.</summary>
public sealed class SnowKnockTests
{
    private static SnowLedge Ledge(float y, int seed, float fill = 0.8f)
    {
        var l = SnowLedge.Create(20f, 220f, y, 40f, seed);
        for (int i = 0; i < l.N; i++) l.H[i] = l.MaxH * fill;
        (l.Shown, l.Occluded, l.Alpha, l.Clip) = (true, false, 1f, new SKRect(-1000, -1000, 1000, 1000));
        return l;
    }

    [Fact]
    public void KnockedChunksFallPastTheirOwnEdgeAndSettleOnTheLedgeBelow()
    {
        var top = Ledge(100f, 11); var below = Ledge(220f, 12, fill: 0.2f);
        var ledges = new[] { top, below };
        var knock = new SnowKnock(new Random(5));
        Assert.Same(top, SnowKnock.LedgeAt(ledges, 120f, 95f));

        float total = knock.Knock(top, 1f, calm: false, now: 0, cx: 120f, halfWidth: 45f);
        Assert.True(total > 0.5f && knock.Chunks > 0 && top.WobbleAt == 0);
        float topAfterKnock = top.H.Sum(), belowBefore = below.H.Sum();
        var wind = new SnowWind(new Random(3), 0);
        for (int i = 0; i < 600 && knock.Chunks > 0; i++) { knock.Bucket(ledges, 400f); knock.Step(wind, i / 60.0, 1 / 60f, 400f); }

        Assert.Equal(0, knock.Chunks);
        Assert.Equal(topAfterKnock, top.H.Sum(), 3);   // nothing lands back on the edge it came off
        Assert.True(below.H.Sum() > belowBefore);      // the chunks settled into the snow below

        // calm (no snow falling): a soft puff only, no chunks and no wobble
        var calm = Ledge(100f, 13);
        knock.Clear();
        knock.Knock(calm, 1f, calm: true, now: 5, cx: 120f, halfWidth: 45f);
        Assert.True(knock.Airborne && knock.Chunks == 0 && calm.WobbleAt < 0);
    }

    [Fact]
    public void SnowSprites_Pick_InitializesAtlasBeforeIndexingRects()
    {
        var rect = SnowSprites.Pick(SnowSprites.Sparkle, 6f, out float scale);
        Assert.True(rect.Width > 0 && rect.Height > 0);
        Assert.InRange(scale, 0.01f, 1f);
        Assert.NotNull(SnowSprites.Atlas);
    }

    [Fact]
    public void PaintGlints_ReturnsDrawnCountAndSkipsShallowOrZeroAlphaCaps()
    {
        var thick = Ledge(100f, 41, fill: 0.7f);
        var shallow = Ledge(180f, 42, fill: 0.05f);
        Assert.True(thick.Mean() >= 2f && shallow.Mean() < 2f);
        Assert.NotEmpty(thick.Glints);

        var g = thick.Glints[0];
        double tPeak = (MathF.PI * 0.5f - g.Ph) / g.Sp;

        using var surf = SKSurface.Create(new SKImageInfo(300, 240, SKColorType.Bgra8888, SKAlphaType.Premul));
        var batch = new SpriteBatch();

        surf.Canvas.Clear(SKColors.Transparent);
        batch.Begin(surf.Canvas);
        int drawn = SnowKnock.PaintGlints(batch, new[] { thick }, 1f, tPeak);
        batch.Flush();
        Assert.True(drawn >= 1);
        Assert.True(AlphaSum(surf) > 0);

        surf.Canvas.Clear(SKColors.Transparent);
        batch.Begin(surf.Canvas);
        Assert.Equal(0, SnowKnock.PaintGlints(batch, new[] { shallow }, 1f, tPeak));
        thick.Alpha = 0f;
        Assert.Equal(0, SnowKnock.PaintGlints(batch, new[] { thick }, 1f, tPeak));
        batch.Flush();
        Assert.Equal(0, AlphaSum(surf));
    }

    [Fact]
    public void PaintMelts_SkipsNaNSurfaceAndDrawsValidMelts()
    {
        var nanLedge = Ledge(100f, 32, fill: 0.4f);
        var okLedge = Ledge(180f, 33, fill: 0.4f);
        var knock = new SnowKnock(new Random(11));
        var fall = new SnowFall(new Random(13), 0);
        fall.Flakes[0] = new SnowFlake { X = 120f, Y = 99f, Size = 3f, A = 0.9f, Rot = 0.5f, Band = 1, Sprite = (byte)SnowSprites.Flake, Land = true };
        fall.Flakes[1] = new SnowFlake { X = 120f, Y = 179f, Size = 3f, A = 0.9f, Rot = 0.5f, Band = 1, Sprite = (byte)SnowSprites.Flake, Land = true };
        fall.Count = 2;

        knock.Bucket(new[] { nanLedge }, 400f);
        float syNan = nanLedge.SurfaceY(120f);
        Assert.True(knock.Land(fall, 120f, syNan - 3f, syNan + 1f, 0));

        knock.Bucket(new[] { okLedge }, 400f);
        float syOk = okLedge.SurfaceY(120f);
        Assert.True(knock.Land(fall, 120f, syOk - 3f, syOk + 1f, 1));
        Assert.Equal(2, knock.Melts);

        nanLedge.SetGround(Enumerable.Repeat(float.NaN, nanLedge.N).ToArray(), 40f);
        Assert.True(float.IsNaN(nanLedge.SurfaceY(120f)));

        using var surf = SKSurface.Create(new SKImageInfo(300, 240, SKColorType.Bgra8888, SKAlphaType.Premul));
        surf.Canvas.Clear(SKColors.Transparent);
        var batch = new SpriteBatch();
        batch.Begin(surf.Canvas);
        knock.PaintMelts(batch, 1f, new SKColor(250, 252, 255));
        batch.Flush();

        Assert.Equal(1, batch.Drawn);
        Assert.True(AlphaSum(surf) > 0);
    }

    [Fact]
    public void NonFinitePointerCoordsDoNotCorrupt_AndForgetAndClearDropReferences()
    {
        var l = Ledge(100f, 51, fill: 0.7f);
        var ledges = new[] { l };
        var knock = new SnowKnock(new Random(7));
        var wind = new SnowWind(new Random(9), 0);

        Assert.Null(SnowKnock.CapNear(ledges, float.NaN, 96f));
        Assert.Null(SnowKnock.CapNear(ledges, 100f, float.NaN));
        Assert.Null(SnowKnock.CapNear(ledges, float.PositiveInfinity, 96f));

        float h0Before = l.H[0];
        wind.Pointer(true, float.NaN, 96f, 1f / 30f, 1.0);
        knock.Plow(ledges, wind, 1f / 30f, calm: false, 1.0);
        wind.Pointer(true, float.PositiveInfinity, 96f, 1f / 30f, 1.033);
        knock.Plow(ledges, wind, 1f / 30f, calm: false, 1.033);
        Assert.Equal(h0Before, l.H[0]);
        Assert.All(l.H, h => Assert.True(float.IsFinite(h)));

        // lifting pointer (!PtrOn) clears _plowLedge so a subsequent touch at a new X does not sweep the gap between
        wind.Pointer(true, 40f, 96f, 1f / 30f, 1.1);
        knock.Plow(ledges, wind, 1f / 30f, calm: true, 1.1);
        wind.Pointer(false, -999f, -999f, 1f / 30f, 1.133);
        knock.Plow(ledges, wind, 1f / 30f, calm: true, 1.133);
        int gapCell = l.CellAt(120f);
        float gapBefore = l.H[gapCell];
        wind.Pointer(true, 190f, 96f, 1f / 30f, 1.166);
        knock.Plow(ledges, wind, 1f / 30f, calm: true, 1.166);
        Assert.Equal(gapBefore, l.H[gapCell], 4);

        [MethodImpl(MethodImplOptions.NoInlining)]
        static WeakReference ExerciseForget(SnowKnock target)
        {
            var ledge = Ledge(100f, 52, fill: 0.7f);
            var list = new[] { ledge };
            var w = new SnowWind(new Random(1), 0);
            target.Bucket(list, 400f);
            w.Pointer(true, 100f, 96f, 1f / 30f, 2.0);
            target.Plow(list, w, 1f / 30f, calm: false, 2.0);
            target.Knock(ledge, 1f, calm: false, now: 2.0, cx: 100f, halfWidth: 40f);
            var fall = new SnowFall(new Random(2), 0);
            fall.Step(2.0, 1f / 30f, 400f, 400f, spawn: true, start: true, false, -999, -999, null);
            fall.Flakes[0].X = 120f; fall.Flakes[0].Y = 98f;
            Assert.True(target.Land(fall, 120f, 90f, 102f, 0));
            target.Forget(ledge);
            Assert.False(target.HasMelts);
            Assert.Equal(0, target.Melts);
            return new WeakReference(ledge);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static WeakReference ExerciseClear(SnowKnock target)
        {
            var ledge = Ledge(100f, 53, fill: 0.7f);
            var list = new[] { ledge };
            var w = new SnowWind(new Random(3), 0);
            target.Bucket(list, 400f);
            w.Pointer(true, 100f, 96f, 1f / 30f, 3.0);
            target.Plow(list, w, 1f / 30f, calm: false, 3.0);
            target.Knock(ledge, 1f, calm: false, now: 3.0, cx: 100f, halfWidth: 40f);
            var fall = new SnowFall(new Random(4), 0);
            fall.Step(3.0, 1f / 30f, 400f, 400f, spawn: true, start: true, false, -999, -999, null);
            fall.Flakes[0].X = 120f; fall.Flakes[0].Y = 98f;
            Assert.True(target.Land(fall, 120f, 90f, 102f, 0));
            target.Clear();
            target.ClearCaps();
            Assert.False(target.Plowing(3.0) || target.HasVisuals);
            return new WeakReference(ledge);
        }

        var weakForgotten = ExerciseForget(knock);
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        Assert.False(weakForgotten.IsAlive);

        var weakCleared = ExerciseClear(knock);
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        Assert.False(weakCleared.IsAlive);
    }

    private static double AlphaSum(SKSurface s)
    {
        using var img = s.Snapshot();
        using var pm = img.PeekPixels();
        var sp = pm.GetPixelSpan();
        double sum = 0;
        for (int i = 3; i < sp.Length; i += 4) sum += sp[i];
        return sum;
    }
}
