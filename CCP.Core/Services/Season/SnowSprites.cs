using System;
using SkiaSharp;

namespace ConditioningControlPanel.Services.Season
{
    /// <summary>
    /// The pre-rendered soft sprites the snow is drawn from (winter snow v2, owner 2026-12-01: "dense particles, not
    /// mockup snow"). One small Bgra8888 atlas built once; every sprite is kept at four sizes (8, 16, 32, 64 px) like a
    /// hand-made mip chain, so a flake is always drawn at a scale between 0.5 and 1 of its level. That is what keeps a
    /// tiny flake from shimmering as it crosses pixel boundaries (a 64 px sprite squeezed into 2 px samples a different
    /// part of the blob every frame). SKIA STRETCH TRAP: Bgra8888 premul, Low filtering, nothing big is stretched.
    /// </summary>
    internal static class SnowSprites
    {
        public const int Flake = 0, Clump0 = 1, Clump1 = 2, Clump2 = 3, Crystal0 = 4, Crystal1 = 5, Bokeh = 6,
                         Sparkle = 7, Chunk0 = 8, Chunk1 = 9, Puff = 10;
        private const int Rows = 11;
        private static readonly int[] Level = { 8, 16, 32, 64 };
        private static readonly int[] LevelX = { 1, 11, 29, 63 };
        private const int RowH = 66, AtlasW = 128;

        private static SKImage? _atlas;
        private static readonly SKRect[,] _rects = new SKRect[Rows, 4];
        private static readonly object Gate = new();

        public static SKImage Atlas
        {
            get
            {
                if (_atlas != null) return _atlas;
                lock (Gate) { _atlas ??= Build(); }
                return _atlas;
            }
        }

        /// <summary>The atlas rect of <paramref name="row"/> to draw at about <paramref name="px"/> device pixels wide,
        /// and the scale to draw it with (0.5 to 1, or below 0.5 only under the 8 px level).</summary>
        public static SKRect Pick(int row, float px, out float scale)
        {
            // The rects are filled by Build, and a batch picks before its first flush reads the atlas: build first,
            // or the first batch of a process queues empty rects and its sprites never draw.
            if (_atlas == null) _ = Atlas;
            int l = 0;
            while (l < 3 && Level[l] < px) l++;
            scale = px / Level[l];
            return _rects[row, l];
        }

        private static SKImage Build()
        {
            var info = new SKImageInfo(AtlasW, RowH * Rows, SKColorType.Bgra8888, SKAlphaType.Premul);
            using var bmp = new SKBitmap(info);
            using var cv = new SKCanvas(bmp);
            cv.Clear(SKColors.Transparent);
            var r = new Random(1201);
            using var master = new SKBitmap(new SKImageInfo(64, 64, SKColorType.Bgra8888, SKAlphaType.Premul));
            using var hi = new SKPaint { FilterQuality = SKFilterQuality.High, IsAntialias = true };
            for (int row = 0; row < Rows; row++)
            {
                using (var mc = new SKCanvas(master))
                {
                    mc.Clear(SKColors.Transparent);
                    DrawMaster(mc, row, r);
                    mc.Flush();
                }
                using var masterImg = SKImage.FromBitmap(master);
                for (int l = 0; l < 4; l++)
                {
                    int s = Level[l];
                    var dst = SKRect.Create(LevelX[l], row * RowH + 1, s, s);
                    // High filtering once at build (mipmapped), so the small levels are true averages of the master
                    cv.DrawImage(masterImg, dst, hi);
                    _rects[row, l] = dst;
                }
            }
            cv.Flush();
            return SKImage.FromBitmap(bmp);
        }

        private static SKShader Radial(float cx, float cy, float rad, SKColor[] cols, float[] pos) =>
            SKShader.CreateRadialGradient(new SKPoint(cx, cy), rad, cols, pos, SKShaderTileMode.Clamp);

        private static void SoftBlob(SKCanvas c, float x, float y, float rad, byte a, SKColor tint)
        {
            using var p = new SKPaint { IsAntialias = true };
            using var sh = Radial(x, y, rad,
                new[] { tint.WithAlpha(a), tint.WithAlpha((byte)(a * 0.75f)), tint.WithAlpha(0) }, new[] { 0f, 0.45f, 1f });
            p.Shader = sh;
            c.DrawCircle(x, y, rad, p);
        }

        private static void DrawMaster(SKCanvas c, int row, Random r)
        {
            var white = SKColors.White;
            switch (row)
            {
                case Flake:
                    SoftBlob(c, 32, 32, 30, 255, white);
                    SoftBlob(c, 32, 32, 16, 120, white);
                    break;
                case Clump0: case Clump1: case Clump2:
                {
                    int n = 5 + r.Next(3);
                    for (int i = 0; i < n; i++)
                    {
                        float a = (float)(r.NextDouble() * Math.PI * 2), d = (float)r.NextDouble() * 13;
                        SoftBlob(c, 32 + MathF.Cos(a) * d, 32 + MathF.Sin(a) * d, 9 + (float)r.NextDouble() * 9, 170, white);
                    }
                    SoftBlob(c, 32, 32, 14, 140, white);
                    break;
                }
                case Crystal0: case Crystal1:
                {
                    using var glow = new SKPaint { IsAntialias = true, Color = white.WithAlpha(90), MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, 5) };
                    c.DrawCircle(32, 32, 12, glow);
                    using var line = new SKPaint
                    {
                        IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeCap = SKStrokeCap.Round, Color = white.WithAlpha(235),
                        StrokeWidth = row == Crystal0 ? 3.2f : 2.6f, MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, 0.9f),
                    };
                    float R = 26, m = row == Crystal0 ? 0.5f : 0.62f, b = row == Crystal0 ? 9 : 7;
                    for (int k = 0; k < 6; k++)
                    {
                        float a = k * MathF.PI / 3, co = MathF.Cos(a), si = MathF.Sin(a);
                        c.DrawLine(32, 32, 32 + co * R, 32 + si * R, line);
                        float mx = 32 + co * R * m, my = 32 + si * R * m;
                        c.DrawLine(mx, my, mx + MathF.Cos(a + 0.85f) * b, my + MathF.Sin(a + 0.85f) * b, line);
                        c.DrawLine(mx, my, mx + MathF.Cos(a - 0.85f) * b, my + MathF.Sin(a - 0.85f) * b, line);
                    }
                    break;
                }
                case Bokeh:
                {
                    // out-of-focus close flake: flat soft disc with a faint brighter rim, the depth-of-field look
                    using var p = new SKPaint { IsAntialias = true };
                    using var sh = Radial(32, 32, 31,
                        new[] { white.WithAlpha(170), white.WithAlpha(150), white.WithAlpha(95), white.WithAlpha(30), white.WithAlpha(0) },
                        new[] { 0f, 0.4f, 0.65f, 0.85f, 1f });
                    p.Shader = sh;
                    c.DrawCircle(32, 32, 31, p);
                    break;
                }
                case Sparkle:
                {
                    SoftBlob(c, 32, 32, 12, 255, white);
                    using var p = new SKPaint { IsAntialias = true, Color = white, MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, 1.2f) };
                    c.DrawOval(32, 32, 30, 2.2f, p);
                    c.DrawOval(32, 32, 2.2f, 30, p);
                    p.Color = white.WithAlpha(150);
                    c.Save(); c.RotateDegrees(45, 32, 32);
                    c.DrawOval(32, 32, 14, 1.6f, p);
                    c.DrawOval(32, 32, 1.6f, 14, p);
                    c.Restore();
                    break;
                }
                case Chunk0: case Chunk1:
                {
                    // a packed lump: dense core, lavender shade on the lower right (the light is top left)
                    var shade = new SKColor(196, 210, 242);
                    int n = 6 + r.Next(3);
                    for (int i = 0; i < n; i++)
                    {
                        float a = (float)(r.NextDouble() * Math.PI * 2), d = (float)r.NextDouble() * 11;
                        SoftBlob(c, 34 + MathF.Cos(a) * d, 34 + MathF.Sin(a) * d, 12 + (float)r.NextDouble() * 6, 230, shade);
                    }
                    for (int i = 0; i < n; i++)
                    {
                        float a = (float)(r.NextDouble() * Math.PI * 2), d = (float)r.NextDouble() * 10;
                        SoftBlob(c, 30 + MathF.Cos(a) * d, 30 + MathF.Sin(a) * d, 10 + (float)r.NextDouble() * 6, 240, white);
                    }
                    break;
                }
                case Puff:
                {
                    using var p = new SKPaint { IsAntialias = true };
                    using var sh = Radial(32, 32, 31,
                        new[] { white.WithAlpha(255), white.WithAlpha(150), white.WithAlpha(45), white.WithAlpha(0) },
                        new[] { 0f, 0.35f, 0.7f, 1f });
                    p.Shader = sh;
                    c.DrawCircle(32, 32, 31, p);
                    break;
                }
            }
        }
    }

    /// <summary>
    /// A fixed-size batch for <see cref="SKCanvas.DrawAtlas(SKImage, SKRect[], SKRotationScaleMatrix[], SKColor[], SKBlendMode, SKPaint)"/>.
    /// SkiaSharp takes whole arrays, so the batch keeps arrays of exactly <see cref="Size"/> and pads the tail with
    /// zero-scale entries instead of allocating a fitted array every frame.
    /// </summary>
    internal sealed class SpriteBatch
    {
        public const int Size = 512;
        private readonly SKRect[] _tex = new SKRect[Size];
        private readonly SKRotationScaleMatrix[] _xf = new SKRotationScaleMatrix[Size];
        private readonly SKColor[] _col = new SKColor[Size];
        private int _n;
        private SKCanvas? _cv;
        private readonly SKPaint _paint = new() { FilterQuality = SKFilterQuality.Low, IsAntialias = false };
        /// <summary>Device pixels per layer DIP, read from the canvas at <see cref="Begin"/>.</summary>
        public float Ppd = 1;
        public int Drawn;

        public void Begin(SKCanvas cv) { _cv = cv; _n = 0; Ppd = Math.Max(0.05f, cv.TotalMatrix.ScaleX); }

        /// <summary>Queue one sprite centred at (x, y) layer DIP, <paramref name="sizeDip"/> wide, rotated, tinted.</summary>
        public void Add(int row, float x, float y, float sizeDip, float rot, SKColor col)
        {
            if (col.Alpha == 0 || sizeDip <= 0) return;
            float px = sizeDip * Ppd;
            // never draw below 1.6 device pixels: a smaller flake keeps its light by alpha instead (no sub-pixel shimmer)
            if (px < 1.6f) { col = col.WithAlpha((byte)(col.Alpha * (px / 1.6f) * (px / 1.6f))); px = 1.6f; if (col.Alpha == 0) return; }
            var tex = SnowSprites.Pick(row, px, out float s);
            float sDip = s / Ppd;
            float half = tex.Width * 0.5f;
            _tex[_n] = tex;
            _xf[_n] = SKRotationScaleMatrix.Create(sDip, rot, x, y, half, half);
            _col[_n] = col;
            Drawn++;
            if (++_n == Size) Flush();
        }

        public void Flush()
        {
            if (_n == 0 || _cv == null) return;
            for (int i = _n; i < Size; i++) { _xf[i] = default; _col[i] = SKColors.Transparent; _tex[i] = _tex[0]; }
            _cv.DrawAtlas(SnowSprites.Atlas, _tex, _xf, _col, SKBlendMode.Modulate, _paint);
            _n = 0;
        }
    }
}
