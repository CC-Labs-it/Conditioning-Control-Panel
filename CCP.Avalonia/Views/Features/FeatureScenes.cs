using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Platform;
using Serilog;
using SkiaSharp;

namespace ConditioningControlPanel.Avalonia.Views.Features;

/// <summary>
/// One small moving scene per Studio feature (owner 2026-12-24: no pictures around the buttons, an animation in them
/// instead). Drawn from ready painted sprites, so a frame costs a few scaled pictures and no blur. The same scene plays in
/// the picked rack row and in the page's big button; a resting feature holds one dim, still pose.
/// </summary>
internal static partial class FeatureScenes
{
    internal sealed record Look(string Sign, string Hue, string WashLeft, string WashRight, Action<Stage> Draw, float RowLeft = .45f, float ButtonLeft = .46f);

    /// <summary>What one frame needs. The scene owns the strip from <see cref="X"/> to the right edge.</summary>
    internal readonly record struct Stage(SKCanvas C, float X, float Right, float H, float T, float Kick, bool Lit, bool Row)
    {
        internal float W => Right - X;
        /// <summary>Time that rushes ahead for a moment after the click.</summary>
        internal float Fast => T + (Kick < 0 ? 0 : 1.7f * (1 - MathF.Exp(-Kick * 3)));
        internal float Burst(float seconds) => Kick < 0 || Kick >= seconds ? -1 : Kick / seconds;
    }

    private static readonly Dictionary<string, Look> Looks = new()
    {
        ["flash"] = new("flash", "#ff9a2f", "#4a1f14", "#3d1646", Flash, .5f, .57f),
        ["video"] = new("video", "#1de9a9", "#0c3a35", "#14304a", Video),
        ["subliminal"] = new("sub", "#7bee4a", "#1f3d16", "#0c3b3a", Subliminal),
        ["spiral"] = new("spiral", "#a96bff", "#241056", "#4a1260", Spiral),
        ["pinkfilter"] = new("pink", "#ff4fb8", "#4c1138", "#3b1450", Pink),
        ["wallpaper"] = new("wallpaper", "#2ce29a", "#0f3b35", "#173056", Wallpaper),
        ["visuals"] = new("visuals", "#2cc0ff", "#0d2f52", "#2b1c5c", Visuals),
        ["bubbles"] = new("pop", "#4fd0ff", "#0b2a55", "#2a1a58", Bubbles, .3f),
        ["bubblecount"] = new("count", "#3fbdf8", "#0b2f58", "#1c2264", Count),
        ["lockcard"] = new("lock", "#ff4a62", "#4a1220", "#401244", Lock),
        ["bouncingtext"] = new("bounce", "#ffc531", "#46300b", "#4a1a16", Bounce),
        ["mindwipe"] = new("wipe", "#5a96ff", "#122456", "#22206a", Wipe),
        ["braindrain"] = new("drain", "#ff5cc4", "#431244", "#251260", Drain),
        ["haptics"] = new("haptics", "#ff5ccf", "#45114a", "#152f58", Haptics),
        ["scheduler"] = new("scheduler", "#5fb0ff", "#14305a", "#2c1f5c", Schedule),
        ["ramp"] = new("ramp", "#ff8f45", "#4a2310", "#4a1440", Ramp),
        // Library > Assets: where the media comes from (FeatureScenes.Library.cs).
        ["media.own"] = new("media", "#6f8dff", "#18245c", "#33206a", OwnMedia, .45f, .5f),
        ["media.online"] = new("feed", "#ff8a3d", "#4a2312", "#45133f", Feed, .45f, .5f),
        ["media.both"] = new("mixed", "#ff5cc4", "#23205e", "#4a1a3c", Mixed, .45f, .5f),
    };

    internal static IEnumerable<string> Keys => Looks.Keys;
    internal static Look For(string key) => Looks.TryGetValue(key, out var look) ? look : CatalogueLooks[key];

    // ---- tools ------------------------------------------------------------------------------------

    private const float Tau = MathF.PI * 2;
    private static float Clamp(float v) => Math.Clamp(v, 0, 1);
    private static float Rand(float n) { var s = MathF.Sin(n * 127.1f + 11.7f) * 43758.547f; return s - MathF.Floor(s); }
    private static float Mod(float a, float b) { a %= b; return a < 0 ? a + b : a; }
    private static float Ease(float p) => 1 - MathF.Pow(1 - Clamp(p), 3);
    /// <summary>Up past its size and back, the small spring every arrival uses.</summary>
    private static float Spring(float p) => p <= 0 ? 0 : p >= 1 ? 1 : 1 + 2.1f * MathF.Pow(p - 1, 3) + 1.1f * MathF.Pow(p - 1, 2);
    private static SKColor Ink(string hex) => SKColor.Parse(hex);
    private static SKColor Fade(SKColor c, float a) => c.WithAlpha((byte)(c.Alpha * Clamp(a)));

    private static readonly Dictionary<string, SKImage> Sprites = new();
    private static readonly SKSamplingOptions Smooth = new(SKFilterMode.Linear, SKMipmapMode.Linear);

    private static SKImage Sprite(string name, int w, int h, Action<SKCanvas> paint)
    {
        if (Sprites.TryGetValue(name, out var made)) return made;
        using var surface = SKSurface.Create(new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Premul));
        surface.Canvas.Clear(SKColors.Transparent);
        paint(surface.Canvas);
        return Sprites[name] = surface.Snapshot();
    }

    private static void Put(SKCanvas c, SKImage image, float x, float y, float w, float h, float alpha = 1, float turn = 0)
    {
        if (alpha <= .004f || w <= .3f || h <= .3f) return;
        using var paint = new SKPaint { Color = SKColors.White.WithAlpha((byte)(255 * Clamp(alpha))) };
        c.Save();
        c.Translate(x, y);
        if (turn != 0) c.RotateRadians(turn);
        c.DrawImage(image, new SKRect(-w / 2, -h / 2, w / 2, h / 2), Smooth, paint);
        c.Restore();
    }

    private static void Glow(SKCanvas c, float x, float y, float r, string hex, float alpha = 1) =>
        Put(c, Sprite("glow" + hex, 128, 128, k =>
        {
            var ink = Ink(hex);
            using var shade = SKShader.CreateRadialGradient(new SKPoint(64, 64), 64, [ink, ink.WithAlpha(90), ink.WithAlpha(0)], [0, .4f, 1], SKShaderTileMode.Clamp);
            using var p = new SKPaint { Shader = shade };
            k.DrawRect(0, 0, 128, 128, p);
        }), x, y, r * 2, r * 2, alpha);

    /// <summary>A glass tube: a wide soft halo, the colour, a white heart.</summary>
    private static void Neon(SKCanvas c, SKPath path, string hex, float width, float alpha = 1)
    {
        using var p = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeCap = SKStrokeCap.Round, StrokeJoin = SKStrokeJoin.Round };
        var ink = Ink(hex);
        foreach (var (w, a, color) in new[] { (3.2f, .13f, ink), (2f, .24f, ink), (1f, 1f, ink), (.38f, .9f, SKColors.White) })
        {
            p.StrokeWidth = width * w;
            p.Color = Fade(color, a * alpha);
            c.DrawPath(path, p);
        }
    }

    private static SKPath Line(params float[] xy)
    {
        var path = new SKPath();
        path.MoveTo(xy[0], xy[1]);
        for (int i = 2; i < xy.Length; i += 2) path.LineTo(xy[i], xy[i + 1]);
        return path;
    }

    private static readonly string[][] Paper =
        [["#ffb347", "#ff6b6b"], ["#5ee6a8", "#2f8bff"], ["#c79bff", "#ff7ad9"], ["#5fb4ff", "#6a4bff"], ["#ffd66b", "#ff8a3d"]];

    /// <summary>A glowing picture card with a little spiral on it.</summary>
    private static SKImage Card(int i) => Sprite("card" + i % 5, 280, 256, k =>
    {
        var (a, b) = (Ink(Paper[i % 5][0]), Ink(Paper[i % 5][1]));
        var box = new SKRect(34, 34, 246, 222);
        using var halo = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, 15);
        using (var p = new SKPaint { Color = b.WithAlpha(190), MaskFilter = halo }) k.DrawRoundRect(box, 18, 18, p);
        using var fill = SKShader.CreateLinearGradient(new SKPoint(box.Left, box.Top), new SKPoint(box.Right, box.Bottom), [a, b], SKShaderTileMode.Clamp);
        using (var p = new SKPaint { Shader = fill, IsAntialias = true }) k.DrawRoundRect(box, 18, 18, p);
        using var line = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 6, Color = SKColors.White.WithAlpha(195), StrokeCap = SKStrokeCap.Round };
        k.DrawRoundRect(box, 18, 18, line);
        line.StrokeWidth = 12;
        using var coil = new SKPath();
        for (int s = 0; s <= 70; s++)
        {
            float q = s / 70f * Tau * 2.4f, r = 7 + 60 * s / 70f;
            var at = new SKPoint(140 + MathF.Cos(q) * r, 128 + MathF.Sin(q) * r);
            if (s == 0) coil.MoveTo(at); else coil.LineTo(at);
        }
        k.DrawPath(coil, line);
    });

    private static void DrawCard(Stage s, int i, float x, float y, float size, float turn, float alpha) =>
        Put(s.C, Card(i), x, y, size * 280 / 188, size * 256 / 188, alpha, turn);

    private static SKBitmap? _soap;
    private static bool _soapAsked;
    private static SKBitmap? Soap()
    {
        if (_soapAsked) return _soap;
        _soapAsked = true;
        try
        {
            using var stream = AssetLoader.Open(new Uri("avares://CCP.Avalonia/Resources/bubble.png"));
            _soap = SKBitmap.Decode(stream);
        }
        catch (Exception ex) { Log.Debug(ex, "The bubble picture did not load; the scene draws its own"); }
        return _soap;
    }

    /// <summary>CCP's own bubble with a neon rim.</summary>
    private static SKImage Bubble() => Sprite("bubble", 256, 256, k =>
    {
        const float r = 92, m = 128;
        using var halo = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, 12);
        using (var p = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 14, Color = Ink("#57c8ff").WithAlpha(190), MaskFilter = halo }) k.DrawCircle(m, m, r, p);
        using var body = SKShader.CreateRadialGradient(new SKPoint(m, m), r, [Ink("#1abef0ff"), Ink("#1e5aaaff"), Ink("#64ec77ff")], [0, .72f, 1], SKShaderTileMode.Clamp);
        using (var p = new SKPaint { Shader = body, IsAntialias = true }) k.DrawCircle(m, m, r, p);
        if (Soap() is { } soap)
        {
            float half = 1024f / 740 * r;
            using var image = SKImage.FromBitmap(soap);
            k.DrawImage(image, new SKRect(m - half, m - half, m + half, m + half), Smooth);
        }
        using var rim = SKShader.CreateLinearGradient(new SKPoint(m - r, m - r), new SKPoint(m + r, m + r), [Ink("#7ff6ff"), Ink("#4aa8ff"), Ink("#ec77ff")], SKShaderTileMode.Clamp);
        using (var p = new SKPaint { Shader = rim, IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 8 }) k.DrawCircle(m, m, r, p);
        using (var p = new SKPaint { Color = SKColors.White.WithAlpha(230), IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 9, StrokeCap = SKStrokeCap.Round })
            k.DrawArc(new SKRect(m - 66, m - 66, m + 66, m + 66), 195, 54, false, p);
    });

    private static void DrawBubble(Stage s, float x, float y, float r, float alpha = 1) =>
        Put(s.C, Bubble(), x, y, r * 256 / 92, r * 256 / 92, alpha);

    private static void Splash(Stage s, float x, float y, float r, float p, string hex)
    {
        using var ring = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = .4f + 2.4f * (1 - p), Color = Fade(Ink(hex), 1 - p) };
        using var dash = SKPathEffect.CreateDash([r * .5f, r * .35f], 0);
        ring.PathEffect = dash;
        s.C.DrawCircle(x, y, r * (1 + p * .35f), ring);
        using var dot = new SKPaint { IsAntialias = true, Color = Fade(Ink("#eaffff"), 1 - p) };
        for (int i = 0; i < 9; i++)
        {
            float a = i / 9f * Tau + .3f, d = r * (1 + p * .95f);
            s.C.DrawCircle(x + MathF.Cos(a) * d, y + MathF.Sin(a) * d + p * p * r * .3f, MathF.Max(.6f, r * .085f * (1 - p * .5f)), dot);
        }
    }

    private static SKPath HeartPath(float x, float y, float r)
    {
        var p = new SKPath();
        p.MoveTo(x, y + r * .85f);
        p.CubicTo(x - r * 1.5f, y - r * .1f, x - r * .8f, y - r * 1.15f, x, y - r * .4f);
        p.CubicTo(x + r * .8f, y - r * 1.15f, x + r * 1.5f, y - r * .1f, x, y + r * .85f);
        p.Close();
        return p;
    }

    private static SKImage Heart(string hex) => Sprite("heart" + hex, 192, 192, k =>
    {
        using var path = HeartPath(96, 96, 54);
        using var halo = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, 14);
        using (var p = new SKPaint { Color = Ink(hex).WithAlpha(210), MaskFilter = halo }) k.DrawPath(path, p);
        using var fill = SKShader.CreateLinearGradient(new SKPoint(60, 50), new SKPoint(130, 150), [Ink("#ffc2ec"), Ink(hex)], SKShaderTileMode.Clamp);
        using (var p = new SKPaint { Shader = fill, IsAntialias = true }) k.DrawPath(path, p);
        using (var p = new SKPaint { Color = SKColors.White.WithAlpha(215), IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 5 }) k.DrawPath(path, p);
    });

    private static SKTypeface? _round;
    private static SKTypeface Round()
    {
        if (_round != null) return _round;
        try
        {
            using var stream = AssetLoader.Open(new Uri("avares://CCP.Avalonia/Resources/fonts/fredoka/Fredoka-Bold.ttf"));
            _round = SKTypeface.FromStream(stream);
        }
        catch (Exception ex) { Log.Debug(ex, "Fredoka did not load for the scenes"); }
        return _round ??= SKTypeface.Default;
    }

    /// <summary>A ring of light from the middle, for the click.</summary>
    private static void Pulse(Stage s, float x, float y, string hex)
    {
        float p = s.Burst(.8f);
        if (p < 0) return;
        using var ring = new SKPath();
        ring.AddCircle(x, y, s.H * (.15f + 1.7f * Ease(p)));
        Neon(s.C, ring, hex, 3, 1 - p);
    }

    // ---- the sixteen -------------------------------------------------------------------------------

    private static void Bubbles(Stage s)
    {
        if (!s.Lit)
        {
            for (int i = 0; i < 9; i++)
            {
                float r = s.H * (.09f + .13f * Rand(i + 3));
                DrawBubble(s, s.X + s.W * (.06f + .9f * (i + .5f) / 9), s.H - r * .72f - s.H * .03f * (i % 2), r);
            }
            return;
        }
        int count = s.Row ? 9 : 13;
        float big = s.Row ? 1.15f : 1;
        for (int i = 0; i < count; i++)
        {
            float per = 4.2f + Rand(i) * 4, p = Mod(s.T / per + Rand(i + 40), 1);
            float r = s.H * big * (.105f + .17f * Rand(i + 7) * Rand(i + 7)), pop = .62f + .3f * Rand(i + 21);
            float x = s.X + s.W * (.03f + .94f * Mod(i * .618f + Rand(i + 60) * .2f, 1)) + MathF.Sin(s.T * 1.3f + i * 2) * s.H * .045f;
            float y = s.H + r - (s.H + 2 * r) * p;
            if (i % 3 == 0 && p > pop)
            {
                float q = (p - pop) * per / .42f;
                if (q < 1) Splash(s, x, s.H + r - (s.H + 2 * r) * pop, r, q, "#7ff0ff");
            }
            else DrawBubble(s, x, y, r * (1 + .03f * MathF.Sin(s.T * 3 + i)), .75f + .25f * Rand(i + 5));
        }
        if (s.Kick is < 0 or >= 1.1f) return;
        for (int i = 0; i < 24; i++)
        {
            float q = Clamp(s.Kick / 1.05f - Rand(i + 90) * .12f), a = -MathF.PI / 2 + (Rand(i + 2) - .5f) * 2.5f;
            float d = s.H * (.5f + 1.5f * Rand(i + 12)) * (1 - MathF.Pow(1 - q, 2.6f)), r = s.H * (.04f + .12f * Rand(i + 33));
            float x = s.X + s.W * (.1f + .8f * Rand(i + 70)) + MathF.Cos(a) * d * .55f, y = s.H * .98f + MathF.Sin(a) * d * .75f;
            if (q > .8f && i % 2 == 1) Splash(s, x, y, r, (q - .8f) / .2f, "#a8f6ff");
            else DrawBubble(s, x, y, r, 1 - MathF.Pow(q, 6));
        }
    }

    private static void Flash(Stage s)
    {
        if (!s.Lit)
        {
            for (int i = 0; i < 4; i++)
                DrawCard(s, i, s.X + s.W * (.2f + .2f * i), s.H * (.56f + .06f * (i % 2)), s.H * .42f, (i - 1.5f) * .13f, 1);
            return;
        }
        int n = s.Row ? 4 : 6;
        for (int i = 0; i < n; i++)
        {
            float beat = s.T / 2.6f + i / (float)n, p = Mod(beat, 1);
            int g = (int)MathF.Floor(beat);
            float size = s.H * (.4f + .2f * Rand(i + g * 7)), x = s.X + s.W * (.1f + .8f * Mod(i * .37f + g * .23f + .08f, 1));
            float gone = Clamp((p - .72f) / .28f), pop = p < .09f ? 1.25f * p / .09f : 1 + .06f * MathF.Exp(-(p - .09f) * 30);
            DrawCard(s, i + g, x, s.H * (.34f + .34f * Rand(i * 3 + g)) - gone * s.H * .12f, size * pop, (Rand(i + g * 5) - .5f) * .5f, 1 - gone);
        }
        float b = s.Burst(.85f);
        if (b < 0) return;
        for (int i = 0; i < 9; i++)
        {
            float e = Ease(b), a = i / 9f * Tau + .4f;
            DrawCard(s, i, s.X + s.W * .5f + MathF.Cos(a) * s.W * .46f * e, s.H * .5f + MathF.Sin(a) * s.H * .42f * e, s.H * (.22f + .26f * e), a * .15f * e, 1 - MathF.Pow(b, 5));
        }
    }

    private static SKImage Swirl(bool shine) => Sprite("swirl" + shine, 512, 512, k =>
    {
        k.Translate(256, 256);
        void Arms(string[] colors, float width, float shift)
        {
            const int steps = 150;
            for (int c = 0; c < colors.Length; c++)
            {
                using var path = new SKPath();
                SKPoint At(int i, int side)
                {
                    float p = i / (float)steps, r = 250 * MathF.Pow(p, 1.25f), q = c / (float)colors.Length * Tau + p * 2.6f * Tau + side * width + shift;
                    return new SKPoint(MathF.Cos(q) * r, MathF.Sin(q) * r);
                }
                for (int i = 0; i <= steps; i++) { if (i == 0) path.MoveTo(At(i, -1)); else path.LineTo(At(i, -1)); }
                for (int i = steps; i >= 0; i--) path.LineTo(At(i, 1));
                path.Close();
                using var p = new SKPaint { Color = Ink(colors[c]), IsAntialias = true };
                k.DrawPath(path, p);
            }
        }
        if (!shine) Arms(["#8a3dff", "#ff4fc4", "#5b2be0"], .44f, 0);
        else Arms(["#ffd1ff", "#ffc0ee", "#cdb6ff"], .05f, .34f);
    });

    private static void Spiral(Stage s)
    {
        float x = s.X + s.W * (s.Row ? .64f : .63f), y = s.H / 2, r = s.H * (s.Row ? 1.5f : 1.25f);
        float zoom = s.Kick >= 0 ? 1 + .22f * MathF.Exp(-s.Kick * 4) * MathF.Cos(s.Kick * 13) : 1;
        float turn = s.Lit ? -s.T * .66f - (s.Kick >= 0 ? 2.4f * (1 - MathF.Exp(-s.Kick * 3)) : 0) : .5f;
        Put(s.C, Swirl(false), x, y, r * zoom * 2, r * zoom * 2, .95f, turn);
        Put(s.C, Swirl(true), x, y, r * zoom * 2, r * zoom * 2, .55f, turn);
        Glow(s.C, x, y, s.H * .3f, "#ffb4f4", .95f);
        Glow(s.C, x, y, s.H * .12f, "#ffffff", .9f);
        Pulse(s, x, y, "#ff8be6");
    }

    private static SKImage Frame() => Sprite("frame", 300, 180, k =>
    {
        var box = new SKRect(8, 8, 292, 172);
        using (var p = new SKPaint { Color = Ink("#0a1a22"), IsAntialias = true }) k.DrawRoundRect(box, 16, 16, p);
        using var fill = SKShader.CreateLinearGradient(new SKPoint(20, 34), new SKPoint(280, 150), [Ink("#1de9a9"), Ink("#0b8ea0"), Ink("#2a62d8")], SKShaderTileMode.Clamp);
        using (var p = new SKPaint { Shader = fill, IsAntialias = true }) k.DrawRoundRect(new SKRect(20, 36, 280, 144), 10, 10, p);
        using (var p = new SKPaint { Color = Ink("#c9ffee"), IsAntialias = true })
            for (int i = 0; i < 8; i++) { k.DrawRoundRect(new SKRect(24 + i * 33, 16, 42 + i * 33, 28), 3, 3, p); k.DrawRoundRect(new SKRect(24 + i * 33, 152, 42 + i * 33, 164), 3, 3, p); }
        using var play = Line(134, 64, 178, 90, 134, 116, 134, 64);
        play.Close();
        Neon(k, play, "#d6ff9f", 9);
    });

    private static void Video(Stage s)
    {
        float h = s.H * (s.Row ? .7f : .62f), w = h * 300 / 180, step = w * .97f, shift = Mod((s.Lit ? s.Fast : 0) * s.H * .3f, step);
        float mid = s.X + s.W * .58f;
        for (float x = s.Right + step; x > s.X - step; x -= step)
        {
            float at = x - shift, near = MathF.Exp(-MathF.Pow((at - mid) / (w * .7f), 2));
            if (s.Lit) Glow(s.C, at, s.H / 2, h * .95f, "#1de9a9", .5f * near);
            Put(s.C, Frame(), at, s.H / 2, w * (1 + .14f * near), h * (1 + .14f * near), .62f + .38f * near);
        }
        Pulse(s, mid, s.H / 2, "#a9ffd9");
    }

    private static SKImage Speech(int kind) => Sprite("speech" + kind, 260, 200, k =>
    {
        using var path = SKPath.ParseSvgPathData("M52 30H208Q230 30 230 52V106Q230 128 208 128H122L84 164V128H52Q30 128 30 106V52Q30 30 52 30Z");
        using (var p = new SKPaint { Color = Ink("#30b8ff5c"), IsAntialias = true }) k.DrawPath(path, p);
        Neon(k, path, "#8df04e", 10);
        if (kind == 0) { using var heart = HeartPath(130, 82, 27); Neon(k, heart, "#f2ff8a", 8); }
        else { using var bars = Line(74, 66, 186, 66); using var low = Line(74, 95, kind == 1 ? 150 : 168, 95); Neon(k, bars, "#f2ff8a", 9); Neon(k, low, "#f2ff8a", 9); }
    });

    private static void Subliminal(Stage s)
    {
        if (!s.Lit)
        {
            Put(s.C, Speech(1), s.X + s.W * .34f, s.H * .56f, s.H * .78f, s.H * .6f);
            Put(s.C, Speech(0), s.X + s.W * .72f, s.H * .5f, s.H * .92f, s.H * .71f);
            return;
        }
        int n = s.Row ? 3 : 5;
        for (int i = 0; i < n; i++)
        {
            float beat = s.Fast / 2.8f + i / (float)n, p = Mod(beat, 1);
            int g = (int)MathF.Floor(beat);
            float a = Clamp(p / .16f) * (1 - Clamp((p - .42f) / .4f)), size = s.H * (.7f + .35f * Rand(i + g * 3)) * (.92f + .22f * p);
            float x = s.X + s.W * (.14f + .74f * Mod(i * .41f + g * .29f, 1)), y = s.H * (.36f + .3f * Rand(i * 5 + g));
            Put(s.C, Speech((i + g) % 3), x + s.H * .1f * p, y, size * 1.12f, size * .86f, a * .28f);
            Put(s.C, Speech((i + g) % 3), x, y, size, size * .77f, a);
        }
        Pulse(s, s.X + s.W * .55f, s.H / 2, "#c9ff8f");
    }

    private static void Pink(Stage s)
    {
        float breath = s.Lit ? .5f + .5f * MathF.Sin(s.T * 1.1f) : .4f, flood = s.Burst(.9f);
        Glow(s.C, s.X + s.W * .6f, s.H * .5f, s.W * .62f, "#ff37ac", .5f + .35f * breath);
        if (s.Lit) Glow(s.C, s.X + s.W * Mod(s.T * .16f, 1.4f) - s.W * .2f, s.H * .3f, s.H * 1.1f, "#ffa6e6", .5f);
        int n = s.Row ? 5 : 9;
        for (int i = 0; i < n; i++)
        {
            float per = 5 + Rand(i) * 4, p = s.Lit ? Mod(s.Fast / per + Rand(i + 30), 1) : .3f + .4f * Rand(i + 9), r = s.H * (.1f + .16f * Rand(i + 4));
            float x = s.X + s.W * (.05f + .9f * Mod(i * .618f, 1)) + MathF.Sin((s.Lit ? s.T : 0) * 1.4f + i) * s.H * .06f;
            Put(s.C, Heart("#ff4fb8"), x, s.H * 1.2f - s.H * 1.5f * p, r * 3.4f, r * 3.4f, (1 - Clamp((p - .7f) / .3f)) * (.6f + .4f * Rand(i + 2)), .22f * MathF.Sin((s.Lit ? s.T : 1) + i * 2));
        }
        if (flood < 0) return;
        Glow(s.C, s.X + s.W * .55f, s.H / 2, s.W * (.2f + .9f * Ease(flood)), "#ff63c4", 1 - flood);
        Pulse(s, s.X + s.W * .55f, s.H / 2, "#ffa6e6");
    }

    private static void Wallpaper(Stage s)
    {
        const int rows = 2;
        float gap = s.H * .06f, h = (s.H - gap * 3) / rows, w = h * 1.34f;
        int cols = (int)MathF.Ceiling(s.W / (w + gap)) + 1;
        for (int c = 0; c < cols; c++)
        for (int r = 0; r < rows; r++)
        {
            float beat = s.Lit ? s.Fast / 4.4f + Rand(c * 3 + r * 11) : 0, p = Mod(beat, 1), flip = p < .16f ? p / .16f : 1;
            int g = (int)MathF.Floor(beat) + c + r * 2 - (flip < .5f ? 1 : 0);
            float x = s.Right - gap - w / 2 - c * (w + gap), y = gap + h / 2 + r * (h + gap);
            DrawTile(s, Mod(g, 5), x, y, w * MathF.Abs(MathF.Cos(flip * MathF.PI)), h);
        }
        Pulse(s, s.X + s.W * .6f, s.H / 2, "#9affd6");
    }

    private static void DrawTile(Stage s, float color, float x, float y, float w, float h) =>
        Put(s.C, Sprite("tile" + color, 268, 200, k =>
        {
            var pair = Paper[(int)color];
            using var fill = SKShader.CreateLinearGradient(new SKPoint(0, 0), new SKPoint(268, 200), [Ink(pair[0]), Ink(pair[1])], SKShaderTileMode.Clamp);
            using (var p = new SKPaint { Shader = fill, IsAntialias = true }) k.DrawRoundRect(new SKRect(4, 4, 264, 196), 20, 20, p);
            using var white = new SKPaint { Color = SKColors.White.WithAlpha(180), IsAntialias = true };
            k.DrawCircle(206, 58, 19, white);
            using var hills = Line(4, 160, 78, 84, 128, 138, 176, 104, 264, 176, 264, 196, 4, 196);
            white.Color = SKColors.White.WithAlpha(105);
            k.DrawPath(hills, white);
            white.Color = SKColors.White.WithAlpha(190); white.Style = SKPaintStyle.Stroke; white.StrokeWidth = 5;
            k.DrawRoundRect(new SKRect(4, 4, 264, 196), 20, 20, white);
        }), x, y, w, h);

    private static void Visuals(Stage s)
    {
        float t = s.Lit ? s.T : 0, x = s.X + s.W * .6f, y = s.H * .5f, w = s.H * .86f, blink = Mod(t, 4.2f), open = !s.Lit ? .55f : blink < .26f ? MathF.Abs(blink - .13f) / .13f : 1;
        for (int i = 0; i < 9; i++)
        {
            float p = Mod(t / (2.2f + Rand(i)) + Rand(i + 8), 1), a = MathF.Sin(p * MathF.PI), r = s.H * .05f * a;
            float px = s.X + s.W * Rand(i + 20), py = s.H * (.1f + .8f * Rand(i + 50));
            using var star = Line(px - r, py, px + r, py, px, py, px, py - r, px, py + r);
            Neon(s.C, star, i % 2 == 0 ? "#ffd84a" : "#7fe9ff", s.H * .016f, a);
        }
        float lid = s.H * .36f * open + 1;
        using var eye = new SKPath();
        eye.MoveTo(x - w, y); eye.CubicTo(x - w * .5f, y - lid * 1.35f, x + w * .5f, y - lid * 1.35f, x + w, y); eye.CubicTo(x + w * .5f, y + lid * 1.35f, x - w * .5f, y + lid * 1.35f, x - w, y); eye.Close();
        s.C.Save();
        s.C.ClipPath(eye, antialias: true);
        using (var white = new SKPaint { Color = Ink("#c00a1c3c") }) s.C.DrawPaint(white);
        float ix = x + MathF.Sin(t * .9f) * w * .34f, iy = y + MathF.Sin(t * 1.3f) * s.H * .05f;
        Glow(s.C, ix, iy, s.H * .42f, "#ff6fc8", .8f);
        using var iris = new SKPath(); iris.AddCircle(ix, iy, s.H * .2f);
        Neon(s.C, iris, "#ff6fc8", s.H * .05f);
        Glow(s.C, ix, iy, s.H * .12f, "#ffffff");
        s.C.Restore();
        Neon(s.C, eye, "#4fd0ff", s.H * .045f);
    }

    private static void Count(Stage s)
    {
        int n = s.Row ? 3 : 5;
        const float each = .62f;
        float cycle = n * each + 1.7f, t = s.Lit ? Mod(s.Fast, cycle) : cycle - 1, step = s.W / (n + .15f);
        using var font = new SKFont(Round(), s.H * .4f);
        using var ink = new SKPaint { IsAntialias = true, Color = SKColors.White };
        using var dark = new SKPaint { IsAntialias = true, Color = Ink("#b0062348") };
        for (int i = 0; i < n; i++)
        {
            float age = t - i * each, x = s.X + step * (i + .55f), out_ = t - (cycle - .55f) - i * .05f;
            if (age <= 0) continue;
            float r = MathF.Min(s.H * .31f, step * .47f) * Spring(age / .4f), y = s.H * .5f + (s.Lit ? MathF.Sin(s.T * 2 + i) * s.H * .035f : 0);
            if (out_ > 0) { if (out_ < .36f) Splash(s, x, y, r, out_ / .36f, "#7ff0ff"); continue; }
            Glow(s.C, x, y, r * 1.7f, "#38b6ff", .5f * MathF.Exp(-age * 2));
            DrawBubble(s, x, y, r);
            var digit = (i + 1).ToString();
            font.Size = MathF.Max(1, r * 1.3f);
            float w = font.MeasureText(digit, ink);
            s.C.DrawText(digit, x - w / 2 + 1, y + font.Size * .36f + 1.5f, font, dark);
            s.C.DrawText(digit, x - w / 2, y + font.Size * .36f, font, ink);
        }
        Pulse(s, s.X + s.W * .5f, s.H / 2, "#8fe6ff");
    }

    private static void Lock(Stage s)
    {
        float t = s.Lit ? s.Fast : 0, key = s.H * (s.Row ? .25f : .235f), gap = key * .2f, right = s.Right - s.H * .12f;
        int cols = Math.Max(3, (int)((right - s.X) / (key + gap)));
        float left = right - cols * (key + gap) + gap;
        int typed = (int)Mod(t * 5, cols + 5);
        using var fill = new SKPaint { IsAntialias = true };
        for (int i = 0; i < cols; i++)
        {
            bool lit = s.Lit && i < typed;
            using var dash = Line(left + i * (key + gap) + key * .12f, s.H * .22f, left + i * (key + gap) + key * .88f, s.H * .22f);
            Neon(s.C, dash, lit ? "#ffd08a" : "#7a3a55", s.H * .04f, lit ? 1 : .6f);
        }
        for (int r = 0; r < 2; r++)
        for (int i = 0; i < cols; i++)
        {
            // The key being typed is down; one key a letter, all over the board.
            int now = (int)MathF.Floor(t * 5), at = (int)(Rand(now % 97) * cols * 2);
            float since = Mod(t * 5, 1), down = s.Lit && typed < cols && at == r * cols + i ? 1 - since : 0;
            float x = left + i * (key + gap), y = s.H * .38f + r * (key + gap) + down * key * .14f;
            if (down > 0) Glow(s.C, x + key / 2, y + key / 2, key * 1.3f, "#ff5a70", down);
            fill.Color = Ink("#5a0c22"); s.C.DrawRoundRect(x, y + key * .16f - down * key * .1f, key, key, key * .26f, key * .26f, fill);
            fill.Color = down > 0 ? Ink("#ffb39d") : r == 0 ? Ink("#ff5a70") : Ink("#e23a78"); s.C.DrawRoundRect(x, y, key, key, key * .26f, key * .26f, fill);
            fill.Color = SKColors.White.WithAlpha(120); s.C.DrawRoundRect(x + key * .2f, y + key * .16f, key * .6f, key * .13f, key * .06f, key * .06f, fill);
        }
        Pulse(s, s.X + s.W * .55f, s.H / 2, "#ff9aa8");
    }

    private static readonly string[] BounceInk = ["#ffc531", "#4fd8ff", "#ff62c0", "#8df04e"];

    private static SKImage Badge(int i) => Sprite("badge" + i, 320, 200, k =>
    {
        using var box = new SKPath(); box.AddRoundRect(new SKRect(36, 44, 284, 156), 34, 34);
        using (var p = new SKPaint { Color = Ink(BounceInk[i]).WithAlpha(46), IsAntialias = true }) k.DrawPath(box, p);
        Neon(k, box, BounceInk[i], 13);
        using var heart = HeartPath(98, 99, 27); Neon(k, heart, "#ffffff", 8);
        using var a = Line(152, 84, 244, 84); using var b = Line(152, 116, 214, 116);
        Neon(k, a, BounceInk[i], 12); Neon(k, b, BounceInk[i], 12);
    });

    private static void Bounce(Stage s)
    {
        float h = s.H * (s.Row ? .62f : .56f), w = h * 1.6f, roomX = MathF.Max(1, s.W - w * .84f), roomY = s.H - h * .66f;
        (float X, float Y, int Hits) At(float t)
        {
            float u = t * s.H * .5f / roomX + .37f, v = t * s.H * .36f / roomY + .2f;
            float Tri(float q) { q = Mod(q, 2); return q < 1 ? q : 2 - q; }
            return (s.X + w * .42f + roomX * Tri(u), h * .33f + roomY * Tri(v), (int)MathF.Floor(u) + (int)MathF.Floor(v));
        }
        float t = s.Lit ? s.Fast * 1.15f : .7f;
        if (s.Lit) for (int g = 4; g > 0; g--) { var old = At(t - g * .09f); Put(s.C, Badge(old.Hits & 3), old.X, old.Y, w, h, .2f - g * .035f); }
        var now = At(t);
        Put(s.C, Badge(now.Hits & 3), now.X, now.Y, w, h);
        Pulse(s, now.X, now.Y, BounceInk[now.Hits & 3]);
    }

    private static void Wipe(Stage s)
    {
        float t = s.Lit ? s.Fast : 0, cx = s.X + s.W * .55f, cy = s.H * 1.12f, len = s.H * 1.05f;
        const float reach = 1.12f, speed = 1.9f;
        float arm = s.Lit ? reach * MathF.Sin(t * speed) : -.5f;
        for (int i = 0; i < (s.Row ? 26 : 54); i++)
        {
            float x = s.X + s.W * Rand(i + 3), y = s.H * (.04f + .9f * Rand(i + 77)), dx = x - cx, dy = cy - y, a = MathF.Atan2(dx, dy), d = MathF.Sqrt(dx * dx + dy * dy);
            float wet = 1;
            if (s.Lit && d < len && MathF.Abs(a) < reach)
            {
                // How long since the blade last passed here.
                float q = MathF.Asin(a / reach), w = t * speed;
                wet = Clamp(MathF.Min(Mod(w - q, Tau), Mod(w - (MathF.PI - q), Tau)) / speed / 1.3f);
            }
            float r = s.H * (.022f + .035f * Rand(i + 31)) * (.35f + .65f * wet);
            Glow(s.C, x, y, r * 2.4f, "#6cc4ff", .7f * wet);
            using var drop = new SKPaint { IsAntialias = true, Color = Fade(Ink("#dff4ff"), .9f * wet) };
            s.C.DrawOval(x, y, r * .8f, r, drop);
        }
        s.C.Save();
        s.C.Translate(cx, cy);
        s.C.RotateRadians(arm);
        using var stick = Line(0, 0, 0, -len * .62f); using var blade = Line(0, -len * .36f, 0, -len * .97f);
        Neon(s.C, stick, "#8a9bff", s.H * .03f); Neon(s.C, blade, "#3ff2ff", s.H * .06f);
        s.C.Restore();
        Pulse(s, cx, s.H * .6f, "#9ad4ff");
    }

    private static void Drain(Stage s)
    {
        float t = s.Lit ? s.Fast : 0, level = s.H * (s.Lit ? .6f + .07f * MathF.Sin(t * .5f) : .72f);
        float Surface(float x, float lag) => level + MathF.Sin(x / s.H * 3.1f + t * 1.7f + lag) * s.H * .045f + MathF.Sin(x / s.H * 5.3f - t * 1.1f + lag) * s.H * .025f;
        void Water(string top, string low, float lag, float down)
        {
            using var path = new SKPath();
            path.MoveTo(-2, s.H + 4);
            for (float x = -2; x <= s.Right + 6; x += 5) path.LineTo(x, Surface(x, lag) + down);
            path.LineTo(s.Right + 6, s.H + 4); path.Close();
            using var shade = SKShader.CreateLinearGradient(new SKPoint(0, level), new SKPoint(0, s.H), [Ink(top), Ink(low)], SKShaderTileMode.Clamp);
            using var p = new SKPaint { Shader = shade, IsAntialias = true };
            s.C.DrawPath(path, p);
        }
        Water("#b08a3dff", "#d0401a9a", 2, -s.H * .06f);
        int n = s.Row ? 3 : 5;
        for (int i = 0; i < n; i++)
        {
            float x = s.X + s.W * (.12f + .8f * i / MathF.Max(1, n - 1) * .95f), p = s.Lit ? Mod(t / 1.9f + Rand(i + 5), 1) : .3f, hang = Clamp(p / .4f), fall = Clamp((p - .4f) / .32f), hit = Surface(x, 0);
            float r = s.H * .075f * (.4f + .6f * hang), y = -r + s.H * .12f * hang + (hit - s.H * .1f) * fall * fall;
            if (p < .72f)
            {
                using var path = new SKPath();
                path.MoveTo(x, y - r * 1.9f); path.CubicTo(x + r * .3f, y - r, x + r, y - r * .3f, x + r, y + r * .2f); path.ArcTo(new SKRect(x - r, y - r * .8f, x + r, y + r * 1.2f), 0, 180, false); path.CubicTo(x - r, y - r * .3f, x - r * .3f, y - r, x, y - r * 1.9f); path.Close();
                Glow(s.C, x, y, r * 2.6f, "#ff5cc4", .8f);
                using var ink = new SKPaint { Color = Ink("#ff8fdc"), IsAntialias = true };
                s.C.DrawPath(path, ink);
            }
            else if (s.Lit)
            {
                float q = (p - .72f) / .28f;
                using var ring = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 2.2f, Color = Fade(Ink("#ffd0f3"), 1 - q) };
                s.C.DrawOval(x, hit, s.H * .28f * q, s.H * .07f * q, ring);
            }
        }
        Water("#d8ff5cc4", "#e08a2be0", 0, 0);
        using var line = new SKPath();
        for (float x = -2; x <= s.Right + 6; x += 5) { if (line.IsEmpty) line.MoveTo(x, Surface(x, 0)); else line.LineTo(x, Surface(x, 0)); }
        Neon(s.C, line, "#ff9ae2", s.H * .03f);
        Pulse(s, s.X + s.W * .55f, s.H * .5f, "#ffa6ea");
    }

    private static void Haptics(Stage s)
    {
        float t = s.Lit ? s.Fast : .3f;
        string[] ink = ["#5ff2ff", "#ffd84a", "#ff5ccf"];
        for (int k = 0; k < 3; k++)
        {
            using var path = new SKPath();
            for (float x = s.X; x <= s.Right + 4; x += 4)
            {
                float q = (x - s.X) / s.W, beat = .25f + .75f * MathF.Pow(.5f + .5f * MathF.Sin(t * 2.3f - q * 5 + k), 2);
                float y = s.H / 2 + MathF.Sin(q * s.W / s.H * 8.5f - t * (7 + k) + k * 2.1f) * s.H * (.13f + .08f * k) * (s.Lit ? beat * 1.35f : .5f) * MathF.Sin(MathF.Min(1, q * 1.4f) * MathF.PI / 2);
                if (path.IsEmpty) path.MoveTo(x, y); else path.LineTo(x, y);
            }
            Neon(s.C, path, ink[k], s.H * (.03f + .012f * k));
        }
        Pulse(s, s.X + s.W * .55f, s.H / 2, "#ff9ae2");
    }

    private static void Schedule(Stage s)
    {
        int rows = s.Row ? 2 : 3;
        float gap = s.H * .055f, box = (s.H * .84f - gap * (rows - 1)) / rows, right = s.Right - s.H * .12f;
        int cols = Math.Min(7, Math.Max(3, (int)((right - s.X) / (box + gap))));
        float left = right - cols * (box + gap) + gap, all = cols * rows, now = s.Lit ? Mod(s.Fast * 2.4f, all + 4) : all * .45f;
        using var fill = new SKPaint { IsAntialias = true };
        for (int i = 0; i < all; i++)
        {
            float x = left + i % cols * (box + gap), y = s.H * .08f + i / cols * (box + gap), since = now - i, pop = since is > 0 and < 1 ? 1 + .22f * MathF.Sin(since * MathF.PI) : 1;
            bool done = since > 0, free = i % 7 is 2 or 5;
            float half = box / 2 * pop;
            if (since is > 0 and < 1.6f) Glow(s.C, x + box / 2, y + box / 2, box * 1.2f, "#7fc4ff", 1 - since / 1.6f);
            fill.Color = !done ? Ink("#2f3f7a") : free ? Ink("#ff7ad0") : Ink("#58aaff");
            var at = new SKRect(x + box / 2 - half, y + box / 2 - half, x + box / 2 + half, y + box / 2 + half);
            s.C.DrawRoundRect(at, box * .24f, box * .24f, fill);
            fill.Color = SKColors.White.WithAlpha((byte)(done ? 215 : 50));
            s.C.DrawRoundRect(new SKRect(at.Left + box * .2f, at.Top + box * .17f, at.Right - box * .2f, at.Top + box * .28f), box * .05f, box * .05f, fill);
            if (!done) continue;
            using var tick = Line(x + box * .3f, y + box * .6f, x + box * .45f, y + box * .75f, x + box * .72f, y + box * .45f);
            using var white = new SKPaint { Color = SKColors.White, IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = box * .1f, StrokeCap = SKStrokeCap.Round, StrokeJoin = SKStrokeJoin.Round };
            s.C.DrawPath(tick, white);
        }
        Pulse(s, s.X + s.W * .55f, s.H / 2, "#a8d6ff");
    }

    private static void Ramp(Stage s)
    {
        int n = s.Row ? 6 : 10;
        float right = s.Right - s.H * .12f, step = (right - s.X) / n, w = step * .66f, foot = s.H * .92f, p = s.Lit ? Mod(s.Fast / 3.8f, 1) : 1;
        for (int i = 0; i < n; i++)
        {
            float q = i / (n - 1f), full = s.H * (.14f + .6f * q * q + .1f * q), up = s.Lit ? Ease((p * 1.9f - q) / .3f) * (1 - Ease((p - .9f) / .1f)) : 1;
            float tall = s.H * .07f + (full - s.H * .07f) * up + (s.Lit ? MathF.Sin(s.T * 5 + i) * s.H * .012f * up : 0), x = s.X + step * i + (step - w) / 2;
            string hue = q < .34f ? "#ffd45a" : q < .67f ? "#ff9340" : "#ff4f86";
            Glow(s.C, x + w / 2, foot - tall, w * 1.5f, hue, .7f * up);
            using var shade = SKShader.CreateLinearGradient(new SKPoint(0, foot - tall), new SKPoint(0, foot), [Ink(hue), Ink(hue).WithAlpha(70)], SKShaderTileMode.Clamp);
            using var bar = new SKPaint { Shader = shade, IsAntialias = true };
            s.C.DrawRoundRect(new SKRect(x, foot - tall, x + w, foot), w * .28f, w * .28f, bar);
            using var top = new SKPaint { Color = SKColors.White.WithAlpha((byte)(90 + 140 * up)), IsAntialias = true };
            s.C.DrawRoundRect(new SKRect(x + w * .16f, foot - tall + w * .13f, x + w * .84f, foot - tall + w * .27f), w * .07f, w * .07f, top);
        }
        Pulse(s, s.X + s.W * .7f, s.H * .4f, "#ffc09a");
    }
}
