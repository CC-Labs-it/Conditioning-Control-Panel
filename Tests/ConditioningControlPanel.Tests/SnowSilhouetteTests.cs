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
/// Winter snow v2 rests on what is really there (owner 2026-12-01, after the real app: "instead of snow on each icon,
/// we got snow on an imaginary line"). A fake page drawn offscreen: a round rail icon, a lock icon, a rounded tile, a
/// row container holding two tiles, and a premium star. The container must get no snow (its tiles do), the star
/// none, and each cap must sit on its element's own contour. Set <c>CCP_SNOW_DUMP</c> for the still.
/// </summary>
public class SnowSilhouetteTests
{
    private const int Wd = 940, Hd = 280;

    private sealed record Shape(string Name, Rect B, Action<SKCanvas, SKPaint> Draw);

    private static readonly SKColor Ink = new(0x3A, 0x26, 0x5E);

    private static List<Shape> Page() => new()
    {
        new("RailButton", new Rect(40, 60, 110, 110), (c, p) => { c.DrawCircle(55, 60, 38, p); }),
        new("LockIcon", new Rect(190, 60, 90, 110), (c, p) =>
        {
            using var s = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 9, Color = p.Color };
            using var arc = new SKPath();
            arc.MoveTo(27, 52); arc.LineTo(27, 38); arc.ArcTo(new SKRect(27, 18, 63, 54), 180, 180, false); arc.LineTo(63, 52);
            c.DrawPath(arc, s);
            c.DrawRoundRect(new SKRect(15, 50, 75, 100), 8, 8, p);
        }),
        new("FlashTile", new Rect(320, 60, 220, 160), (c, p) => c.DrawRoundRect(new SKRect(0, 0, 220, 160), 22, 22, p)),
        new("RowCard", new Rect(580, 40, 330, 200), (c, p) => { using var f = new SKPaint { Color = new SKColor(0x2A, 0x1C, 0x44) }; c.DrawRect(0, 0, 330, 200, f); }),
        new("LeftTile", new Rect(595, 70, 145, 150), (c, p) => c.DrawRoundRect(new SKRect(0, 0, 145, 150), 14, 14, p)),
        new("RightTile", new Rect(755, 70, 145, 150), (c, p) => c.DrawRoundRect(new SKRect(0, 0, 145, 150), 14, 14, p)),
    };

    /// <summary>Each element alone on its own bitmap at 1 px per DIP, like SnowSilhouette.Measure does in the app.</summary>
    private static float[] Ground(Shape s)
    {
        int w = (int)s.B.Width, h = (int)s.B.Height;
        using var surf = SKSurface.Create(new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Premul));
        surf.Canvas.Clear(SKColors.Transparent);
        using var p = new SKPaint { IsAntialias = true, Color = Ink };
        s.Draw(surf.Canvas, p);
        surf.Canvas.Flush();
        using var img = surf.Snapshot();
        using var pm = img.PeekPixels();
        return SnowSilhouette.FromPixels(pm.GetPixelSpan(), w, h, pm.RowBytes, 1f);
    }

    [Fact]
    public void Snow_rests_on_each_element_not_on_containers_or_badges()
    {
        var page = Page();
        // containers and badges never carry snow
        var cands = page.Select(s => new SnowEdges.Cand(s.B, false, s.Name.Contains("Button"))).ToList();
        var keep = SnowEdges.Leaves(cands).Select(i => page[i].Name).ToList();
        Assert.DoesNotContain("RowCard", keep);
        Assert.Contains("LeftTile", keep);
        Assert.Contains("RightTile", keep);
        Assert.Contains("FlashTile", keep);
        Assert.True(SnowEdges.IsDecoration("PremiumStar"));
        Assert.True(SnowEdges.IsDecoration("TierBadgeImage"));

        var scene = new SnowScene(new Random(5), 0);
        var ledges = new Dictionary<string, SnowLedge>();
        foreach (var s in page.Where(s => keep.Contains(s.Name)))
            ledges[s.Name] = scene.Saw(s.Name, s.B, new Rect(-1e6, -1e6, 2e6, 2e6), false, 0, Ground(s), (float)s.B.Height);
        foreach (var kv in ledges) scene.Move(kv.Value, page.First(p => p.Name == kv.Key).B);

        // the round icon: snow on the dome (its top is 22 DIP under the button's box), none on its steep sides
        var rail = ledges["RailButton"];
        int mid = rail.N / 2;
        Assert.InRange(rail.G(mid), 19f, 25f);
        int side = rail.CellAt(rail.X0 + 55 - 36);
        Assert.True(rail.Hold(side) < 0.25f, $"snow holds on the icon's steep side ({rail.Hold(side):F2})");
        int outside = rail.CellAt(rail.X0 + 5);
        Assert.True(float.IsNaN(rail.G(outside)) && rail.H[outside] == 0, "snow outside the icon, on the empty button box");
        // the lock: the shackle top sits about 14 DIP under its box, and the body shoulders carry snow lower down
        var lk = ledges["LockIcon"];
        Assert.InRange(lk.G(lk.CellAt(lk.X0 + 45)), 11f, 18f);
        Assert.InRange(lk.G(lk.CellAt(lk.X0 + 18)), 47f, 54f);
        // the rounded tile: level on top, the corner curves away and holds little
        var tile = ledges["FlashTile"];
        Assert.InRange(tile.G(tile.N / 2), -0.5f, 1.5f);
        Assert.True(tile.G(0) > 6, $"the corner should curve down ({tile.G(0):F1})");

        for (int f = 0; f < 30; f++) scene.Step(f / 30.0, 1f / 30, Wd, Hd, falling: false, calm: true, capsA: 1, mouseInside: false, 0, 0);

        var dir = Environment.GetEnvironmentVariable("CCP_SNOW_DUMP");
        if (string.IsNullOrEmpty(dir)) return;
        Directory.CreateDirectory(dir);
        const float z = 2;
        using var surf = SKSurface.Create(new SKImageInfo((int)(Wd * z), (int)(Hd * z), SKColorType.Bgra8888, SKAlphaType.Premul));
        var cv = surf.Canvas;
        cv.Clear(new SKColor(0x16, 0x10, 0x26));
        cv.Scale(z, z);
        using (var p = new SKPaint { IsAntialias = true, Color = Ink })
            foreach (var s in page) { cv.Save(); cv.Translate((float)s.B.Left, (float)s.B.Top); s.Draw(cv, p); cv.Restore(); }
        scene.PaintCaps(cv, 1, calm: true, 1.0);
        cv.Flush();
        using var img = surf.Snapshot();
        using var data = img.Encode(SKEncodedImageFormat.Png, 90);
        using var fs = File.Create(Path.Combine(dir, "snow-silhouette.png"));
        data.SaveTo(fs);
    }
}
