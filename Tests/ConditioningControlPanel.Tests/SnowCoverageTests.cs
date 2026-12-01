using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using ConditioningControlPanel.Services.Season;
using SkiaSharp;
using Xunit;

namespace ConditioningControlPanel.Tests;

/// <summary>
/// Winter snow v2, pass 6 (owner 2026-12-01). Every visible surface gets a ledge: a tile beats the small controls
/// inside it ("?" buttons, chips, an inner border the same size), only a pure container is demoted. Edges arrive with
/// a mix of coverage (about half full, a quarter half covered, a quarter bare) and build up over 2 to 4 minutes; a
/// page shown again keeps what built up. The snow is there on the first frame of a show. Set <c>CCP_SNOW_DUMP</c> for
/// the first-frame still and the coverage histogram.
/// </summary>
public class SnowCoverageTests
{
    private const int Wd = 1400, Hd = 760;
    private static readonly Rect Everywhere = new(-1e6, -1e6, 2e6, 2e6);
    private static readonly SKColor Ink = new(0x3A, 0x26, 0x5E);

    private sealed record Item(string Name, Rect B, bool Button = false);

    /// <summary>A dashboard-like page: a page frame holding a row card of two tiles, eight tiles that each carry a
    /// "?" help button, a chip and an inner border, a row of START buttons and a wide browser bar.</summary>
    private static List<Item> Page()
    {
        var p = new List<Item> { new("PageCard", new Rect(0, 0, Wd, Hd)) };
        p.Add(new("RowCard", new Rect(40, 40, 640, 220)));
        p.Add(new("RowLeftTile", new Rect(55, 60, 300, 185)));
        p.Add(new("RowRightTile", new Rect(365, 60, 300, 185)));
        for (int i = 0; i < 8; i++)
        {
            double x = 40 + (i % 4) * 335, y = 290 + (i / 4) * 200;
            var t = new Rect(x, y, 310, 180);
            p.Add(new($"Tile{i}", t));
            p.Add(new($"Tile{i}Inner", t));                                          // same box, deeper in the tree
            p.Add(new($"Tile{i}Help", new Rect(x + 262, y + 8, 40, 40), Button: true)); // the "?" button
            p.Add(new($"Tile{i}Chip", new Rect(x + 12, y + 130, 96, 40)));            // an "extra" chip
            p.Add(new($"Tile{i}Strip", new Rect(x + 4, y + 60, 302, 44)));            // an inner bar
        }
        p.Add(new("BrowserBar", new Rect(720, 40, 640, 120)));
        for (int i = 0; i < 4; i++) p.Add(new($"StartButton{i}", new Rect(760 + i * 150, 190, 130, 48), Button: true));
        return p;
    }

    [Fact]
    public void Every_tile_keeps_its_ledge_over_the_controls_inside_it()
    {
        var page = Page();
        var keep = SnowEdges.Leaves(page.Select(s => new SnowEdges.Cand(s.B, false, s.Button)).ToList())
                            .Select(i => page[i].Name).ToHashSet();
        for (int i = 0; i < 8; i++)
        {
            Assert.Contains($"Tile{i}", keep);
            Assert.DoesNotContain($"Tile{i}Inner", keep);
            Assert.DoesNotContain($"Tile{i}Help", keep);
            Assert.DoesNotContain($"Tile{i}Chip", keep);
            Assert.DoesNotContain($"Tile{i}Strip", keep);
        }
        Assert.Contains("RowLeftTile", keep);
        Assert.Contains("RowRightTile", keep);
        Assert.DoesNotContain("RowCard", keep);      // a pure container: its tiles carry the snow
        Assert.DoesNotContain("PageCard", keep);     // a page-sized panel full of controls
        Assert.Contains("BrowserBar", keep);         // a wide card on its own is a surface, not a strip
        Assert.Contains("StartButton0", keep);
        // the star in a tile's corner and the premium badge are decorations: never a ledge
        Assert.True(SnowEdges.IsDecoration("CornerStar"));
        Assert.True(SnowEdges.IsDecoration("PremiumBadge"));
    }

    private static (int full, int half, int bare, int other) Histogram(IEnumerable<SnowLedge> ls)
    {
        int full = 0, half = 0, bare = 0, other = 0;
        foreach (var l in ls)
        {
            float c = l.Coverage();
            if (c >= 0.9f) full++; else if (c >= 0.35f && c <= 0.65f) half++; else if (c <= 0.15f) bare++; else other++;
        }
        return (full, half, bare, other);
    }

    private static void Steps(SnowScene scene, List<(object Key, Rect B)> edges, double from, double secs, float dt)
    {
        int n = (int)Math.Round(secs / dt);
        var box = edges.ToDictionary(e => e.Key, e => e.B);
        for (int f = 0; f < n; f++)
        {
            double now = from + f * dt;
            foreach (var l in scene.Ledges) scene.Move(l, box[l.Key!]);
            scene.Step(now, dt, Wd * 4, Hd * 4, falling: false, calm: true, capsA: 1, mouseInside: false, 0, 0);
        }
    }

    [Fact]
    public void Edges_arrive_with_a_coverage_mix_build_up_and_are_remembered()
    {
        var scene = new SnowScene(new Random(7), 0);
        var edges = new List<(object Key, Rect B)>();
        for (int i = 0; i < 200; i++)
        {
            var b = new Rect(20 + (i % 20) * 270, 40 + (i / 20) * 290, 240, 160);
            var key = new object();
            edges.Add((key, b));
            scene.Saw(key, b, Everywhere, false, 0, null, 0, $"panel/Home/Tile#{i}");
        }
        var t0 = Histogram(scene.Ledges);
        // 3 minutes on screen, a step every 0.1 s (growth is linear in time)
        Steps(scene, edges, 0, 180, 0.1f);
        var t3 = Histogram(scene.Ledges);
        string report = $"coverage at t=0: full {t0.full}, half {t0.half}, bare {t0.bare}, other {t0.other}; "
                      + $"at t=3 min: full {t3.full}, half {t3.half}, bare {t3.bare}, other {t3.other} (of 200)";
        TestContext.Current?.TestOutputHelper?.WriteLine(report);

        Assert.InRange(t0.full, 80, 120);
        Assert.InRange(t0.half, 30, 70);
        Assert.InRange(t0.bare, 30, 70);
        Assert.True(t3.full >= 170, report);

        // a knock takes the snow off and it builds back the same way
        var hit = scene.Ledges[0];
        float before = hit.Coverage();
        scene.Knock(hit, 1f, calm: true, now: 180);
        float knocked = hit.Coverage();
        Steps(scene, edges, 180, 60, 0.1f);
        Assert.True(knocked < before * 0.6f, $"knock {before:F2} -> {knocked:F2}");
        Assert.True(hit.Coverage() > knocked + 0.15f, $"rebuilt {knocked:F2} -> {hit.Coverage():F2}");

        // switch away (the page's edges are forgotten) and back (new elements, same places): the snow is kept
        var snap = scene.Ledges.ToDictionary(l => l.StableId!, l => l.H.ToArray());
        scene.ForgetEdges();
        for (int i = 0; i < 200; i++)
        {
            var l = scene.Saw(new object(), edges[i].B, Everywhere, false, 300, null, 0, $"panel/Home/Tile#{i}");
            Assert.Equal(snap[l.StableId!], l.H);
            Assert.Equal(1f, l.Alpha);
        }

        var dir = Environment.GetEnvironmentVariable("CCP_SNOW_DUMP");
        if (!string.IsNullOrEmpty(dir)) { Directory.CreateDirectory(dir); File.WriteAllText(Path.Combine(dir, "snow-coverage.txt"), report + Environment.NewLine); }
    }

    /// <summary>The element alone on a bitmap at 1 px per DIP, as SnowSilhouette.Measure does in the app.</summary>
    private static float[] Ground(Rect b, Action<SKCanvas, SKPaint> draw)
    {
        int w = (int)b.Width, h = (int)b.Height;
        using var surf = SKSurface.Create(new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Premul));
        surf.Canvas.Clear(SKColors.Transparent);
        using var p = new SKPaint { IsAntialias = true, Color = Ink };
        draw(surf.Canvas, p);
        surf.Canvas.Flush();
        using var img = surf.Snapshot();
        using var pm = img.PeekPixels();
        return SnowSilhouette.FromPixels(pm.GetPixelSpan(), w, h, pm.RowBytes, 1f)!;
    }

    private static double CapsAlpha(SnowScene scene, SKSurface s, double now)
    {
        s.Canvas.Clear(SKColors.Transparent);
        scene.PaintCaps(s.Canvas, 1, calm: true, now);
        s.Canvas.Flush();
        using var img = s.Snapshot();
        using var pm = img.PeekPixels();
        var span = pm.GetPixelSpan();
        double sum = 0;
        for (int i = 3; i < span.Length; i += 4) sum += span[i];
        return sum;
    }

    [Fact]
    public void The_snow_is_there_on_the_first_frame_and_the_real_contour_swaps_in_without_a_pop()
    {
        var page = Page();
        var kept = SnowEdges.Leaves(page.Select(s => new SnowEdges.Cand(s.B, false, s.Button)).ToList()).Select(i => page[i]).ToList();
        var scene = new SnowScene(new Random(3), 0);
        var info = new SKImageInfo(Wd, Hd, SKColorType.Bgra8888, SKAlphaType.Premul);
        using var caps = SKSurface.Create(info);
        const float dt = 1f / 30;

        // the show: one walk, edges followed, snapped in, one step. Nothing measured yet: flat provisional caps
        scene.BeginWalk();
        var ledges = kept.Select(k => (k, l: scene.Saw(k.Name, k.B, Everywhere, false, 0, null, 0, "launcher/" + k.Name))).ToList();
        scene.EndWalk(0);
        foreach (var (k, l) in ledges) scene.Move(l, k.B);
        scene.SnapIn(falling: true);
        scene.Step(0, dt, Wd, Hd, falling: true, calm: false, capsA: 1, mouseInside: false, 0, 0);
        Assert.Equal(1f, scene.FallA);
        Assert.True(scene.Fall.Count > 300, $"falling snow pre-warmed on the first frame ({scene.Fall.Count})");
        Assert.All(ledges, x => Assert.Equal(1f, x.l.Alpha));
        double first = CapsAlpha(scene, caps, 0);

        // the silhouettes arrive a few frames later, one by one like the measure queue; the caps cross-fade
        var sums = new List<double> { first };
        int fi = 1;
        foreach (var (k, l) in ledges)
        {
            float r = k.Button ? 12 : 22;
            scene.SetGroundFor(k.Name, Ground(k.B, (c, p) => c.DrawRoundRect(new SKRect(0, 0, (float)k.B.Width, (float)k.B.Height), r, r, p)), (float)k.B.Height);
            for (int j = 0; j < 2; j++, fi++)
            {
                foreach (var (k2, l2) in ledges) scene.Move(l2, k2.B);
                scene.Step(fi * dt, dt, Wd, Hd, falling: true, calm: false, capsA: 1, mouseInside: false, 0, 0);
                sums.Add(CapsAlpha(scene, caps, fi * dt));
            }
        }
        for (int j = 0; j < 20; j++, fi++)
        {
            foreach (var (k2, l2) in ledges) scene.Move(l2, k2.B);
            scene.Step(fi * dt, dt, Wd, Hd, falling: true, calm: false, capsA: 1, mouseInside: false, 0, 0);
            sums.Add(CapsAlpha(scene, caps, fi * dt));
        }
        double worst = 0; int at = 0;
        for (int i = 1; i < sums.Count; i++)
        {
            double st = Math.Abs(sums[i] - sums[i - 1]) / Math.Max(1, sums[i - 1]);
            if (st > worst) { worst = st; at = i; }
        }
        TestContext.Current?.TestOutputHelper?.WriteLine($"first frame caps {first:F0}, settled {sums[^1]:F0}, worst step {worst:P1} at frame {at} of {sums.Count} (ledge {(at - 1) / 2}: {(at >= 1 && (at - 1) / 2 < ledges.Count ? ledges[(at - 1) / 2].k.Name : "-")}), flakes {scene.Fall.Count}");
        TestContext.Current?.TestOutputHelper?.WriteLine(string.Join(" ", sums.Take(40).Select(v => (v / first).ToString("F3", System.Globalization.CultureInfo.InvariantCulture))));
        Assert.True(first > sums[^1] * 0.6, $"first frame caps {first:F0} vs settled {sums[^1]:F0}");
        Assert.True(worst < 0.08, $"a cap popped while swapping to its contour ({worst:P1})");

        var dir = Environment.GetEnvironmentVariable("CCP_SNOW_DUMP");
        if (string.IsNullOrEmpty(dir)) return;
        Directory.CreateDirectory(dir);
        // the first frame again, from a fresh scene, over the page drawn as the app would show it
        var s2 = new SnowScene(new Random(3), 0);
        s2.BeginWalk();
        // as the app's first tick of a show: the visible edges measured at once (WinterLayer.Discover, measureNow)
        var l2s = kept.Select(k => (k, l: s2.Saw(k.Name, k.B, Everywhere, false, 0,
            Ground(k.B, (c, p) => c.DrawRoundRect(new SKRect(0, 0, (float)k.B.Width, (float)k.B.Height), k.Button ? 12 : 22, k.Button ? 12 : 22, p)),
            (float)k.B.Height, "launcher/" + k.Name))).ToList();
        s2.EndWalk(0);
        foreach (var (k, l) in l2s) s2.Move(l, k.B);
        s2.SnapIn(falling: true);
        s2.Step(0, dt, Wd, Hd, falling: true, calm: false, capsA: 1, mouseInside: false, 0, 0);
        using var surf = SKSurface.Create(info);
        var cv = surf.Canvas;
        cv.Clear(new SKColor(0x16, 0x10, 0x26));
        using (var row = new SKPaint { IsAntialias = true, Color = new SKColor(0x24, 0x18, 0x3C) })
        using (var fill = new SKPaint { IsAntialias = true, Color = new SKColor(0x35, 0x22, 0x55) })
        using (var help = new SKPaint { IsAntialias = true, Color = new SKColor(0x5A, 0x44, 0x88) })
        using (var star = new SKPaint { IsAntialias = true, Color = new SKColor(0xF2, 0xC8, 0x4B) })
        using (var text = new SKPaint { IsAntialias = true, Color = SKColors.White, TextSize = 22, TextAlign = SKTextAlign.Center })
            foreach (var s in page.Where(p => p.Name != "PageCard" && !p.Name.EndsWith("Inner") && !p.Name.EndsWith("Strip")))
            {
                var r = new SKRect((float)s.B.Left, (float)s.B.Top, (float)s.B.Right, (float)s.B.Bottom);
                cv.DrawRoundRect(r, s.Button ? 12 : 22, s.Button ? 12 : 22, s.Name.EndsWith("Help") || s.Name.EndsWith("Chip") ? help : s.Name == "RowCard" ? row : fill);
                if (s.Name.EndsWith("Help")) cv.DrawText("?", r.MidX, r.MidY + 8, text);
                if (s.Name.StartsWith("Tile") && char.IsDigit(s.Name[^1]))
                    cv.DrawCircle(r.Left + 8, r.Top + 8, 9, star);   // the star corner (a decoration, no snow on it)
            }
        s2.PaintBack(surf, cv);
        s2.PaintCaps(cv, 1, calm: false, 0);
        s2.PaintFront(surf, cv, 1);
        cv.Flush();
        using var img = surf.Snapshot();
        using var data = img.Encode(SKEncodedImageFormat.Png, 90);
        using var fs = File.Create(Path.Combine(dir, "snow-first-frame.png"));
        data.SaveTo(fs);
    }
}
