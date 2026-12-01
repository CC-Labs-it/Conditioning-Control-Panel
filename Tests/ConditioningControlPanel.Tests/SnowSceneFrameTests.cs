using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using ConditioningControlPanel.Services.Season;
using SkiaSharp;
using Xunit;

namespace ConditioningControlPanel.Tests;

/// <summary>
/// Winter snow v2, drawn offscreen over a fixed fake layout at 1440p with the layer's own cadence (frames at 30 fps,
/// the window walked for edges every <see cref="WinterLayer.WalkEvery"/> s, every edge followed every frame).
/// Owner 2026-12-01: "the snow was flickering". The first cut hid every cap whose last sighting was older than 1.0 s
/// while the walk ran every 1.2 s, so the settled snow blinked out for a fifth of every walk. These tests hold the
/// fix: consecutive frames of the settled snow stay steady, and the old rule (re-created here) fails the same measure.
/// Set <c>CCP_SNOW_DUMP</c> to a folder for a strip of frames and the measured frame times.
/// </summary>
public class SnowSceneFrameTests
{
    private const int Wd = 2560, Hd = 1440;      // layer DIP at 100 % = 1440p pixels
    private const float Res = 1f;                // WinterLayer's FxSurface.ResolutionScale (full since snow v2 pass 4)
    private const float Dt = 1f / 30f;
    private static readonly SKColor Panel = new(0x1B, 0x12, 0x2E);
    private static readonly SKColor CardFill = new(0x35, 0x22, 0x55);

    private sealed class Edge { public object Key = new(); public Rect B; }

    /// <summary>A launcher-like page: three rows of six game cards, a row of buttons and a title bar of chips.</summary>
    private static List<Edge> Layout()
    {
        var e = new List<Edge>();
        for (int c = 0; c < 7; c++) e.Add(new Edge { B = new Rect(40 + c * 150, 14, 132, 30) });
        for (int r = 0; r < 3; r++)
            for (int c = 0; c < 6; c++)
                e.Add(new Edge { B = new Rect(80 + c * 405, 140 + r * 330, 375, 250) });
        for (int c = 0; c < 10; c++) e.Add(new Edge { B = new Rect(120 + c * 230, 1170, 190, 44) });
        return e;
    }

    private sealed class Run
    {
        public readonly List<double> SumA = new();
        public readonly List<double> FrameMs = new();
        public readonly List<SKImage> Strip = new();
        public int Particles;
        public int Ledges;
        public Rect Hovered = new(890, 140, 375, 250);
    }

    /// <param name="oldRule">re-create the first cut's rule: an edge counts as gone once its last sighting is older
    /// than 1.0 s, whatever the walk cadence.</param>
    private static Run Simulate(int frames, float density, bool oldRule, int knockAt = -1, int stripFrom = -1, int stripEvery = 2, int stripCount = 0, int hoverFrom = -1)
    {
        var run = new Run();
        var rng = new Random(42);
        var scene = new SnowScene(rng, 0);
        scene.Fall.Density = density;
        var edges = Layout();
        var ledgeOf = new Dictionary<Edge, SnowLedge>();
        int pw = (int)Math.Ceiling(Wd * Res), ph = (int)Math.Ceiling(Hd * Res);
        var info = new SKImageInfo(pw, ph, SKColorType.Bgra8888, SKAlphaType.Premul);
        using var surf = SKSurface.Create(info);
        using var caps = SKSurface.Create(info);
        var cv = surf.Canvas;
        double lastWalk = -10;
        var sw = new Stopwatch();
        for (int f = 0; f < frames; f++)
        {
            double now = f * Dt;
            if (now - lastWalk >= WinterLayer.WalkEvery)
            {
                lastWalk = now;
                scene.BeginWalk();
                foreach (var e in edges) ledgeOf[e] = scene.Saw(e.Key, e.B, new Rect(-1e6, -1e6, 2e6, 2e6), false, now);
                scene.EndWalk(now);
            }
            foreach (var e in edges)
            {
                var l = ledgeOf[e];
                bool gone = oldRule && now - l.LastSeen > 1.0;
                scene.Move(l, gone ? Rect.Empty : e.B);
            }
            if (f == knockAt) scene.Knock(ledgeOf[edges[9]], 1f, false, now);

            sw.Restart();
            // a pointer drawn along the top of the third card, left to right at 540 DIP/s, just above the edge
            // (over the deepest cap of the first row of cards, so the furrow shows)
            if (f == hoverFrom)
            {
                var best = edges.Skip(7).Take(6).OrderByDescending(e => ledgeOf[e].Mean()).First();
                run.Hovered = best.B;
            }
            bool hover = hoverFrom >= 0 && f >= hoverFrom;
            float mx = hover ? (float)run.Hovered.Left - 30 + (f - hoverFrom) * 18f : 0, my = hover ? (float)run.Hovered.Top - 4 : 0;
            scene.Step(now, Dt, Wd, Hd, falling: true, calm: false, capsA: 1, mouseInside: hover, mx, my);
            // what FxSurface.Redraw + WinterLayer.Paint do for the snow: clear, scale to device pixels, three passes
            cv.Clear(SKColors.Transparent);
            cv.Save();
            cv.Scale(Res, Res);
            scene.PaintBack(surf, cv);
            scene.PaintCaps(cv, 1, calm: false, now);
            scene.PaintFront(surf, cv, 1);
            cv.Restore();
            cv.Flush();
            sw.Stop();
            run.FrameMs.Add(sw.Elapsed.TotalMilliseconds);

            // the settled snow alone (no glints), for the steadiness measure
            var cc = caps.Canvas;
            cc.Clear(SKColors.Transparent);
            cc.Save(); cc.Scale(Res, Res);
            scene.PaintCaps(cc, 1, calm: true, now);
            cc.Restore(); cc.Flush();
            run.SumA.Add(AlphaSum(caps));

            if (stripCount > 0 && f >= stripFrom && (f - stripFrom) % stripEvery == 0 && run.Strip.Count < stripCount)
                run.Strip.Add(surf.Snapshot());
        }
        run.Particles = scene.Particles;
        run.Ledges = scene.Ledges.Count;
        return run;
    }

    private static double AlphaSum(SKSurface s)
    {
        using var img = s.Snapshot();
        using var pm = img.PeekPixels();
        var span = pm.GetPixelSpan();
        double sum = 0;
        for (int i = 3; i < span.Length; i += 4) sum += span[i];
        return sum;
    }

    /// <summary>Largest frame-to-frame change of the settled snow, as a share of it, from <paramref name="from"/>.</summary>
    private static double WorstStep(List<double> a, int from)
    {
        double worst = 0;
        for (int i = Math.Max(1, from); i < a.Count; i++)
            if (a[i - 1] > 0) worst = Math.Max(worst, Math.Abs(a[i] - a[i - 1]) / a[i - 1]);
        return worst;
    }

    [Fact]
    public void Settled_snow_holds_steady_across_walks_and_the_old_rule_does_not()
    {
        // 75 frames = 2.5 s: three walks (0, 1.2, 2.4 s); edges fade in over the first 0.25 s
        var fixedRun = Simulate(75, 1f, oldRule: false);
        var oldRun = Simulate(75, 1f, oldRule: true);
        double fixedWorst = WorstStep(fixedRun.SumA, 12);
        double oldWorst = WorstStep(oldRun.SumA, 12);
        Assert.True(fixedRun.SumA[^1] > 0, "no settled snow drawn");
        Assert.True(fixedWorst < 0.03, $"settled snow changed {fixedWorst:P1} between two frames");
        Assert.True(oldWorst > 0.15, $"the old rule should blink the caps, worst step {oldWorst:P1}");
        Report($"caps steadiness: fixed worst step {fixedWorst:P2}, old rule worst step {oldWorst:P1}");
    }

    /// <summary>The in-app twinkle: one fine flake drifting slowly, its total light per frame. The first cut drew it
    /// as an 8 px sprite squeezed to about 1.6 px on the 0.6-resolution layer (its brightness pumps with the sub-pixel
    /// phase); snow v2 splats it at full resolution with normalised weights.</summary>
    [Fact]
    public void A_fine_flake_keeps_its_light_as_it_drifts()
    {
        static (double spread, double mean) Measure(Func<SKSurface, SKCanvas, float, float, bool> draw, float ppd)
        {
            using var surf = SKSurface.Create(new SKImageInfo(64, 64, SKColorType.Bgra8888, SKAlphaType.Premul));
            var cv = surf.Canvas;
            var sums = new List<double>();
            for (int f = 0; f < 90; f++)
            {
                cv.Clear(SKColors.Transparent);
                cv.Save(); cv.Scale(ppd, ppd);
                draw(surf, cv, 20 / ppd + f * 0.137f, 20 / ppd + f * 0.31f);
                cv.Restore(); cv.Flush();
                sums.Add(AlphaSum(surf));
            }
            double mean = sums.Average();
            return ((sums.Max() - sums.Min()) / mean, mean);
        }
        var batch = new SpriteBatch();
        var (oldSpread, _) = Measure((s, c, x, y) => { batch.Begin(c); batch.Add(SnowSprites.Flake, x, y, 1.8f, 0, SKColors.White.WithAlpha(150)); batch.Flush(); return true; }, 0.6f);
        var splat = new SnowSplat();
        var (newSpread, newMean) = Measure((s, c, x, y) => { splat.Begin(s, c); splat.Dot(x, y, 1.6f, 0.6f, 255, 255, 255); splat.End(); return true; }, 1f);
        Assert.True(newMean > 0, "the splat drew nothing");
        Assert.True(newSpread < 0.1, $"a drifting fine flake still pumps {newSpread:P1}");
        Report($"fine flake light, max-min over mean across 90 frames: old sprite at 0.6 res {oldSpread:P1}, splat at full res {newSpread:P1}");
    }

    [Fact]
    public void A_knock_bursts_and_the_scene_stays_dense()
    {
        var run = Simulate(60, 1f, oldRule: false, knockAt: 30);
        var (d, p, c) = SnowFall.WantFor(Wd, Hd, 1f);
        Assert.True(d + p > 3000, $"default density is only {d + p + c} flakes at 1440p");
        Assert.True(run.Particles > d + p, "the knock left no juice in the air");
    }

    /// <summary>Frame times and the strip are written only when asked (CCP_SNOW_DUMP): timing is not asserted,
    /// a loaded CI runner would make it flaky.</summary>
    [Fact]
    public void Dump_strip_and_frame_times_when_asked()
    {
        var dir = Environment.GetEnvironmentVariable("CCP_SNOW_DUMP");
        if (string.IsNullOrEmpty(dir)) return;
        Directory.CreateDirectory(dir);
        var lines = new List<string>();
        foreach (var (name, dens) in new[] { ("default", 1f), ("heavy", SnowFall.Heavy) })
        {
            // 8 s so a gust front has crossed; at 6.5 s a pointer sweeps along a card's top: strip of 6 frames, every 3rd
            var run = Simulate(240, dens, oldRule: false, stripFrom: 198, stripEvery: 3, stripCount: name == "default" ? 6 : 1, hoverFrom: 195);
            var ms = run.FrameMs.Skip(30).OrderBy(x => x).ToList();
            lines.Add($"{name}: density {dens}, particles at end {run.Particles}, edges {run.Ledges}, frame ms median {ms[ms.Count / 2]:F2}, p95 {ms[(int)(ms.Count * 0.95)]:F2}, max {ms[^1]:F2} (1440p, surface {Res} res, step + clear + paint)");
            if (name == "default") WriteStrip(Path.Combine(dir, "snow-strip.png"), run.Strip, run.Hovered);
            WriteFull(Path.Combine(dir, $"snow-{name}-frame.png"), run.Strip[0]);
            foreach (var s in run.Strip) s.Dispose();
        }
        File.WriteAllLines(Path.Combine(dir, "frame-times.txt"), lines);
        foreach (var l in lines) Report(l);
    }

    private static void Backdrop(SKCanvas c, float scale)
    {
        c.Clear(Panel);
        using var p = new SKPaint { IsAntialias = true, Color = CardFill };
        foreach (var e in Layout())
            c.DrawRoundRect(new SKRoundRect(new SKRect((float)e.B.Left * scale, (float)e.B.Top * scale, (float)e.B.Right * scale, (float)e.B.Bottom * scale), 10 * scale), p);
    }

    private static void WriteFull(string path, SKImage frame)
    {
        using var surf = SKSurface.Create(new SKImageInfo(frame.Width, frame.Height, SKColorType.Bgra8888, SKAlphaType.Premul));
        Backdrop(surf.Canvas, Res);
        surf.Canvas.DrawImage(frame, 0, 0);
        Save(surf, path);
    }

    /// <summary>The same crop (the knocked card's corner) from consecutive frames, side by side.</summary>
    private static void WriteStrip(string path, List<SKImage> frames, Rect card)
    {
        var crop = SKRectI.Create((int)((card.Left - 50) * Res), (int)((card.Top - 80) * Res), (int)(460 * Res), (int)(300 * Res));
        int cw = crop.Width, ch = crop.Height, gap = 6;
        using var surf = SKSurface.Create(new SKImageInfo(frames.Count * (cw + gap), ch, SKColorType.Bgra8888, SKAlphaType.Premul));
        var c = surf.Canvas;
        c.Clear(SKColors.Black);
        for (int i = 0; i < frames.Count; i++)
        {
            c.Save();
            c.Translate(i * (cw + gap) - crop.Left, -crop.Top);
            c.ClipRect(SKRect.Create(crop.Left, crop.Top, cw, ch));
            Backdrop(c, Res);
            c.DrawImage(frames[i], 0, 0);
            c.Restore();
        }
        Save(surf, path);
    }

    private static void Save(SKSurface surf, string path)
    {
        using var img = surf.Snapshot();
        using var data = img.Encode(SKEncodedImageFormat.Png, 90);
        using var fs = File.Create(path);
        data.SaveTo(fs);
    }

    private static void Report(string line) => TestContext.Current?.TestOutputHelper?.WriteLine(line);
}
