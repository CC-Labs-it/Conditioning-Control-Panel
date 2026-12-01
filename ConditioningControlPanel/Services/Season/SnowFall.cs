using System;
using System.Collections.Generic;

namespace ConditioningControlPanel.Services.Season
{
    /// <summary>One falling flake. Layer 0 = far dust (never lands), 1 = flakes that land on edges, 2 = soft close ones.</summary>
    internal sealed class SnowFlake
    {
        public int Layer;
        public float X, Y, R, Vy, Wf, A, Ph, Sw, Fq, Rot, Spin;
        public bool Land, Xtal;
    }

    /// <summary>
    /// The falling half of the winter layer (mockup xmas/index.src.html: "three layers, patchy density, gusts").
    /// Pure state and maths, no WPF and no Skia, so the owner's "too homogeneous" rule is held here: spawn x is drawn
    /// through a slow moving noise field (patches), and gusts arrive every 5 to 12 s, push every layer sideways and
    /// raise <see cref="SeasonCues.Gust"/>. Units are layer DIP; speeds are per 1/60 s like the mockup (scaled by k).
    /// </summary>
    internal sealed class SnowFall
    {
        private const float P = SnowLedge.P;
        public readonly List<SnowFlake> Flakes = new();
        public readonly List<SnowChunk> Chunks = new();
        public const int ChunkCap = 600;

        private readonly Random _r;
        private readonly float _seed;
        private bool _started;

        // gust state (mockup G)
        public float GustV;
        private float _gustTarget;
        private double _gustUntil, _gustNext = 5;

        public SnowFall(Random r)
        {
            _r = r;
            _seed = (float)(r.NextDouble() * 100);
        }

        /// <summary>How many flakes a window of this size carries (mockup: 150 per 2.2 MP of 125 % screenshot).</summary>
        public static int WantFor(double w, double h) => (int)Math.Round(150 * (w / P) * (h / P) / 2.2e6);

        private float SpawnX(float w, double now)
        {
            for (int k = 0; k < 8; k++)
            {
                float x = (float)_r.NextDouble() * w;
                float xs = x / P;
                double n = 0.5 + 0.5 * Math.Sin(xs * 0.0042 + now * 0.11 + _seed) * Math.Sin(xs * 0.0017 - now * 0.05 + _seed * 2);
                if (_r.NextDouble() < 0.12 + 0.88 * n * n) return x;
            }
            return (float)_r.NextDouble() * w;
        }

        private SnowFlake NewFlake(float w, float h, bool top, double now)
        {
            double u = _r.NextDouble();
            SnowFlake f;
            if (u < 0.5) f = new SnowFlake { Layer = 0, R = R(0.5f, 1.1f), Vy = R(0.18f, 0.42f), Wf = 1.7f, A = R(0.25f, 0.45f) };
            else if (u < 0.965)
            {
                float r = 1.2f + MathF.Pow((float)_r.NextDouble(), 1.8f) * 1.9f;
                f = new SnowFlake
                {
                    Layer = 1, R = r, Vy = 0.4f + r * 0.24f + R(-0.1f, 0.15f), Wf = 1, A = R(0.75f, 0.95f), Land = true,
                    Xtal = r > 2.2f && _r.NextDouble() < 0.55, Rot = (float)(_r.NextDouble() * 6.28), Spin = R(-0.03f, 0.03f),
                };
            }
            else f = new SnowFlake { Layer = 2, R = R(5, 9), Vy = R(1.5f, 2.6f), Wf = 0.55f, A = R(0.22f, 0.42f) };
            f.R *= P; f.Vy *= P;
            f.X = SpawnX(w, now);
            f.Y = top ? -10 * P - (float)_r.NextDouble() * 120 * P : (float)_r.NextDouble() * h;
            f.Ph = (float)(_r.NextDouble() * 6.28); f.Sw = R(0.15f, 0.7f) * P; f.Fq = R(0.012f, 0.035f);
            return f;
        }

        private float R(float a, float b) => SnowLedge.Rnd(_r, a, b);

        /// <summary>
        /// One step. <paramref name="falling"/> false = no new flakes (the ones in the air fall out: the fade-out).
        /// <paramref name="ledges"/> catch landing flakes. Mouse pushes flakes aside when inside.
        /// </summary>
        public void Step(double now, float dt, float w, float h, bool falling, bool calm, IReadOnlyList<SnowLedge> ledges,
                         bool mouseInside, float mx, float my)
        {
            float k = dt * 60f;

            // gusts
            if (falling && now > _gustNext)
            {
                _gustTarget = (_r.NextDouble() < 0.5 ? -1 : 1) * R(1.2f, 3f) * P;
                _gustUntil = now + R(1.4f, 3.2f);
                _gustNext = _gustUntil + R(5, 12);
                try { SeasonCues.RaiseGust(Math.Abs(_gustTarget) / (3f * P)); } catch { }
            }
            if (now > _gustUntil || !falling) _gustTarget = 0;
            GustV += (_gustTarget - GustV) * Math.Min(1f, dt * 1.3f);
            float gAbs = Math.Abs(GustV) / P;

            int want = WantFor(w, h);
            if (falling) while (Flakes.Count < want) Flakes.Add(NewFlake(w, h, _started, now));
            _started = true;

            float baseWind = (float)(Math.Sin(now * 0.21) * 0.22 + Math.Sin(now * 0.067) * 0.15) * P;
            float push = 95 * P;
            for (int i = Flakes.Count - 1; i >= 0; i--)
            {
                var f = Flakes[i]; float py = f.Y;
                f.Ph += f.Fq * k;
                float wind = (baseWind + GustV * (0.55f + 0.45f * MathF.Sin(f.Y / P * 0.006f + (float)now * 1.3f))) * f.Wf;
                f.X += (MathF.Sin(f.Ph) * f.Sw + wind) * k;
                f.Y += f.Vy * k * (1 + gAbs * 0.08f);
                if (f.Xtal) f.Rot += f.Spin * k * (1 + gAbs);
                if (mouseInside && f.Layer < 2)
                {
                    float dx = f.X - mx, dy = f.Y - my, d = MathF.Sqrt(dx * dx + dy * dy);
                    if (d < push && d > 0) { float p = (push - d) / push * 2.4f * P * k; f.X += dx / d * p; f.Y += dy / d * p * 0.5f; }
                }
                if (f.X < -40) f.X += w + 80; else if (f.X > w + 40) f.X -= w + 80;
                bool gone = f.Y > h + 12;
                if (!gone && f.Land)
                {
                    for (int li = 0; li < ledges.Count; li++)
                    {
                        var l = ledges[li];
                        if (!l.Shown || l.Occluded) continue;
                        if (f.X > l.X0 + 1 && f.X < l.X1 - 1 && f.X >= l.Clip.Left && f.X <= l.Clip.Right)
                        {
                            int c = Math.Clamp((int)((f.X - l.X0) / SnowLedge.Cell), 0, l.N - 1);
                            float s = l.Y - l.H[c];
                            if (py < s && f.Y >= s && py > l.Y - 60 * P) { l.Deposit(c, f.R * 0.9f); gone = true; break; }
                        }
                    }
                }
                if (gone)
                {
                    if (falling && Flakes.Count <= want) Flakes[i] = NewFlake(w, h, true, now);
                    else Flakes.RemoveAt(i);
                }
            }

            for (int i = Chunks.Count - 1; i >= 0; i--)
            {
                var c = Chunks[i];
                c.Vy += 0.17f * P * k; c.X += (c.Vx + GustV * 0.3f) * k; c.Y += c.Vy * k; c.A -= 0.007f * k;
                if (c.A <= 0 || c.Y > h + 10) Chunks.RemoveAt(i);
            }
        }

        public void Clear() { Flakes.Clear(); Chunks.Clear(); GustV = 0; _gustTarget = 0; }
    }
}
