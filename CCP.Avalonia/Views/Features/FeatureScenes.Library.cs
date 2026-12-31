using System;
using SkiaSharp;

namespace ConditioningControlPanel.Avalonia.Views.Features;

// The three scenes of Library > Assets: your own folder deals its pictures out, the feed scrolls by, and both weave.
internal static partial class FeatureScenes
{
    private static SKPath FolderBack(float x, float y, float w, float h)
    {
        var p = new SKPath();
        float r = h * .14f;
        p.MoveTo(x, y + h);
        p.LineTo(x, y + r);
        p.QuadTo(x, y, x + r, y);
        p.LineTo(x + w * .34f, y);
        p.LineTo(x + w * .46f, y + h * .16f);
        p.LineTo(x + w - r, y + h * .16f);
        p.QuadTo(x + w, y + h * .16f, x + w, y + h * .16f + r);
        p.LineTo(x + w, y + h);
        p.Close();
        return p;
    }

    private static void FolderPane(Stage s, SKPath path, string from, string to, string line, float alpha)
    {
        var box = path.Bounds;
        using (var shade = SKShader.CreateLinearGradient(new SKPoint(box.Left, box.Top), new SKPoint(box.Left, box.Bottom), [Ink(from), Ink(to)], SKShaderTileMode.Clamp))
        using (var p = new SKPaint { Shader = shade, IsAntialias = true, Color = SKColors.White.WithAlpha((byte)(255 * alpha)) })
            s.C.DrawPath(path, p);
        Neon(s.C, path, line, s.H * .026f);
    }

    /// <summary>A folder on the left, its pictures leaving it one after another in a wide arc.</summary>
    private static void OwnMedia(Stage s)
    {
        float w = s.H * .8f, h = s.H * .56f, x = s.X + s.W * .06f, y = s.H * .36f, mouth = x + w * .5f;
        Glow(s.C, mouth, y + h * .3f, s.H * .7f, "#6f8dff", .55f);
        using (var back = FolderBack(x, y, w, h)) FolderPane(s, back, "#2b3f9c", "#1d2a6e", "#6f8dff", 1);
        int n = s.Row ? 4 : 6;
        float far = s.Right - mouth + s.H * .35f;
        void Leave(int i, float p, int picture, float high)
        {
            float go = p * p * (3 - 2 * p), up = MathF.Sin(MathF.Min(1, p * 1.18f) * MathF.PI);
            DrawCard(s, picture, mouth + far * go, y + h * .42f - up * s.H * high + p * p * s.H * .1f,
                s.H * (.24f + .3f * Clamp(p * 2.2f)), -.25f + .55f * p + (Rand(i) - .5f) * .2f, Clamp(p * 9) * Clamp((1 - p) * 7));
        }
        // The far ones first, so a new picture passes in front.
        float beat = s.Lit ? s.Fast / 1.35f : .55f;
        int first = (int)MathF.Floor(beat);
        for (int k = n - 1; k >= 0; k--)
        {
            int i = first - k;
            Leave(i, Clamp((beat - i) / n), (int)Mod(i, 5), .4f + .1f * Rand(i + 9));
        }
        float b = s.Burst(1f);
        if (b >= 0) for (int i = 0; i < 7; i++) Leave(i + 30, Clamp(b * (1.15f - .06f * i)), i, .2f + .09f * i);
        using var front = new SKPath();
        front.AddRoundRect(new SKRoundRect(new SKRect(x - s.H * .02f, y + h * .44f, x + w + s.H * .02f, y + h + s.H * .02f), s.H * .07f));
        FolderPane(s, front, "#4a63dd", "#2b3c9e", "#8fb0ff", 1);
        using var heart = HeartPath(x + w / 2, y + h * .74f, s.H * .085f);
        Neon(s.C, heart, "#5ff2ff", s.H * .022f);
    }

    /// <summary>Columns of pictures scrolling by, every column at its own pace.</summary>
    private static void Feed(Stage s)
    {
        float size = s.H * .5f, step = size * 1.2f;
        int cols = (int)MathF.Ceiling(s.W / step) + 1;
        for (int c = 0; c < cols; c++)
        {
            float pace = .2f + .13f * Rand(c + 4), run = (s.Lit ? s.Fast * pace : 0) + Rand(c) * 3;
            int first = (int)MathF.Floor(run);
            float x = s.Right - step * (c + .42f);
            for (int r = -1; r < 3; r++)
            {
                float y = (r + 1 - (run - first)) * size * 1.12f + size * .1f;
                DrawCard(s, (int)Mod(first + r + c * 2, 5), x, y, size, 0, 1);
            }
        }
        Pulse(s, s.X + s.W * .6f, s.H / 2, "#ffc08a");
    }

    /// <summary>Two strings of pictures going opposite ways, twined around each other.</summary>
    private static void Mixed(Stage s)
    {
        float t = s.Lit ? s.Fast : 1.1f, gap = s.H * .52f, span = s.W + gap * 2;
        int n = (int)MathF.Ceiling(span / gap);
        float whole = n * gap;
        void Pass(bool front)
        {
            for (int lane = 0; lane < 2; lane++)
            for (int i = 0; i < n; i++)
            {
                float along = Mod(i * gap + (lane == 0 ? 1 : -1) * t * s.H * .2f, whole);
                float turn = along / whole * Tau * 2 + lane * MathF.PI, depth = MathF.Cos(turn);
                if (depth >= 0 != front) continue;
                float x = s.X - gap + along, y = s.H * (.5f + .25f * MathF.Sin(turn));
                Glow(s.C, x, y, s.H * .32f, lane == 0 ? "#6f8dff" : "#ff8a3d", .3f + .25f * depth);
                DrawCard(s, lane == 0 ? 1 + i % 3 : i % 2 * 4, x, y, s.H * (.36f + .1f * depth), .12f * MathF.Sin(turn), .72f + .28f * depth);
            }
        }
        Pass(false);
        Pass(true);
        Pulse(s, s.X + s.W * .55f, s.H / 2, "#ffa6ee");
    }
}
