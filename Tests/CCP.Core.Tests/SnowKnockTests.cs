using System;
using System.Linq;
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
}
