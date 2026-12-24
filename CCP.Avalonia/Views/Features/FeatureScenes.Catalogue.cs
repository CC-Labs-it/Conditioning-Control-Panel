using System;
using System.Collections.Generic;
using SkiaSharp;

namespace ConditioningControlPanel.Avalonia.Views.Features;

/// <summary>The four kinds of Library &gt; Catalogue, drawn like the Studio features but no features themselves, so they
/// stay out of <see cref="Keys"/>.</summary>
internal static partial class FeatureScenes
{
    private static readonly Dictionary<string, Look> CatalogueLooks = new()
    {
        ["cat.enhancements"] = new("video", "#1de9a9", "#0c3a35", "#14304a", CatVideo, ButtonLeft: .5f),
        ["cat.presets"] = new("save", "#ff4fb8", "#4c1138", "#3b1450", CatPresets, ButtonLeft: .56f),
        ["cat.sessions"] = new("session", "#ffc531", "#46300b", "#4a1a16", CatSessions, ButtonLeft: .52f),
        ["cat.mods"] = new("style", "#a96bff", "#241056", "#4a1260", CatMods, ButtonLeft: .56f),
    };

    internal static IEnumerable<string> CatalogueKeys => CatalogueLooks.Keys;

    /// <summary>A timeline: moments of a video light up as the play head passes them.</summary>
    private static void CatVideo(Stage s)
    {
        float left = s.X + s.W * .1f, right = s.Right - s.H * .16f, wide = right - left, y = s.H * .7f;
        float p = s.Lit ? Mod(s.Fast / 4.6f, 1) : .55f, head = left + wide * p;
        using (var rail = Line(left, y, right, y)) Neon(s.C, rail, "#1de9a9", s.H * .03f, .5f);
        (float At, string Hue, int Kind)[] marks = [(.1f, "#ff7ad9", 0), (.34f, "#ffd45a", 1), (.58f, "#7bee4a", 2), (.84f, "#5fb4ff", 0)];
        foreach (var (at, hue, kind) in marks)
        {
            float x = left + wide * at, since = Mod(p - at, 1) * 4.6f, on = s.Lit ? 1 - Ease(since / 1.5f) : .35f;
            float up = s.H * .34f - s.H * .05f * on, r = s.H * (.09f + .045f * on);
            using (var stem = Line(x, y, x, up + r)) Neon(s.C, stem, hue, s.H * .014f, .3f + .5f * on);
            Glow(s.C, x, up, r * 3, hue, .25f + .75f * on);
            if (kind == 0) Put(s.C, Heart(hue), x, up, r * 3.4f, r * 3.4f, .55f + .45f * on);
            else if (kind == 1) DrawBubble(s, x, up, r, .55f + .45f * on);
            else DrawCard(s, 1, x, up, r * 1.9f, .12f, .55f + .45f * on);
        }
        Glow(s.C, head, y, s.H * .24f, "#1de9a9");
        using var knob = new SKPaint { Color = SKColors.White, IsAntialias = true };
        s.C.DrawCircle(head, y, s.H * .055f, knob);
    }

    /// <summary>A desk of faders that walk from one mix to the next.</summary>
    private static void CatPresets(Stage s)
    {
        const int n = 5;
        string[] hues = ["#ff4fb8", "#ffb347", "#7bee4a", "#4fd0ff", "#c79bff"];
        float left = s.X + s.W * .12f, step = (s.Right - s.H * .2f - left) / (n - 1), top = s.H * .2f, foot = s.H * .82f;
        float beat = s.Lit ? s.Fast / 1.9f : 0, whole = MathF.Floor(beat), go = Spring((beat - whole) * 1.9f);
        for (int i = 0; i < n; i++)
        {
            float a = .12f + .76f * Rand(whole * 7 + i * 3 + 1), b = .12f + .76f * Rand((whole + 1) * 7 + i * 3 + 1);
            float v = Clamp(a + (b - a) * go), x = left + step * i, y = foot - (foot - top) * v;
            using (var slot = Line(x, top, x, foot)) Neon(s.C, slot, "#6b6490", s.H * .018f, .45f);
            using (var fill = Line(x, y, x, foot)) Neon(s.C, fill, hues[i], s.H * .032f, .9f);
            Glow(s.C, x, y, s.H * .2f, hues[i], .8f);
            using var cap = new SKPaint { Color = SKColors.White, IsAntialias = true };
            float w = s.H * .115f, h = s.H * .06f;
            s.C.DrawRoundRect(new SKRect(x - w, y - h, x + w, y + h), h, h, cap);
        }
    }

    /// <summary>A session's rise, hold and return, with the light travelling along it.</summary>
    private static void CatSessions(Stage s)
    {
        float left = s.X + s.W * .06f, right = s.Right - s.H * .16f, wide = right - left;
        float Height(float q) => s.H * (.8f - .56f * Ease(q / .62f) * (1 - .72f * Ease((q - .72f) / .28f)) - .045f * MathF.Sin(q * 21));
        SKPath Curve(float until)
        {
            var path = new SKPath();
            path.MoveTo(left, Height(0));
            for (int i = 1; i <= 48 && i / 48f <= until; i++) path.LineTo(left + wide * i / 48f, Height(i / 48f));
            return path;
        }
        float p = s.Lit ? Mod(s.Fast / 5.2f, 1) : 1;
        using (var all = Curve(1)) Neon(s.C, all, "#a4702a", s.H * .02f, .55f);
        using (var past = Curve(p))
        {
            using var under = new SKPath(past);
            under.LineTo(left + wide * MathF.Floor(p * 48) / 48f, s.H * .9f);
            under.LineTo(left, s.H * .9f);
            under.Close();
            using var shade = SKShader.CreateLinearGradient(new SKPoint(0, s.H * .2f), new SKPoint(0, s.H * .9f), [Ink("#ffc531").WithAlpha(120), Ink("#ff6b3d").WithAlpha(0)], SKShaderTileMode.Clamp);
            using var fill = new SKPaint { Shader = shade, IsAntialias = true };
            s.C.DrawPath(under, fill);
            Neon(s.C, past, "#ffc531", s.H * .034f);
        }
        if (!s.Lit) return;
        float x = left + wide * p, y = Height(p);
        Glow(s.C, x, y, s.H * .3f, "#ffc531");
        using var dot = new SKPaint { Color = SKColors.White, IsAntialias = true };
        s.C.DrawCircle(x, y, s.H * .06f, dot);
    }

    /// <summary>One small panel, repainted by a wave of the next look.</summary>
    private static void CatMods(Stage s)
    {
        (string Ground, string Ink, string Pop)[] looks = [("#3a1a63", "#c79bff", "#ff7ad9"), ("#0f3f4e", "#5ee6e0", "#ffd66b"), ("#57172f", "#ff8aa8", "#ffc531"), ("#1b3a1d", "#8df06a", "#4fd0ff")];
        float beat = s.Lit ? s.Fast / 2.3f : 0, whole = MathF.Floor(beat), go = Ease((beat - whole) * 1.7f);
        int now = (int)Mod(whole, looks.Length), next = (now + 1) % looks.Length;
        var box = SKRect.Create(s.X + s.W * .16f, s.H * .15f, Math.Min(s.W * .72f, s.H * 1.5f), s.H * .7f);
        float edge = box.Left - box.Height * .4f + (box.Width + box.Height * .8f) * (s.Lit ? go : 0);
        Glow(s.C, box.MidX, box.MidY, box.Width * .75f, looks[now].Pop, .55f * (1 - go));
        Glow(s.C, box.MidX, box.MidY, box.Width * .75f, looks[next].Pop, s.Lit ? .55f * go : 0);
        void Panel((string Ground, string Ink, string Pop) look)
        {
            using var p = new SKPaint { IsAntialias = true, Color = Ink(look.Ground) };
            s.C.DrawRoundRect(box, s.H * .08f, s.H * .08f, p);
            float pad = box.Height * .13f, rail = box.Width * .2f, line = box.Height * .12f;
            p.Color = Ink(look.Ink);
            for (int i = 0; i < 3; i++) s.C.DrawRoundRect(SKRect.Create(box.Left + pad, box.Top + pad + i * line * 2.05f, rail, line * 1.35f), line * .5f, line * .5f, p);
            float x = box.Left + pad * 2 + rail, w = box.Right - pad - x;
            p.Color = Ink(look.Pop);
            s.C.DrawRoundRect(SKRect.Create(x, box.Top + pad, w, box.Height * .38f), line * .6f, line * .6f, p);
            p.Color = Ink(look.Ink).WithAlpha(170);
            s.C.DrawRoundRect(SKRect.Create(x, box.Top + box.Height * .62f, w * .8f, line * .8f), line * .4f, line * .4f, p);
            s.C.DrawRoundRect(SKRect.Create(x, box.Top + box.Height * .78f, w * .5f, line * .8f), line * .4f, line * .4f, p);
            p.Style = SKPaintStyle.Stroke;
            p.StrokeWidth = s.H * .022f;
            p.Color = Ink(look.Pop);
            s.C.DrawRoundRect(box, s.H * .08f, s.H * .08f, p);
        }
        Panel(looks[now]);
        if (!s.Lit || go <= 0) return;
        float lean = box.Height * .3f;
        using var wave = Line(box.Left - s.H, box.Top - 4, edge + lean, box.Top - 4, edge - lean, box.Bottom + 4, box.Left - s.H, box.Bottom + 4);
        s.C.Save();
        s.C.ClipPath(wave, SKClipOperation.Intersect, true);
        Panel(looks[next]);
        s.C.Restore();
        if (go >= 1) return;
        s.C.Save();
        s.C.ClipRect(box);
        using (var seam = Line(edge + lean, box.Top, edge - lean, box.Bottom)) Neon(s.C, seam, "#ffffff", s.H * .02f, 1 - go);
        s.C.Restore();
    }
}
