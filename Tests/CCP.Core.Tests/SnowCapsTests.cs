using System;
using System.Linq;
using ConditioningControlPanel.Services.Season;
using SkiaSharp;
using Xunit;

namespace CCP.Core.Tests;

/// <summary>
/// The caps' life ported from WPF Services/Season/SnowScene.cs for the Avalonia head (Core SnowKnock.Caps): falling
/// flakes land on a cap, build it up to its height ceiling and melt in; the pointer ploughs a furrow with a berm ahead
/// of it; glints swell and fade slowly; and the click knock-off still works on a ploughed cap.
/// </summary>
public sealed class SnowCapsTests
{
    private static SnowLedge Ledge(float y, int seed, float fill)
    {
        var l = SnowLedge.Create(20f, 220f, y, 40f, seed);
        for (int i = 0; i < l.N; i++) l.H[i] = l.MaxH * fill;
        (l.Shown, l.Occluded, l.Alpha, l.Clip) = (true, false, 1f, new SKRect(-1000, -1000, 1000, 1000));
        return l;
    }

    private static SnowFall OneFlake(float size)
    {
        var fall = new SnowFall(new Random(1), 0);
        fall.Flakes[0] = new SnowFlake { X = 120, Y = 0, Size = size, A = 0.8f, Sprite = SnowSprites.Flake, Band = 1, Land = true };
        fall.Count = 1;
        return fall;
    }

    [Fact]
    public void A_landing_flake_builds_the_cap_under_it_and_melts_in()
    {
        var l = Ledge(100f, 21, 0.3f); var ledges = new[] { l };
        var caps = new SnowKnock(new Random(4)); caps.Bucket(ledges, 400f);
        var fall = OneFlake(2f);
        int c = l.CellAt(120f); float before = l.H[c], elsewhere = l.H[l.CellAt(200f)];
        float s = l.SurfaceY(120f);
        Assert.True(caps.Land(fall, 120f, s - 3f, s + 1f, 0));
        Assert.True(l.H[c] > before);                          // WPF SnowScene.Land: f.Size * 2.2 deposited
        Assert.Equal(elsewhere, l.H[l.CellAt(200f)], 4);       // only the cells around it
        Assert.Equal(1, caps.Melts); Assert.True(caps.CapsBusy(0));
        caps.StepMelts(0.5f); Assert.Equal(1, caps.Melts);     // a melt lives 0.6 to 1.1 s
        caps.StepMelts(0.7f); Assert.Equal(0, caps.Melts); Assert.False(caps.CapsBusy(0));

        // a flake that does not cross a cap surface, or crosses a hidden cap, is not taken
        Assert.False(caps.Land(fall, 120f, s - 30f, s - 20f, 0));
        Assert.False(caps.Land(fall, 300f, 90f, 110f, 0));
        l.Shown = false; caps.Bucket(ledges, 400f);
        Assert.False(caps.Land(fall, 120f, s - 3f, s + 1f, 0));
        // a melt whose cap left the screen ends at once
        l.Shown = true; caps.Bucket(ledges, 400f); Assert.True(caps.Land(fall, 120f, s - 3f, l.SurfaceY(120f) + 1f, 0));
        l.Shown = false; caps.StepMelts(0.01f); Assert.Equal(0, caps.Melts);
    }

    [Fact]
    public void Landings_build_up_to_the_height_ceiling_and_never_past_it()
    {
        var l = Ledge(100f, 22, 0.05f); var ledges = new[] { l };
        var caps = new SnowKnock(new Random(6)); var fall = OneFlake(3f); var r = new Random(9);
        float start = l.Mean();
        for (int k = 0; k < 6000; k++)
        {
            caps.Bucket(ledges, 400f);
            float x = 21f + (float)r.NextDouble() * 198f, s = l.SurfaceY(x);
            fall.Flakes[0].X = x;
            caps.Land(fall, x, s - 2f, s + 1f, 0);
            if (k % 20 == 0) l.Relax();
            if (k % 60 == 0) caps.StepMelts(0.2f);
        }
        Assert.True(l.Mean() > start + l.MaxH * 0.5f, $"no build-up: {start} to {l.Mean()}");
        Assert.True(l.H.Max() <= l.MaxH + 0.01f, $"cap over its ceiling: {l.H.Max()} > {l.MaxH}");
        Assert.True(caps.Melts <= 256);
    }

    [Fact]
    public void The_pointer_ploughs_a_furrow_with_a_berm_ahead_and_resting_only_dents()
    {
        var l = Ledge(100f, 23, 0.9f); var ledges = new[] { l };
        var caps = new SnowKnock(new Random(7)); var wind = new SnowWind(new Random(3), 0);
        float full = l.H[l.CellAt(60f)];
        // far above the cap: no plough
        wind.Pointer(true, 60f, 40f, 1 / 30f, 0); caps.Plow(ledges, wind, 1 / 30f, calm: true, now: 0);
        Assert.Equal(full, l.H[l.CellAt(60f)], 4); Assert.False(caps.CapsBusy(0));
        Assert.Null(SnowKnock.CapNear(ledges, 60f, 40f)); Assert.Same(l, SnowKnock.CapNear(ledges, 60f, 96f));

        // a stroke left to right along the top at 540 DIP/s (WPF SnowSceneFrameTests: 18 DIP a frame, 4 above the edge)
        double now = 1; float x = 40f;
        for (int f = 0; f < 6; f++) { now += 1 / 30.0; x += 18f; wind.Pointer(true, x, 96f, 1 / 30f, now); caps.Plow(ledges, wind, 1 / 30f, calm: true, now); }
        // x ends at 148: the stroke's path is dented, far ends untouched
        Assert.True(l.H[l.CellAt(100f)] < full * 0.6f, $"no furrow: {l.H[l.CellAt(100f)]} of {full}");
        Assert.Equal(full, l.H[l.CellAt(215f)], 3);
        Assert.Equal(full, l.H[l.CellAt(22f)], 3);
        Assert.True(caps.CapsBusy(now) && !caps.CapsBusy(now + 0.36));   // the 0.35 s hold keeps the fast clock
        Assert.False(caps.Airborne);                                      // calm: no powder, no lump
        // the berm: snow pushed ahead of the pointer sits above what the furrow left
        float ahead = l.H[l.CellAt(x + 8f * 0.9f)];
        Assert.True(ahead > l.H[l.CellAt(x - 18f)]);

        // resting still only dents (0.5 * dt of the snow under it a frame)
        var r2 = Ledge(100f, 24, 0.9f); var still = new[] { r2 }; var w2 = new SnowWind(new Random(3), 0); var caps2 = new SnowKnock(new Random(8));
        float under = r2.H[r2.CellAt(120f)];
        for (int f = 0; f < 3; f++) { w2.Pointer(true, 120f, 96f, 1 / 30f, 2 + f / 30.0); caps2.Plow(still, w2, 1 / 30f, calm: true, 2 + f / 30.0); }
        Assert.InRange(r2.H[r2.CellAt(120f)], under * 0.9f, under - 0.01f);
    }

    [Fact]
    public void A_fast_stroke_out_of_the_calm_sprays_powder_and_the_knock_still_works_after()
    {
        var l = Ledge(100f, 25, 1f); var ledges = new[] { l };
        var caps = new SnowKnock(new Random(11)); var wind = new SnowWind(new Random(3), 0);
        double now = 1; float x = 30f;
        for (int f = 0; f < 10; f++) { now += 1 / 30.0; x += 18f; wind.Pointer(true, x, 96f, 1 / 30f, now); caps.Plow(ledges, wind, 1 / 30f, calm: false, now); }
        Assert.True(caps.Airborne, "a stroke with snow falling lifts no powder");
        caps.Clear(); caps.ClearCaps(); Assert.False(caps.Airborne || caps.CapsBusy(now));
        float before = l.H.Sum();
        float total = caps.Knock(l, 1f, calm: false, now, cx: 120f, halfWidth: 45f);
        Assert.True(total > 0.5f && l.H.Sum() < before && caps.Chunks > 0);
    }

    [Fact]
    public void Glints_swell_and_fade_slowly_and_a_dusting_never_glints()
    {
        using var surf = SKSurface.Create(new SKImageInfo(300, 200, SKColorType.Bgra8888, SKAlphaType.Premul));
        var deep = Ledge(100f, 26, 0.9f); var dust = Ledge(160f, 27, 0.05f);
        var batch = new SpriteBatch();
        int shortestOn = int.MaxValue, onFrames = 0, onFrom = -1; bool on = false;
        for (int f = 0; f < 30 * 60; f++)   // a minute at 30 fps
        {
            batch.Drawn = 0; batch.Begin(surf.Canvas);
            SnowKnock.PaintGlints(batch, new[] { dust }, 1f, f / 30.0);
            batch.Flush(); Assert.Equal(0, batch.Drawn);
            batch.Drawn = 0; batch.Begin(surf.Canvas);
            SnowKnock.PaintGlints(batch, new[] { deep }, 1f, f / 30.0);
            batch.Flush();
            bool now = batch.Drawn > 0;
            if (now) onFrames++;
            // an on-run counts only when it both started and ended inside the minute
            if (now && !on) onFrom = f;
            if (!now && on && onFrom > 0) shortestOn = Math.Min(shortestOn, f - onFrom);
            on = now;
        }
        Assert.True(onFrames > 0, "a deep cap never glinted in a minute");
        // the top tenth of a sine at 0.5 to 1.4 rad/s: each glint lasts over 0.3 s, never a blink (Gentle visuals, 3 blinks a second at most)
        Assert.True(shortestOn >= 9, $"a glint lasted only {shortestOn} frames");
    }
}
