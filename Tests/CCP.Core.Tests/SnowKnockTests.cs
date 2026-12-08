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
    public void PointerPlow_CarvesFurrowPushesBermAndSprays_CalmSkipsSprayAndClearResets()
    {
        var l = Ledge(100f, 21, fill: 0.7f);
        var ledges = new[] { l };
        var knock = new SnowKnock(new Random(7));
        var wind = new SnowWind(new Random(9), 0);

        Assert.Same(l, SnowKnock.CapNear(ledges, 100f, 96f));
        Assert.Null(SnowKnock.CapNear(ledges, 100f, 200f));
        Assert.Null(SnowKnock.CapNear(ledges, 5f, 96f));

        int furrowCell = l.CellAt(100f);
        int bermCell = l.CellAt(150f);
        float furrowBefore = l.H[furrowCell];
        float bermBefore = l.H[bermCell];
        int verBefore = l.Version;

        double now = 1.0;
        const float dt = 1f / 30f;
        for (int step = 0; step < 8; step++)
        {
            float px = 60f + step * 11f; // 60 -> 137 DIP
            now += dt;
            wind.Pointer(true, px, 96f, dt, now);
            knock.Plow(ledges, wind, dt, calm: false, now);
        }

        Assert.True(l.H[furrowCell] < furrowBefore * 0.7f);
        Assert.True(l.H[bermCell] > bermBefore);
        Assert.True(l.Version > verBefore && l.Urgent);
        Assert.True(knock.Plowing(now) && knock.Busy(now));
        Assert.True(knock.Motes > 0 && knock.Airborne);
        Assert.False(knock.Plowing(now + 0.4));

        // calm plow carves furrow and pushes berm without spawning airborne spray
        var calmLedge = Ledge(100f, 22, fill: 0.7f);
        var calmLedges = new[] { calmLedge };
        var calmKnock = new SnowKnock(new Random(7));
        var calmWind = new SnowWind(new Random(9), 0);
        float calmBefore = calmLedge.H[calmLedge.CellAt(100f)];
        for (int step = 0; step < 8; step++)
        {
            float px = 60f + step * 11f;
            now += dt;
            calmWind.Pointer(true, px, 96f, dt, now);
            calmKnock.Plow(calmLedges, calmWind, dt, calm: true, now);
        }
        Assert.True(calmLedge.H[calmLedge.CellAt(100f)] < calmBefore * 0.7f);
        Assert.True(calmKnock.Plowing(now));
        Assert.False(calmKnock.Airborne);
        Assert.Equal(0, calmKnock.Motes);
        Assert.Equal(0, calmKnock.Puffs);
        Assert.Equal(0, calmKnock.Chunks);

        calmKnock.Clear();
        Assert.False(calmKnock.Plowing(now) || calmKnock.Busy(now));
    }

    [Fact]
    public void FlakeLanding_DepositsSnowCreatesMeltPaintsAndExpires()
    {
        var l = Ledge(100f, 31, fill: 0.2f);
        var ledges = new[] { l };
        var knock = new SnowKnock(new Random(11));
        var fall = new SnowFall(new Random(13), 0);
        fall.Flakes[0] = new SnowFlake { X = 120f, Y = 99f, Size = 3f, A = 0.9f, Rot = 0.5f, Band = 1, Sprite = (byte)SnowSprites.Flake, Land = true };
        fall.Count = 1;

        int cell = l.CellAt(120f);
        float before = l.H[cell];
        float surfY = l.SurfaceY(120f);

        knock.Bucket(ledges, 400f);
        Assert.True(knock.Land(fall, 120f, surfY - 3f, surfY + 1f, 0));
        Assert.True(l.H[cell] > before);
        Assert.True(knock.HasMelts && knock.Melts == 1 && knock.HasVisuals && knock.Busy(0));

        using (var surf = SKSurface.Create(new SKImageInfo(300, 200, SKColorType.Bgra8888, SKAlphaType.Premul)))
        {
            surf.Canvas.Clear(SKColors.Transparent);
            var batch = new SpriteBatch();
            batch.Begin(surf.Canvas);
            knock.Paint(batch, 1f, new SKColor(214, 228, 255), new SKColor(250, 252, 255));
            batch.Flush();
            Assert.True(AlphaSum(surf) > 0);
        }

        // step past max melt lifetime (0.6..1.1 s)
        for (int i = 0; i < 40; i++) knock.Step(fall.Wind, i / 30.0, 1f / 30f, 400f);
        Assert.False(knock.HasMelts);
        Assert.Equal(0, knock.Melts);

        // hiding or forgetting the ledge drops active melts immediately
        knock.Bucket(ledges, 400f);
        surfY = l.SurfaceY(120f);
        Assert.True(knock.Land(fall, 120f, surfY - 3f, surfY + 1f, 0));
        Assert.Equal(1, knock.Melts);
        l.Shown = false;
        knock.Step(fall.Wind, 2.0, 1f / 30f, 400f);
        Assert.Equal(0, knock.Melts);

        l.Shown = true;
        knock.Bucket(ledges, 400f);
        surfY = l.SurfaceY(120f);
        Assert.True(knock.Land(fall, 120f, surfY - 3f, surfY + 1f, 0));
        Assert.Equal(1, knock.Melts);
        knock.Forget(l);
        Assert.Equal(0, knock.Melts);
    }

    [Fact]
    public void PaintGlints_DrawsOnlyThickVisibleCapsAtSinePeak()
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

        // shallow cap and zero-alpha cap never glint
        surf.Canvas.Clear(SKColors.Transparent);
        batch.Begin(surf.Canvas);
        Assert.Equal(0, SnowKnock.PaintGlints(batch, new[] { shallow }, 1f, tPeak));
        thick.Alpha = 0f;
        Assert.Equal(0, SnowKnock.PaintGlints(batch, new[] { thick }, 1f, tPeak));
        batch.Flush();
        Assert.Equal(0, AlphaSum(surf));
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
            return new WeakReference(ledge);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static WeakReference ExerciseClear(SnowKnock target)
        {
            var ledge = Ledge(100f, 53, fill: 0.7f);
            var list = new[] { ledge };
            target.Bucket(list, 400f);
            target.Knock(ledge, 1f, calm: false, now: 3.0, cx: 100f, halfWidth: 40f);
            target.Clear();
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
