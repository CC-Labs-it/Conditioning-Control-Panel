using System;
using System.Collections.Generic;
using System.Linq;
using ConditioningControlPanel.Services.Webcam;
using Xunit;

namespace CCP.Core.Tests;

/// <summary>Where the calibration's bubbles come up.</summary>
public class CalibrationBubblesTests
{
    private static double Apart((double X, double Y) a, (double X, double Y) b) => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));

    [Theory]
    [InlineData(2048, 1152)]
    [InlineData(1280, 720)]
    [InlineData(1680, 1050)]
    [InlineData(3440, 1440)]
    [InlineData(1080, 1920)]
    public void Bubbles_StayOnTheScreen_AndTheEyesAlwaysHaveFarToGo(double w, double h)
    {
        var all = CalibrationBubbles.All(w, h);
        Assert.Equal(13, all.Distinct().Count());
        Assert.All(all, p => { Assert.InRange(p.X, 25, w - 25); Assert.InRange(p.Y, 25, h - 25); });
        for (int seed = 0; seed < 20; seed++)
            foreach (var (places, least) in new[] { (all, .45), (CalibrationBubbles.Few(w, h), .5) })
            {
                var order = CalibrationBubbles.Shuffled(places, w, h, new Random(seed));
                Assert.Equal(places.OrderBy(p => p), order.OrderBy(p => p));
                Assert.True(Apart(order[0], (w / 2, h / 2)) > least * Math.Min(w, h), $"starts at {order[0]}");   // the words were in the middle
                for (int i = 1; i < order.Length; i++) Assert.True(Apart(order[i - 1], order[i]) > least * Math.Min(w, h), $"{order[i - 1]} then {order[i]}");
                Assert.All(order.Skip(CalibrationBubbles.Needed), p => { Assert.InRange(p.X, w * .2, w * .8); Assert.InRange(p.Y, h * .2, h * .8); });   // those come last that a slow webcam can do without
            }
        Assert.Empty(CalibrationBubbles.Shuffled(Array.Empty<(double, double)>(), w, h, new Random(1)));
    }

    [Fact]
    public void TheNextBubbleToPop_StaysOffTheWords_AlsoWhenThereIsRoomOnlyNearTheLastOne()
    {
        static bool Free(double x, double y) => x > 820 && y > 380;   // one corner of a small window
        var before = new List<(double X, double Y)>();
        for (int i = 0; i < 20; i++) before.Add(CalibrationBubbles.Next(911, 512, Free, before, new Random(i)));
        Assert.All(before, p => Assert.True(Free(p.X, p.Y), $"{p}"));
    }

    /// <summary>A way that leaves out a part of the screen puts the dot right much worse there.</summary>
    [Fact]
    public void TheBubbleToFollow_ComesByEverywhere_WithoutAJump()
    {
        const double W = 2048, H = 1152;
        var way = Enumerable.Range(0, 651).Select(i => CalibrationBubbles.Along(i / 650.0, W, H)).ToList();   // every 10 ms
        Assert.All(way, p => { Assert.InRange(p.X, 40, W - 40); Assert.InRange(p.Y, 40, H - 40); });
        Assert.InRange(way.Zip(way.Skip(1), Apart).Max(), 1, W * .009);
        foreach (double x in new[] { .1, .5, .9 })
            foreach (double y in new[] { .1, .5, .9 })
                Assert.InRange(way.Min(p => Apart(p, (x * W, y * H))), 0, H * .08);
        Assert.Equal(way[0], CalibrationBubbles.Along(-1, W, H));   // it waits there before it sets off,
        Assert.Equal(way[^1], CalibrationBubbles.Along(2, W, H));  // and there when it has arrived
    }

    [Fact]
    public void TheNextBubbleToPop_KeepsAwayFromTheWordsAndTheLastOne_AndGetsEverywhere()
    {
        const double W = 2048, H = 1152;
        static bool Free(double x, double y) => Math.Abs(x - W / 2) > 400 || Math.Abs(y - H / 2) > 220;
        var before = new List<(double X, double Y)>();
        var random = new Random(3);
        for (int i = 0; i < 40; i++)
        {
            var p = CalibrationBubbles.Next(W, H, Free, before, random);
            Assert.True(Free(p.X, p.Y));
            Assert.InRange(p.X, 40, W - 40); Assert.InRange(p.Y, 40, H - 40);
            if (i > 0) Assert.True(Apart(p, before[^1]) > .45 * H);
            before.Add(p);
        }
        Assert.Equal(8, before.Select(p => ((int)(p.X / W * 3), (int)(p.Y / H * 3))).Where(c => c != (1, 1)).Distinct().Count());
        Assert.InRange(CalibrationBubbles.Next(W, H, (_, _) => false, before, random).X, 0, W);   // no room at all: still somewhere
    }
}
