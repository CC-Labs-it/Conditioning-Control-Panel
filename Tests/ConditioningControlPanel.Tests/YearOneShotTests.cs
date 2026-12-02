using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ConditioningControlPanel.FrameCore;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Compositor;
using ConditioningControlPanel.Services.Flash;
using ConditioningControlPanel.Services.Prizes;
using ConditioningControlPanel.SuperCore;
using SkiaSharp;
using Xunit;

namespace ConditioningControlPanel.Tests;

/// <summary>
/// The Year One set (owner 2026-12-02): the anniversary profile frame and the gilt Deck band, drawn by the app's own
/// renderers offscreen. Set <c>CCP_YEARONE_DUMP</c> to a folder to write the stills; <c>CCP_YEARONE_PICS</c> names a
/// folder of pictures for the Deck cards (a drawn stand-in without it).
/// </summary>
[Collection("LookWardrobe")]   // sets WornLooks.Source: never in parallel with the wardrobe tests
public class YearOneShotTests
{
    private const int W = 1180, H = 620;
    private static readonly SKColor Desk = new(0x1D, 0x22, 0x30);

    private static string? DumpDir()
    {
        var dir = Environment.GetEnvironmentVariable("CCP_YEARONE_DUMP");
        if (string.IsNullOrEmpty(dir)) return null;
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !Directory.Exists(Path.Combine(dir.FullName, "ConditioningControlPanel", "Resources")))
            dir = dir.Parent;
        Assert.True(dir != null, "could not locate the repo root");
        return dir!.FullName;
    }

    private static void Sta(Action body)
    {
        Exception? err = null;
        var th = new Thread(() => { try { body(); } catch (Exception e) { err = e; } });
        th.SetApartmentState(ApartmentState.STA);
        th.Start();
        th.Join();
        if (err != null) throw new Exception(err.Message, err);
    }

    [Fact]
    public void The_frame_is_a_gift_in_the_shop_registry_and_has_its_name_and_picture()
    {
        var item = ShopCosmetics.Parse(File.ReadAllText(Path.Combine(RepoRoot(), "ConditioningControlPanel", "Resources", "cosmetics", "shop-registry.json")))
            .Single(i => i.Id == ProfileFrames.YearOne);
        Assert.True(item.IsFrame);
        Assert.True(item.Gift);
        Assert.Equal("cos.profile.frame.year-one", item.Grant);
        Assert.Equal("shop_item_profile_frame_year_one_name", item.NameKey);
        Assert.True(File.Exists(Path.Combine(RepoRoot(), "ConditioningControlPanel", "Resources", "cosmetics", item.File)), item.File);
        // only this one is a gift: every sold frame is still listed, locked or not
        Assert.Single(ShopCosmetics.Parse(File.ReadAllText(Path.Combine(RepoRoot(), "ConditioningControlPanel", "Resources", "cosmetics", "shop-registry.json"))), i => i.Gift);
        foreach (var lang in Directory.GetFiles(Path.Combine(RepoRoot(), "ConditioningControlPanel", "Localization", "Languages"), "*.json"))
            Assert.Contains("\"shop_item_profile_frame_year_one_name\"", File.ReadAllText(lang));
    }

    [Fact]
    public void The_set_is_known_to_both_rule_books()
    {
        Assert.True(ProfileFrames.Knows(ProfileFrames.YearOne));
        Assert.Contains(ProfileFrames.YearOne, ProfileFrames.Ids);
        Assert.NotEmpty(ProfileFrames.Build(ProfileFrames.YearOne, 0, FrameMotion.Full, 1));
        Assert.Equal(DeckBack.YearOne, DeckLooks.BackOf(DeckLooks.YearOneRow));
        Assert.True(DeckLooks.FrameShows(DeckBack.YearOne));
    }

    // ------------------------------------------------------------------ the frame

    [Fact]
    public void Frame_stills_when_asked()
    {
        var dir = DumpDir();
        if (dir == null) return;
        var portraitPath = Path.Combine(RepoRoot(), "ConditioningControlPanel", "Resources", "web", "prizecounter", "assets", "preview", "profile", "profile.avatar.rain-portrait.png");
        Sta(() =>
        {
            BitmapImage? portrait = null;
            if (File.Exists(portraitPath)) { portrait = new BitmapImage(); portrait.BeginInit(); portrait.UriSource = new Uri(portraitPath); portrait.CacheOption = BitmapCacheOption.OnLoad; portrait.EndInit(); portrait.Freeze(); }
            var ground = new SolidColorBrush(Color.FromRgb(0x1E, 0x1E, 0x3F));
            void Avatar(DrawingContext dc, double cx, double cy, double size)
            {
                Brush face = portrait != null ? new ImageBrush(portrait) { Stretch = Stretch.UniformToFill } : Brushes.MediumPurple;
                dc.DrawEllipse(face, new Pen(new SolidColorBrush(Color.FromRgb(0xFF, 0x69, 0xB4)), Math.Max(1, size * 0.0288)), new Point(cx, cy), size / 2, size / 2);
            }
            void Frame(DrawingContext dc, string id, double cx, double cy, double size, double t)
            {
                var canvas = size / ShopCosmetics.FrameWindowRatio;
                var prims = ProfileFrames.Build(id, t, FrameMotion.Full, ProfileFrames.DetailFor(canvas));
                dc.PushTransform(new TranslateTransform(cx - canvas / 2, cy - canvas / 2));
                dc.PushTransform(new ScaleTransform(canvas / ProfileFrameArt.Unit, canvas / ProfileFrameArt.Unit));
                ProfileFrameArt.Draw(dc, prims, 0, prims.Count, 0.75 * ProfileFrameArt.Unit / canvas);
                dc.Pop(); dc.Pop();
            }
            void Save(Action<DrawingContext> draw, int w, int h, string name)
            {
                var v = new DrawingVisual();
                using (var dc = v.RenderOpen()) { dc.DrawRectangle(ground, null, new Rect(0, 0, w, h)); draw(dc); }
                var rtb = new RenderTargetBitmap(w * 2, h * 2, 192, 192, PixelFormats.Pbgra32);
                rtb.Render(v);
                var enc = new PngBitmapEncoder();
                enc.Frames.Add(BitmapFrame.Create(rtb));
                using var fs = File.Create(Path.Combine(dir, name));
                enc.Save(fs);
            }

            Save(dc => { Avatar(dc, 260, 260, 360); Frame(dc, ProfileFrames.YearOne, 260, 260, 360, 0.9); }, 520, 520, "frame-hero.png");
            // the registry's 512 px picture: the frame alone at rest on a clear ground, as the other shop frames have
            {
                var v = new DrawingVisual();
                using (var dc = v.RenderOpen())
                {
                    var prims = ProfileFrames.Build(ProfileFrames.YearOne, 0, FrameMotion.Still, 2);
                    dc.PushTransform(new ScaleTransform(512 / ProfileFrameArt.Unit, 512 / ProfileFrameArt.Unit));
                    ProfileFrameArt.Draw(dc, prims, 0, prims.Count, 0.75 * ProfileFrameArt.Unit / 512);
                    dc.Pop();
                }
                var rtb = new RenderTargetBitmap(512, 512, 96, 96, PixelFormats.Pbgra32);
                rtb.Render(v);
                var enc = new PngBitmapEncoder();
                enc.Frames.Add(BitmapFrame.Create(rtb));
                using var fs = File.Create(Path.Combine(dir, "registry-still.png"));
                enc.Save(fs);
            }
            Save(dc =>
            {
                foreach (var (size, x) in new[] { (28.0, 50.0), (104.0, 180.0), (220.0, 420.0) }) { Avatar(dc, x, 165, size); Frame(dc, ProfileFrames.YearOne, x, 165, size, 0.9); }
            }, 600, 330, "frame-sizes.png");
            Save(dc =>
            {
                for (var k = 0; k < 8; k++) { double x = 90 + k * 170; Avatar(dc, x, 110, 120); Frame(dc, ProfileFrames.YearOne, x, 110, 120, k * 0.45); }
            }, 1380, 220, "frame-motion.png");
            Save(dc =>
            {
                for (var k = 0; k < ProfileFrames.Ids.Count; k++) { double x = 125 + k * 240; Avatar(dc, x, 130, 150); Frame(dc, ProfileFrames.Ids[k], x, 130, 150, 0.9); }
            }, 250 + (ProfileFrames.Ids.Count - 1) * 240, 260, "frame-lineup.png");
        });
    }

    // ------------------------------------------------------------------ the Deck band

    private static FlashLayer NewLayer()
    {
        var engine = (CompositorEngine)RuntimeHelpers.GetUninitializedObject(typeof(CompositorEngine));
        typeof(CompositorEngine).GetField("_disposed", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .SetValue(engine, true);
        return new(engine);
    }

    private static SKImage StandIn(int w, int h, float hue)
    {
        using var s = SKSurface.Create(new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Premul));
        using var p = new SKPaint { IsAntialias = true };
        p.Shader = SKShader.CreateLinearGradient(new SKPoint(0, 0), new SKPoint(w, h),
            new[] { SKColor.FromHsl(hue, 60, 66), SKColor.FromHsl((hue + 50) % 360, 55, 34) }, SKShaderTileMode.Clamp);
        s.Canvas.DrawRect(0, 0, w, h, p);
        return s.Snapshot();
    }

    /// <summary>Pictures from CCP_YEARONE_PICS, tall ones first when <paramref name="tall"/>, as Bgra images.</summary>
    private static List<SKImage> Pictures(bool tall, int want)
    {
        var got = new List<SKImage>();
        var dir = Environment.GetEnvironmentVariable("CCP_YEARONE_PICS");
        if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
        {
            foreach (var path in Directory.GetFiles(dir).OrderBy(p => p, StringComparer.Ordinal))
            {
                if (got.Count >= want) break;
                using var bmp = SKBitmap.Decode(path);
                if (bmp == null || bmp.Width < 300) continue;
                bool isTall = bmp.Height > bmp.Width * 1.15, isWide = bmp.Width > bmp.Height * 1.15;
                if (tall ? !isTall : !isWide) continue;
                using var conv = bmp.Copy(SKColorType.Bgra8888);
                got.Add(SKImage.FromBitmap(conv));
            }
        }
        for (var i = got.Count; i < want; i++) got.Add(tall ? StandIn(360, 640, 300 + i * 40) : StandIn(640, 360, 200 + i * 40));
        return got;
    }

    private static FlashLayer.FlashItem Card(FlashLayer layer, SKImage face, float cx, float cy, float w, float h, bool credit)
    {
        var item = layer.Spawn(new[] { face }, cx - w / 2, cy - h / 2, w, h, 0, 14, SKColors.HotPink, 0, 0, false);
        item.Opacity = 1;
        item.Credit = credit;
        item.Deck = FlickerDeck.Create(0, new Random(4), 9, 9);   // far from breaking: no cracks in the stills
        item.DeckBounds = new SKRect(0, 0, W, H);
        return item;
    }

    private static void Wear(string? card)
    {
        WornLooks.Source = slot => slot == WornLooks.Card ? card : null;
        WornLooks.Raise(WornLooks.Card);
        WornLooks.Raise(WornLooks.Behind);
    }

    private static void Unwear()
    {
        WornLooks.Source = null;
        WornLooks.Raise(WornLooks.Card);
        WornLooks.Raise(WornLooks.Behind);
    }

    /// <summary>Step the layer in small ticks for <paramref name="seconds"/>.</summary>
    private static void Run(FlashLayer layer, double seconds)
    {
        const double dt = 1 / 120.0;
        for (double at = 0; at + 1e-9 < seconds; at += dt) layer.Update(TimeSpan.FromSeconds(Math.Min(dt, seconds - at)));
    }

    /// <summary>CCP_YEARONE_DUMP: a tall card wearing the band, one frame every twelfth of a second, into loop/NNN.png
    /// (the preview page plays them). The band is the only thing that moves.</summary>
    [Fact]
    public void Deck_loop_when_asked()
    {
        var dir = DumpDir();
        if (dir == null) return;
        bool real = !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("CCP_YEARONE_PICS"));
        var loop = Path.Combine(dir, "loop");
        Directory.CreateDirectory(loop);
        try
        {
            Wear(DeckLooks.YearOneRow);
            var face = Pictures(true, 3)[2];
            var layer = NewLayer();
            var (cw, ch) = Fit(face, 500);
            Card(layer, face, W / 2f, H / 2f, cw, ch, real);
            Run(layer, 1.0);
            int halfW = (int)(cw / 2) + 56, halfH = (int)(ch / 2) + 56;
            var crop = new SKRectI(W / 2 - halfW, Math.Max(0, H / 2 - halfH), W / 2 + halfW, Math.Min(H, H / 2 + halfH));
            for (var f = 0; f < 84; f++)
            {
                using var s = SKSurface.Create(new SKImageInfo(W, H, SKColorType.Rgba8888, SKAlphaType.Premul));
                s.Canvas.Clear(Desk);
                layer.Render(s.Canvas, new SKRectI(0, 0, W, H), 1.0, TimeSpan.Zero);
                using var full = s.Snapshot();
                using var part = full.Subset(crop);
                using var data = part.Encode(SKEncodedImageFormat.Png, 100);
                File.WriteAllBytes(Path.Combine(loop, $"{f:000}.png"), data.ToArray());
                Run(layer, 1 / 12.0);
            }
        }
        finally { Unwear(); }
    }

    private static SKSurface Render(FlashLayer layer)
    {
        Run(layer, 1.3);
        var s = SKSurface.Create(new SKImageInfo(W, H, SKColorType.Rgba8888, SKAlphaType.Premul));
        s.Canvas.Clear(Desk);
        layer.Render(s.Canvas, new SKRectI(0, 0, W, H), 1.0, TimeSpan.Zero);
        return s;
    }

    /// <summary>CCP_YEARONE_DUMP: what the set costs, written to cost.txt. The frame against the busiest sold one
    /// (Room host), one and twenty at the profile card size; the Deck with one card, band against no frame.</summary>
    [Fact]
    public void Costs_when_asked()
    {
        var dir = DumpDir();
        if (dir == null) return;
        var lines = new List<string>();
        Sta(() =>
        {
            double Tick(string id, int n)
            {
                var lives = new List<ProfileFrameArt.Live>();
                for (var i = 0; i < n; i++) lives.Add(new ProfileFrameArt.Live(new System.Windows.Controls.Image(), id, 133));
                var m = FrameMotion.Full;
                for (var w = 0; w < 10; w++) foreach (var l in lives) l.Render(w * 0.033, m);
                var sw = System.Diagnostics.Stopwatch.StartNew();
                const int ticks = 120;
                for (var k = 0; k < ticks; k++) foreach (var l in lives) l.Render(1 + k * 0.033, m);
                var ms = sw.Elapsed.TotalMilliseconds / ticks;
                foreach (var l in lives) l.Detach();
                return ms;
            }
            foreach (var id in new[] { ProfileFrames.RoomHost, ProfileFrames.YearOne })
                lines.Add(FormattableString.Invariant($"frame {id}: tick of 1 = {Tick(id, 1):0.000} ms, tick of 20 = {Tick(id, 20):0.000} ms (133 px, full motion)"));
        });
        try
        {
            foreach (var row in new[] { null, DeckLooks.LaceRow, DeckLooks.YearOneRow })
            {
                Wear(row);
                var layer = NewLayer();
                Card(layer, StandIn(540, 960, 320), W / 2f, H / 2f, 320, 568, false);
                Run(layer, 0.5);
                using var s = SKSurface.Create(new SKImageInfo(W, H, SKColorType.Bgra8888, SKAlphaType.Premul));
                for (var k = 0; k < 20; k++) { s.Canvas.Clear(Desk); layer.Render(s.Canvas, new SKRectI(0, 0, W, H), 1.0, TimeSpan.Zero); }
                var sw = System.Diagnostics.Stopwatch.StartNew();
                const int frames = 200;
                for (var k = 0; k < frames; k++)
                {
                    layer.Update(TimeSpan.FromSeconds(1 / 30.0));
                    s.Canvas.Clear(Desk);
                    layer.Render(s.Canvas, new SKRectI(0, 0, W, H), 1.0, TimeSpan.Zero);
                }
                lines.Add(FormattableString.Invariant($"deck card 320x568 on a {W}x{H} CPU surface, look {row ?? "none"}: {sw.Elapsed.TotalMilliseconds / frames:0.000} ms a frame (clear + update + render)"));
            }
        }
        finally { Unwear(); }
        File.WriteAllLines(Path.Combine(dir, "cost.txt"), lines);
    }

    private static (float w, float h) Fit(SKImage img, float box)
    {
        float k = Math.Min(box / img.Width, box / img.Height);
        return (img.Width * k, img.Height * k);
    }

    [Fact]
    public void The_gilt_band_is_drawn_on_a_Deck_card()
    {
        try
        {
            Wear(DeckLooks.YearOneRow);
            var layer = NewLayer();
            Card(layer, StandIn(360, 640, 320), W / 2f, H / 2f, 300, 520, false);
            using var s = Render(layer);
            // down the light line of the left band: gold nearly all the way (a sparkle or a bead may cover a few rows)
            using var img = s.Snapshot();
            using var bmp = SKBitmap.FromImage(img);
            int x = (int)(W / 2f - 150 + 4), gold = 0, rows = 0;
            for (int y = H / 2 - 200; y <= H / 2 + 200; y += 4)
            {
                var c = bmp.GetPixel(x, y);
                rows++;
                if (c.Red > 180 && c.Green > 120 && c.Red > c.Blue + 30) gold++;
            }
            Assert.True(gold > rows * 0.6, $"the left band is gold on {gold} of {rows} rows");
        }
        finally { Unwear(); }
    }

    [Fact]
    public void Deck_stills_when_asked()
    {
        var dir = DumpDir();
        if (dir == null) return;
        bool real = !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("CCP_YEARONE_PICS"));
        try
        {
            var tall = Pictures(true, 5);
            var wide = Pictures(false, 2);

            // one tall and one wide card wearing the band
            Wear(DeckLooks.YearOneRow);
            var pair = NewLayer();
            var (tw, th) = Fit(tall[0], 540);
            var (ww, wh) = Fit(wide[0], 620);
            Card(pair, tall[0], 40 + tw / 2, H / 2f, tw, th, real);
            Card(pair, wide[0], W - 40 - ww / 2, H / 2f, ww, wh, real);
            using (var s = Render(pair)) DeckLooksTests.Save(s, Path.Combine(dir, "deck-pair.png"));

            // the same Deck in every card frame, Year One last
            var rows = new[] { null, DeckLooks.InkRow, DeckLooks.CheckRow, DeckLooks.LaceRow, DeckLooks.YearOneRow };
            using var line = SKSurface.Create(new SKImageInfo(W, H, SKColorType.Rgba8888, SKAlphaType.Premul));
            line.Canvas.Clear(Desk);
            for (var i = 0; i < rows.Length; i++)
            {
                Wear(rows[i]);
                var layer = NewLayer();
                var (cw, ch) = Fit(tall[i % tall.Count], 400);
                cw = Math.Min(cw, 214);
                Card(layer, tall[i % tall.Count], 126 + i * 232, H / 2f, cw, ch, real);
                using var one = Render(layer);
                using var img = one.Snapshot();
                var src = new SKRectI(10 + i * 232, 0, 10 + (i + 1) * 232, H);
                line.Canvas.DrawImage(img, src, new SKRect(src.Left, src.Top, src.Right, src.Bottom));
            }
            DeckLooksTests.Save(line, Path.Combine(dir, "deck-lineup.png"));

            // close on a corner, so the moulding reads
            Wear(DeckLooks.YearOneRow);
            var close = NewLayer();
            Card(close, tall[1 % tall.Count], W / 2f, H / 2f + 260, 760, 1100, real);
            using (var s = Render(close)) DeckLooksTests.Save(s, Path.Combine(dir, "deck-corner.png"));
        }
        finally { Unwear(); }
    }
}
