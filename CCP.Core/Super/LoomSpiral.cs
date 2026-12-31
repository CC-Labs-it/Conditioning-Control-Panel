namespace ConditioningControlPanel.SuperCore;

/// <summary>One weave of a Loom spiral (the Loom's schema v2 "layer").</summary>
public sealed class LoomLayer
{
    public int Arms = 4;
    public double Turns = 2, Duty = 0.5;
    /// <summary>0 log, 1 arch, 2 ribbon, 3 golden, 4 tunnel, 5 petal (the Loom's LOOM_STYLES order).</summary>
    public int Style;
    public int Direction = 1;
    /// <summary>1 to 6 threads, 0xRRGGBB.</summary>
    public uint[] Colors = { 0xff69b4 };
    public bool Gradient;
    public int SpeedMul = 1;
}

/// <summary>
/// A Loom spiral as numbers: what the Loom's dials hold (Resources/web/dtrh/shared/loomField.js,
/// schema v2), less the background, the hue drift and the centrepiece, which the Whirlpool does
/// not wear. No WPF, no Skia.
/// </summary>
public sealed class LoomSpec
{
    public LoomLayer Layer = new(), Layer2 = new();
    public bool Layer2On;
    public double Glow, PulseAmp, PulseCycles = 1, WobAmp, WobFreq = 2, WobCycles = 1;

    /// <summary>The Loom's own swatches.</summary>
    public static readonly uint[] Swatches = { 0xff69b4, 0xe56cc0, 0x8a5cff, 0x00e5ff, 0x39ff9d, 0xffd94d, 0xff6a2f, 0xffffff };

    private static double Snap(double v, double step) => Math.Round(v / step) * step;

    private static uint[] Threads(int count, Random rng)
    {
        var pool = (uint[])Swatches.Clone();
        for (int i = pool.Length - 1; i > 0; i--) { int j = rng.Next(i + 1); (pool[i], pool[j]) = (pool[j], pool[i]); }
        return pool[..Math.Clamp(count, 1, pool.Length)];
    }

    /// <summary>A random but tasteful spiral: the Loom's dice button (randomParams2), same odds.</summary>
    public static LoomSpec Random(Random rng)
    {
        var d = new LoomSpec();
        d.Layer.Arms = 1 + rng.Next(8);
        d.Layer.Turns = Math.Clamp(Snap(0.5 + rng.NextDouble() * 3.5, 0.25), 0.5, 6);
        d.Layer.Duty = Math.Clamp(Snap(0.3 + rng.NextDouble() * 0.4, 0.05), 0.2, 0.8);
        d.Layer.Style = rng.Next(6);
        d.Layer.Direction = rng.NextDouble() < 0.5 ? 1 : -1;
        d.Layer.Colors = Threads(1 + rng.Next(3), rng);
        d.Layer.Gradient = rng.NextDouble() < 0.35;
        d.Layer2On = rng.NextDouble() < 0.35;
        d.Layer2.Arms = 2 + rng.Next(5);
        d.Layer2.Turns = Math.Clamp(Snap(0.5 + rng.NextDouble() * 2.5, 0.25), 0.5, 6);
        d.Layer2.Colors = Threads(1, rng);
        d.Layer2.Direction = -d.Layer.Direction;
        d.Glow = rng.NextDouble() < 0.4 ? 0.3 + rng.NextDouble() * 0.5 : 0;
        if (rng.NextDouble() < 0.35) { d.PulseAmp = 0.05 + rng.NextDouble() * 0.12; d.PulseCycles = 1 + rng.Next(2); }
        if (rng.NextDouble() < 0.3) { d.WobAmp = 0.08 + rng.NextDouble() * 0.15; d.WobFreq = 2 + rng.Next(3); d.WobCycles = 1; }
        return d;
    }
}

/// <summary>
/// The Whirlpool's spiral over time: a Loom spiral that holds for a while and then melts into a
/// newly rolled one, or one pinned spiral that stays. Step it, then read <see cref="From"/>,
/// <see cref="To"/> and <see cref="Mix"/>.
/// </summary>
public sealed class LoomMorph
{
    /// <summary>How long a spiral holds before the next one, and how long the melt takes (s).</summary>
    public const double HoldSec = 18, MorphSec = 5, PinSec = 1.6;

    private readonly Random _rng;
    private double _age, _span = MorphSec;
    private bool _morphing;
    private LoomSpec? _pinned;

    /// <summary>Seconds a spiral holds before the next one rolls in, set from the player's
    /// "New spiral every" (<see cref="WhirlpoolOptions.ClampHold"/>). Unused while one is pinned.</summary>
    public double Hold { get; set; } = HoldSec;

    public LoomSpec From { get; private set; }
    public LoomSpec? To { get; private set; }
    /// <summary>0 = all <see cref="From"/>, 1 = all <see cref="To"/> (eased).</summary>
    public double Mix { get; private set; }

    public LoomMorph(Random rng) { _rng = rng; From = LoomSpec.Random(rng); }

    /// <summary>Pin one spiral (it melts in and stays), or null to go back to always new ones.</summary>
    public void Pin(LoomSpec? spec)
    {
        if (ReferenceEquals(spec, _pinned)) return;
        _pinned = spec;
        if (spec != null) Begin(spec, PinSec);
        else _age = double.PositiveInfinity;   // roll a new one on the next step
    }

    private void Begin(LoomSpec to, double span)
    {
        // A melt already under way is cut short at whichever end it is nearer to.
        if (_morphing && To != null && Mix >= 0.5) From = To;
        To = to; _morphing = true; _age = 0; _span = span; Mix = 0;
    }

    public void Step(double dt)
    {
        if (dt <= 0) return;
        _age += dt;
        if (_morphing)
        {
            double k = Math.Clamp(_age / _span, 0, 1);
            Mix = k * k * (3 - 2 * k);
            if (k >= 1) { From = To!; To = null; Mix = 0; _morphing = false; _age = 0; }
        }
        else if (_pinned == null && _age >= Hold) Begin(LoomSpec.Random(_rng), MorphSec);
    }
}

/// <summary>
/// The Loom's field shader on the CPU: one spiral into a small square of premultiplied RGBA,
/// see-through where the Loom would show its background. The maths is the shader's, line for
/// line (layerGlsl in loomField.js); r = 1 is the edge of the square's inscribed circle.
/// </summary>
public sealed class LoomSpiral
{
    private const double Tau = Math.PI * 2;
    public readonly int Size;
    /// <summary>How many cores share the work (rows are split between them). 1 = the calling thread
    /// only. Every pixel is worked out on its own, so the picture is the same for any count.</summary>
    public readonly int Threads;
    private readonly float[] _r, _th, _acc;
    private readonly float[] _t1 = new float[513], _t2 = new float[513];
    private const int Band = 16;   // rows per piece of work

    public LoomSpiral(int size, int threads = 1)
    {
        Size = Math.Max(16, size);
        Threads = Math.Max(1, threads);
        int n = Size * Size;
        _r = new float[n]; _th = new float[n]; _acc = new float[n * 4];
        double c = Size / 2.0;
        Rows((y0, y1) =>
        {
            for (int y = y0; y < y1; y++)
                for (int x = 0, i = y * Size; x < Size; x++, i++)
                {
                    double px = (x + 0.5 - c) / c, py = (y + 0.5 - c) / c;
                    _r[i] = (float)Math.Sqrt(px * px + py * py);
                    _th[i] = (float)Math.Atan2(py, px);
                }
        });
    }

    /// <summary>Run <paramref name="rows"/> over the picture in bands of rows, on <see cref="Threads"/> cores.</summary>
    private void Rows(Action<int, int> rows)
    {
        if (Threads <= 1) { rows(0, Size); return; }
        int bands = (Size + Band - 1) / Band;
        System.Threading.Tasks.Parallel.For(0, bands, new System.Threading.Tasks.ParallelOptions { MaxDegreeOfParallelism = Threads },
            b => rows(b * Band, Math.Min(Size, (b + 1) * Band)));
    }

    public void Clear() => Rows((y0, y1) => Array.Clear(_acc, y0 * Size * 4, (y1 - y0) * Size * 4));

    private static void StyleTable(float[] t, int style)
    {
        for (int k = 0; k <= 512; k++)
        {
            double rc = k / 512.0;
            t[k] = (float)(style switch
            {
                0 => Math.Pow(rc, 0.5714286),
                1 => rc,
                2 => 0.5 - Math.Sin(Math.Asin(1 - 2 * rc) / 3),
                _ => Math.Log(1 + rc * 6) / 1.9459101,
            });
        }
    }

    private const float TauF = MathF.PI * 2f;
    private const float InvTauF = 1f / TauF;
    private static int FastFloor(float v) { int i = (int)v; return v < i ? i - 1 : i; }
    private static float FracF(float v) => v - FastFloor(v);
    private static float SmoothF(float a, float b, float x)
    {
        if (b <= a) return x < a ? 0f : 1f;
        float t = Math.Clamp((x - a) / (b - a), 0f, 1f);
        return t * t * (3f - 2f * t);
    }

    private readonly float[] _c1R = new float[8], _c1G = new float[8], _c1B = new float[8];
    private readonly float[] _c2R = new float[8], _c2G = new float[8], _c2B = new float[8];

    private static int UnpackColors(uint[] colors, float[] rs, float[] gs, float[] bs)
    {
        int n = Math.Min(Math.Max(1, colors.Length), rs.Length);
        for (int i = 0; i < n; i++)
        {
            uint c = colors[i];
            rs[i] = ((c >> 16) & 255) / 255f; gs[i] = ((c >> 8) & 255) / 255f; bs[i] = (c & 255) / 255f;
        }
        return n;
    }

    private static float LayerAtFast(LoomLayer l, float[] table, float[] rs, float[] gs, float[] bs, int count,
        float r, float th, float wob, float rot, float glow, float glowK, float px,
        out float cr, out float cg, out float cb)
    {
        float rc = r < 0f ? 0f : r > 1f ? 1f : r;
        float t = table[(int)(rc * 512f)];
        int arms = l.Arms > 1 ? l.Arms : 1;
        float duty = (float)l.Duty, turns = (float)l.Turns, cov;
        if (l.Style < 4)
        {
            float a = th - rot - TauF * turns * t + wob;
            float qf = FracF(a * InvTauF), pos = qf * arms;
            int armIdx = FastFloor(pos);
            float s = pos - armIdx;
            float aa = MathF.Min(px * arms / (TauF * MathF.Max(rc, 0.02f)), 0.45f);
            cov = SmoothF(0f, aa, s) * (1f - SmoothF(duty, duty + aa, s));
            if (glow > 0.001f)
            {
                float halo = MathF.Exp(-MathF.Max(0f, s - duty) * glowK) + MathF.Exp(-(1f - s) * glowK);
                cov = MathF.Min(1f, cov + glow * 0.55f * halo * (1f - cov));
            }
            if (!l.Gradient)
            {
                int ci = (armIdx % count + count) % count;
                cr = rs[ci]; cg = gs[ci]; cb = bs[ci];
            }
            else
            {
                float gp = FracF(qf * arms / count) * count;
                int i0 = (int)MathF.Floor(gp); float f = gp - i0;
                int c0 = (i0 % count + count) % count, c1 = ((i0 + 1) % count + count) % count;
                cr = rs[c0] + (rs[c1] - rs[c0]) * f; cg = gs[c0] + (gs[c1] - gs[c0]) * f; cb = bs[c0] + (bs[c1] - bs[c0]) * f;
            }
        }
        else if (l.Style == 4)
        {
            float shift = rot * arms * InvTauF;
            float helix = MathF.Floor((turns - 0.5f) / count + 0.5f) * count;
            float pos = t * arms - shift + helix * th * InvTauF + wob * 0.5f;
            float s = FracF(pos);
            float aa = MathF.Min(px * arms * 1.5f, 0.45f);
            cov = SmoothF(0f, aa, s) * (1f - SmoothF(duty, duty + aa, s));
            if (glow > 0.001f)
            {
                float halo = MathF.Exp(-MathF.Max(0f, s - duty) * glowK) + MathF.Exp(-(1f - s) * glowK);
                cov = MathF.Min(1f, cov + glow * 0.55f * halo * (1f - cov));
            }
            if (!l.Gradient)
            {
                int ci = ((int)MathF.Floor(pos) % count + count) % count;
                cr = rs[ci]; cg = gs[ci]; cb = bs[ci];
            }
            else
            {
                float gp = FracF(pos / count) * count;
                int i0 = (int)MathF.Floor(gp); float f = gp - i0;
                int c0 = (i0 % count + count) % count, c1 = ((i0 + 1) % count + count) % count;
                cr = rs[c0] + (rs[c1] - rs[c0]) * f; cg = gs[c0] + (gs[c1] - gs[c0]) * f; cb = bs[c0] + (bs[c1] - bs[c0]) * f;
            }
        }
        else
        {
            float a = th - rot - TauF * turns * t * 0.35f + wob;
            float m = 0.5f + 0.5f * MathF.Cos(a * arms);
            float aa = MathF.Min(px * arms * 2f, 0.45f), thr = 1f - duty;
            cov = SmoothF(thr - aa, thr + aa, m) * SmoothF(0.03f, 0.18f, rc) * (1f - SmoothF(0.85f, 1f, rc));
            if (glow > 0.001f)
            {
                float halo = SmoothF(thr - 0.35f * glow - aa, thr, m);
                cov = MathF.Min(1f, cov + glow * 0.5f * halo * (1f - cov));
            }
            if (!l.Gradient)
            {
                int ci = (FastFloor(FracF(a * InvTauF) * arms + 0.5f) % count + count) % count;
                cr = rs[ci]; cg = gs[ci]; cb = bs[ci];
            }
            else
            {
                float gp = FracF(a * InvTauF * arms / count) * count;
                int i0 = FastFloor(gp); float f = gp - i0;
                int c0 = (i0 % count + count) % count, c1 = ((i0 + 1) % count + count) % count;
                cr = rs[c0] + (rs[c1] - rs[c0]) * f; cg = gs[c0] + (gs[c1] - gs[c0]) * f; cb = bs[c0] + (bs[c1] - bs[c0]) * f;
            }
        }
        return cov;
    }

    // The turn grows for hours: reduce it in double before the float draw. Tau * colour count keeps style 4's bands exact.
    private static float Wrap(double a, int count) { double p = Tau * Math.Max(1, count); return (float)(a - Math.Floor(a / p) * p); }

    public void Add(LoomSpec q, double turn, double phase, double weight)
    {
        if (weight <= 0.002) return;
        StyleTable(_t1, q.Layer.Style);
        int c1 = UnpackColors(q.Layer.Colors, _c1R, _c1G, _c1B);
        int c2 = 0;
        if (q.Layer2On) { StyleTable(_t2, q.Layer2.Style); c2 = UnpackColors(q.Layer2.Colors, _c2R, _c2G, _c2B); }
        float px = 2f / Size;
        float invZoom = 1f / (float)(1 + q.PulseAmp * Math.Sin(Tau * phase * q.PulseCycles));
        float rot1 = Wrap(q.Layer.Direction * turn * q.Layer.SpeedMul, c1);
        float rot2 = Wrap(q.Layer2.Direction * turn * q.Layer2.SpeedMul, c2);
        float w = (float)weight, glow = (float)q.Glow, glowK = 14f - 10f * glow;
        bool hasWob = q.WobAmp > 0.001;
        float wobAmp = (float)q.WobAmp, wobFreq = (float)(Tau * q.WobFreq), wobPhase = (float)(Tau * phase * q.WobCycles);
        bool l2On = q.Layer2On;
        var rArr = _r; var thArr = _th; var acc = _acc;
        // Bands of rows, on Threads cores (7.4.6, #1814): every pixel is worked out on its own, so the
        // picture is the same for any thread count.
        Rows((y0, y1) =>
        {
            for (int i = y0 * Size, j = i * 4, end = y1 * Size; i < end; i++, j += 4)
            {
                float r = rArr[i] * invZoom;
                if (r >= 1f) continue;
                float th = thArr[i];
                float wob = hasWob ? wobAmp * MathF.Sin(wobFreq * r + wobPhase) : 0f;
                float a = LayerAtFast(q.Layer, _t1, _c1R, _c1G, _c1B, c1, r, th, wob, rot1, glow, glowK, px, out float cr, out float cg, out float cb);
                float pr = cr * a, pg = cg * a, pb = cb * a, pa = a;
                if (l2On)
                {
                    float a2 = LayerAtFast(q.Layer2, _t2, _c2R, _c2G, _c2B, c2, r, th, wob, rot2, glow, glowK, px, out float r2, out float g2, out float b2) * 0.85f;
                    float invA2 = 1f - a2;
                    pr = pr * invA2 + r2 * a2; pg = pg * invA2 + g2 * a2; pb = pb * invA2 + b2 * a2; pa = pa * invA2 + a2;
                }
                acc[j] += pr * w; acc[j + 1] += pg * w; acc[j + 2] += pb * w; acc[j + 3] += pa * w;
            }
        });
    }

    /// <summary>Fused copy: writes premultiplied BGRA bytes multiplied by <paramref name="rimFade"/> in one pass.</summary>
    public void CopyToBgraPremul(byte[] bgra, byte[] rimFade)
    {
        var acc = _acc;
        int pixels = Math.Min(rimFade.Length, Math.Min(bgra.Length, acc.Length) / 4);
        for (int c = 0, q = 0; c < pixels; c++, q += 4)
        {
            int f = rimFade[c];
            if (f == 0) { bgra[q] = 0; bgra[q + 1] = 0; bgra[q + 2] = 0; bgra[q + 3] = 0; continue; }
            float scale = f == 255 ? 255f : (float)f;
            bgra[q] = (byte)(Math.Clamp(acc[q + 2], 0f, 1f) * scale + 0.5f);
            bgra[q + 1] = (byte)(Math.Clamp(acc[q + 1], 0f, 1f) * scale + 0.5f);
            bgra[q + 2] = (byte)(Math.Clamp(acc[q], 0f, 1f) * scale + 0.5f);
            bgra[q + 3] = (byte)(Math.Clamp(acc[q + 3], 0f, 1f) * scale + 0.5f);
        }
    }

    /// <summary>Write the picture as premultiplied BGRA bytes (the compositor's cheap stretch format), each
    /// pixel scaled by <paramref name="fade"/> (one byte a pixel, 255 = as drawn; null = none). Gives the
    /// same bytes as <see cref="CopyTo"/>, then the fade (<c>v * f / 255</c>), then a red/blue swap.</summary>
    public void CopyToBgra(byte[] bgra, byte[]? fade)
    {
        int n = Math.Min(bgra.Length, _acc.Length) / 4;
        Rows((y0, y1) =>
        {
            for (int c = y0 * Size, q = c * 4, end = Math.Min(n, y1 * Size); c < end; c++, q += 4)
            {
                int f = fade == null ? 255 : fade[c];
                byte r = (byte)(Math.Clamp(_acc[q], 0f, 1f) * 255f + 0.5f), g = (byte)(Math.Clamp(_acc[q + 1], 0f, 1f) * 255f + 0.5f);
                byte b = (byte)(Math.Clamp(_acc[q + 2], 0f, 1f) * 255f + 0.5f), a = (byte)(Math.Clamp(_acc[q + 3], 0f, 1f) * 255f + 0.5f);
                if (f != 255) { r = (byte)(r * f / 255); g = (byte)(g * f / 255); b = (byte)(b * f / 255); a = (byte)(a * f / 255); }
                bgra[q] = b; bgra[q + 1] = g; bgra[q + 2] = r; bgra[q + 3] = a;
            }
        });
    }

    /// <summary>Write the picture as premultiplied RGBA bytes (Size x Size x 4).</summary>
    public void CopyTo(byte[] rgba)
    {
        int n = Math.Min(rgba.Length, _acc.Length);
        for (int i = 0; i < n; i++) rgba[i] = (byte)(Math.Clamp(_acc[i], 0f, 1f) * 255f + 0.5f);
    }

    /// <summary>Write the picture as premultiplied BGRA bytes (the compositor's cheap stretch format), laid over
    /// an opaque <paramref name="groundRgb"/> so the result has no see-through pixels.</summary>
    public void CopyToBgraOver(byte[] bgra, uint groundRgb)
    {
        float gr = ((groundRgb >> 16) & 255) / 255f, gg = ((groundRgb >> 8) & 255) / 255f, gb = (groundRgb & 255) / 255f;
        int n = Math.Min(bgra.Length, _acc.Length);
        for (int i = 0; i + 3 < n; i += 4)
        {
            float a = Math.Clamp(_acc[i + 3], 0f, 1f), k = 1 - a;
            bgra[i] = (byte)(Math.Clamp(_acc[i + 2] + gb * k, 0f, 1f) * 255f + 0.5f);
            bgra[i + 1] = (byte)(Math.Clamp(_acc[i + 1] + gg * k, 0f, 1f) * 255f + 0.5f);
            bgra[i + 2] = (byte)(Math.Clamp(_acc[i] + gr * k, 0f, 1f) * 255f + 0.5f);
            bgra[i + 3] = 255;
        }
    }

    /// <summary>Coverage 0..1 at a pixel of the picture (tests).</summary>
    public double AlphaAt(int x, int y) => _acc[(y * Size + x) * 4 + 3];
}
