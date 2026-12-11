using System;
using ConditioningControlPanel.SuperCore;
using SkiaSharp;

namespace ConditioningControlPanel.Services.Super.Draw;

/// <summary>
/// Draws the <see cref="Whirlpool"/>: a soft glow and three spiral arms that thin and fade toward
/// the rim, so the pool has no hard edge. Skia only, no WPF and no App: the Avalonia head can take
/// this file as it is.
/// </summary>
public sealed class WhirlpoolDraw : IDisposable
{
    private const int Arms = 3;
    private readonly SKPaint _arm = new() { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeCap = SKStrokeCap.Round, StrokeJoin = SKStrokeJoin.Round };
    private readonly SKPath _path = new();
    private SKShader? _armShader;
    private readonly SKPaint _glow = new() { IsAntialias = false };
    private SKShader? _glowShader;
    private float _glowR; private int _glowKey;

    /// <summary><paramref name="strength"/> 0..1 is the base spiral's own opacity setting.</summary>
    /// <summary><paramref name="from"/> = the Loom spiral the pool wears (round, soft at the rim), melting
    /// into <paramref name="to"/> by <paramref name="mix"/>; with none, the three drawn arms stand in.
    /// <paramref name="phase"/> runs the spiral's pulse and wobble.</summary>
    /// <summary><paramref name="alpha"/> 0..1 fades the whole pool (a head's Gentle visuals fade in).</summary>
    public void Draw(SKCanvas canvas, Whirlpool p, double strength, LoomSpec? from = null, LoomSpec? to = null, double mix = 0, double phase = 0, double alpha = 1)
    {
        if (p.Size <= 0.004) return;
        double e = p.Eased;
        float r = (float)p.Radius, cx = (float)p.X, cy = (float)p.Y, dip = (float)p.Dip;
        // Pink when small, warming toward amber as it grows.
        float hue = (float)(330 + (384 - 330) * e) % 360;
        float master = (float)Math.Clamp(0.35 + 0.65 * strength, 0, 1) * (float)Math.Min(1, p.Size / 0.08) * (float)Math.Clamp(alpha, 0, 1);

        int key = (int)(hue * 4) ^ ((int)(e * 64) << 12);
        bool rebuilt = _glowShader == null || Math.Abs(_glowR - r) > 1.5f || key != _glowKey;
        if (rebuilt)
        {
            _glowShader?.Dispose();
            var core = SKColor.FromHsl(hue, 100, 80).WithAlpha((byte)(255 * (0.22 + 0.4 * e)));
            var mid = SKColor.FromHsl(hue, 90, 60).WithAlpha((byte)(255 * (0.08 + 0.14 * e)));
            _glowShader = SKShader.CreateRadialGradient(new SKPoint(0, 0), r,
                new[] { core, mid, SKColors.Transparent }, new[] { 0f, 0.28f, 1f }, SKShaderTileMode.Clamp);
            _glowR = r; _glowKey = key;
        }
        canvas.Save();
        canvas.Translate(cx, cy);
        _glow.Shader = _glowShader;
        _glow.Color = SKColors.White.WithAlpha((byte)(255 * master));
        canvas.DrawCircle(0, 0, r, _glow);

        if (from != null)
        {
            // Worked out near the size it shows at (#1814: a fixed 320 px picture stretched up to 8.5x
            // looked soft), in steps so a growing pool does not rebuild it every frame.
            var m = canvas.TotalMatrix;
            int size = Sizer.Pick(2 * r * Math.Sqrt(m.ScaleX * m.ScaleX + m.SkewY * m.SkewY));
            if (_loom == null || _loom.Size != size) Resize(size);
            double k = to == null ? 0 : Math.Clamp(mix, 0, 1);
            // The same picture is asked for once per monitor and again on every present another layer
            // causes: work it out only when what goes into it has moved, and keep an immutable SKImage
            // so Skia caches the GPU texture instead of re-uploading a mutable SKBitmap every frame.
            var made = (from, to, k, p.Angle, phase);
            if (_loomImg == null || !_loomMade.HasValue || !_loomMade.Value.Equals(made))
            {
                _loomMade = made;
                long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
                _loom!.Clear();
                _loom.Add(from, p.Angle, phase, 1 - k);
                if (to != null) _loom.Add(to, p.Angle, phase, k);
                // The rim fade goes into the pixels, so the picture needs no offscreen layer to fade out,
                // and the bytes come out as Bgra8888 for the compositor's fast stretch (split over cores).
                _loom.CopyToBgra(_loomPx!, _rim);
                _loomImg?.Dispose();
                _loomImg = SKImage.FromPixelCopy(new SKImageInfo(_loom.Size, _loom.Size, SKColorType.Bgra8888, SKAlphaType.Premul), _loomPx!, _loom.Size * 4);
                // The first picture at a new size carries one-off costs (JIT, first touch): not counted.
                if (_timeNext) Sizer.Note(System.Diagnostics.Stopwatch.GetElapsedTime(t0).TotalMilliseconds);
                _timeNext = true;
            }
            DrawPicture(canvas, _loomImg, r, master, (float)e);
            canvas.Restore();
            return;
        }

        // Each arm is ONE stroked path (no joints to show), and one radial shader fades all three
        // from full strength at 45% of the reach to nothing at the rim: a soft edge, no circle.
        double turns = p.Turns, pitch = r / (turns * 2 * Math.PI), end = turns * 2 * Math.PI;
        const double step = 0.05;
        _path.Rewind();
        for (int arm = 0; arm < Arms; arm++)
        {
            double off = arm * 2 * Math.PI / Arms - p.Angle;
            bool first = true;
            for (double th = 0.3; th < end; th += step)
            {
                // Not a ruler-drawn spiral: each arm strays a little and keeps morphing.
                double rr = pitch * th, a = th + off + Whirlpool.Wobble(rr / r, th + off, p.Angle);
                rr *= 1 + 0.07 * (rr / r) * Math.Sin(2 * a + p.Angle * 0.29);   // and breathes in and out a little
                float qx = (float)(Math.Cos(a) * rr), qy = (float)(Math.Sin(a) * rr);
                if (first) { _path.MoveTo(qx, qy); first = false; } else _path.LineTo(qx, qy);
            }
        }
        if (_armShader == null || rebuilt)
        {
            _armShader?.Dispose();
            var full = SKColor.FromHsl(hue, 92, 70).WithAlpha((byte)(255 * (0.4 + 0.5 * e)));
            _armShader = SKShader.CreateRadialGradient(new SKPoint(0, 0), r,
                new[] { full, full, full.WithAlpha((byte)(full.Alpha * 0.45f)), SKColors.Transparent },
                new[] { 0f, 0.45f, 0.72f, 1f }, SKShaderTileMode.Clamp);
        }
        _arm.Shader = _armShader;
        _arm.Color = SKColors.White.WithAlpha((byte)(255 * master));
        // A wide faint pass first, so the line has a soft shoulder instead of a hard edge.
        float width = (float)(5 + 13 * e) * dip;
        _arm.Color = SKColors.White.WithAlpha((byte)(255 * master * 0.28f));
        _arm.StrokeWidth = width * 2.6f;
        canvas.DrawPath(_path, _arm);
        _arm.Color = SKColors.White.WithAlpha((byte)(255 * master));
        _arm.StrokeWidth = width;
        canvas.DrawPath(_path, _arm);
        canvas.Restore();
    }

    /// <summary>Picks the size of the worked-out Loom picture and caps it on a PC that cannot keep up.</summary>
    public LoomSizer Sizer { get; } = new(Environment.ProcessorCount);
    private LoomSpiral? _loom;
    private SKImage? _loomImg;
    private byte[]? _loomPx, _rim;
    private bool _timeNext;
    private (LoomSpec From, LoomSpec? To, double Mix, double Angle, double Phase)? _loomMade;
    private readonly SKPaint _pic = new() { IsAntialias = true, FilterQuality = SKFilterQuality.Low };

    private void Resize(int size)
    {
        _loom = new LoomSpiral(size, LoomSizer.Threads);
        _loomImg?.Dispose(); _loomImg = null;
        _loomPx = new byte[size * size * 4];
        _rim = MakeRimFade(size);
        _loomMade = null; _timeNext = false;
    }

    // The disc's fade over its outer part, per pixel of the picture: full to 55% of the reach,
    // 120/255 at 80%, nothing at the rim.
    internal static byte[] MakeRimFade(int size)
    {
        var a = new byte[size * size];
        double half = size / 2.0;
        for (int y = 0, i = 0; y < size; y++)
            for (int x = 0; x < size; x++, i++)
            {
                double dx = (x + 0.5 - half) / half, dy = (y + 0.5 - half) / half, t = Math.Sqrt(dx * dx + dy * dy);
                double v = t <= 0.55 ? 1 : t <= 0.8 ? 1 + (120 / 255.0 - 1) * (t - 0.55) / 0.25 : t < 1 ? 120 / 255.0 * (1 - (t - 0.8) / 0.2) : 0;
                a[i] = (byte)Math.Round(v * 255);
            }
        return a;
    }

    /// <summary>The picture as a disc that fades out over its outer part (the fade is already in its
    /// pixels). The canvas is already centred on the pool.</summary>
    private void DrawPicture(SKCanvas canvas, SKImage picture, float r, float master, float e)
    {
        _pic.Color = SKColors.White.WithAlpha((byte)(255 * master * (0.55f + 0.45f * e)));
        canvas.DrawImage(picture, new SKRect(-r, -r, r, r), _pic);
    }

    public void Dispose()
    {
        _pic.Dispose();
        _loomImg?.Dispose(); _loomImg = null;
        _glowShader?.Dispose(); _glowShader = null;
        _armShader?.Dispose(); _armShader = null;
        _arm.Dispose(); _glow.Dispose(); _path.Dispose();
    }
}

/// <summary>
/// The size the Whirlpool works its Loom spiral out at: the step nearest the pool's size on screen,
/// never above a cap. The cap starts from the core count and drops one step for good when the
/// picture keeps taking longer than <see cref="BudgetMs"/>, so a weak PC settles on a softer
/// spiral instead of stuttering.
/// </summary>
public sealed class LoomSizer
{
    public static readonly int[] Steps = { 320, 640, 960, 1280 };
    /// <summary>Most a picture may take: the pool redraws 30 times a second (33 ms) and the
    /// compositor records on the UI thread, so half a frame.</summary>
    public const double BudgetMs = 16;
    /// <summary>Pictures in a row over the budget before the cap drops (one slow frame is not a weak PC).</summary>
    public const int OverToDrop = 3;
    /// <summary>Asks in a row for a smaller step before it shrinks (about a second at 30 fps), so a
    /// pool that hovers at a step edge, or spans two monitors, does not rebuild back and forth.</summary>
    public const int LowToShrink = 30;
    /// <summary>Cores the work is split over: all but one, so the rest of the PC keeps one free.</summary>
    public static readonly int Threads = Math.Max(1, Environment.ProcessorCount - 1);

    private int _cap, _at, _over, _low;

    public LoomSizer(int cores) => _cap = cores <= 4 ? 1 : cores <= 8 ? 2 : Steps.Length - 1;

    public int Cap => Steps[_cap];
    public int Size => Steps[_at];

    /// <summary>The step for a pool <paramref name="diameterPx"/> wide on screen, under the cap.</summary>
    public int Pick(double diameterPx)
    {
        int want = 0;
        while (want < _cap && Steps[want] < diameterPx * 0.9) want++;
        if (want > _at) { _at = want; _low = 0; }
        else if (want < _at) { if (++_low >= LowToShrink) { _at = want; _low = 0; } }
        else _low = 0;
        return Size;
    }

    /// <summary>How long the last picture took.</summary>
    public void Note(double ms)
    {
        if (ms <= BudgetMs) { _over = 0; return; }
        if (++_over < OverToDrop || _at == 0) return;
        _over = 0;
        _cap = _at - 1;
        _at = _cap;
    }
}
