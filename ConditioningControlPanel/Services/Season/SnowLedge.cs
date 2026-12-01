using System;
using System.Collections.Generic;
using System.Windows;
using SkiaSharp;

namespace ConditioningControlPanel.Services.Season
{
    /// <summary>
    /// Settled snow on one top edge (winter brief lane 1, handoff-1201/WINTER-BRIEF.md): a 1D height map that flakes
    /// melt into, that slumps toward its neighbours, and that a hover or a click knocks off.
    /// <para>
    /// Snow v2 (owner 2026-12-01, "the snow was flickering"): the profile keeps its cell count while the element is
    /// within a quarter of the width it was made at, and the cells are spread over whatever width the element has now.
    /// The first cut resampled the profile AND re-rolled the drips with a fresh random every time a hover animation
    /// scaled a tile by a pixel, so a growing button jittered its snow every frame. Drips and glints now come from the
    /// ledge's own seed, and the cap is rendered into a small cached picture only when its heights change.
    /// </para>
    /// Units are layer DIP.
    /// </summary>
    internal sealed class SnowLedge
    {
        /// <summary>Mockup pixels to DIP (the mockup screenshots were taken at 125 %).</summary>
        public const float P = 0.8f;
        public const float Cell = 3f * P;

        public float X0, X1, Y, Rh;
        public int N;
        public float[] H = Array.Empty<float>();
        public float MaxH;
        public Drip[] Drips = Array.Empty<Drip>();
        public Glint[] Glints = Array.Empty<Glint>();
        private readonly int _seed;
        private float _madeWidth;

        /// <summary>Visible part of the edge in layer coords (scroll viewers and clipping parents).</summary>
        public Rect Clip = Rect.Empty;
        /// <summary>The last walk of the window found this edge (it is still in the tree and visible).</summary>
        public bool Found;
        /// <summary>Found, on screen inside its clip, this frame.</summary>
        public bool Shown;
        public bool Occluded;
        public double LastSeen;
        public object? Key;
        /// <summary>Per-edge fade (0..1): an edge that leaves or comes back fades instead of popping.</summary>
        public float Alpha;

        /// <summary>Bumped whenever <see cref="H"/> changes enough to show; the cap picture re-renders from it.</summary>
        public int Version;
        public bool Urgent;
        // knock wobble: the cap left behind squashes and settles
        public double WobbleAt = -10;
        public float WobbleAmp;

        // cached cap picture (SnowScene draws it)
        public SKImage? Cap;
        public int CapVersion = -1;
        public float CapPpd, CapWidth, CapTop, CapLeft, CapH;
        public double CapAt;

        public struct Drip { public float Frac, L, W; }
        public struct Glint { public float Frac, Ph, Sp; }

        public float Width => X1 - X0;
        public float CellW => N > 1 ? Width / (N - 1) : Width;

        /// <summary>Cap height ceiling: 6 to 24 px as the brief asks, wider edges carry deeper snow.</summary>
        public static float MaxHeightFor(float width) => Math.Clamp(8f + width * 0.065f, 8f, 32f);

        public static SnowLedge Create(float x0, float x1, float y, float rh, int seed)
        {
            var l = new SnowLedge(seed) { X0 = x0, X1 = x1, Y = y, Rh = rh };
            l.Shape(new Random(seed), fresh: true);
            return l;
        }

        private SnowLedge(int seed) { _seed = seed; }

        private void Shape(Random r, bool fresh)
        {
            float w = Width;
            _madeWidth = w;
            int n = CellsFor(w);
            MaxH = MaxHeightFor(w);
            if (fresh || H.Length == 0)
            {
                N = n;
                H = new float[n];
                // start well covered: a body of snow with a few rounded mounds, and now and then a drift to one end
                float fill = r.NextDouble() < 0.15 ? Rnd(r, 0.45f, 0.6f) : Rnd(r, 0.72f, 1f);
                int bumpCount = 2 + r.Next(3);
                var bc = new float[bumpCount]; var bw = new float[bumpCount]; var ba = new float[bumpCount];
                for (int b = 0; b < bumpCount; b++)
                {
                    bc[b] = (float)(r.NextDouble() * n);
                    bw[b] = Math.Max(5f, n * Rnd(r, 0.1f, 0.26f));
                    ba[b] = Rnd(r, 0.3f, 0.7f);
                }
                int drift = r.NextDouble() < 0.45 ? (r.NextDouble() < 0.5 ? -1 : 1) : 0;
                var v = new float[n];
                float top = 0;
                for (int i = 0; i < n; i++)
                {
                    float x = n > 1 ? i / (n - 1f) : 0.5f;
                    float s = 0.5f;
                    for (int b = 0; b < bumpCount; b++) { float q = (i - bc[b]) / bw[b]; s += ba[b] * MathF.Exp(-(q * q)); }
                    if (drift != 0) { float e = drift > 0 ? x : 1 - x; s += 0.45f * e * e; }
                    s += 0.03f * MathF.Sin(i * 0.9f + _seed);
                    v[i] = s; top = Math.Max(top, s);
                }
                for (int i = 0; i < n; i++) H[i] = v[i] / top * fill * MaxH;
            }
            else if (n != N)
            {
                var old = H; int on = N;
                var h = new float[n];
                for (int i = 0; i < n; i++)
                {
                    float src = on <= 1 ? 0 : i * (on - 1f) / Math.Max(1, n - 1);
                    int a = Math.Min(on - 1, (int)src); int b = Math.Min(on - 1, a + 1); float t = src - a;
                    h[i] = Math.Min(MaxH, old[a] * (1 - t) + old[b] * t);
                }
                H = h; N = n;
            }
            // decor from the ledge's own seed: the same drips every time this edge is shaped
            var dr = new Random(_seed * 31 + 7);
            var drips = new List<Drip>();
            int k = Math.Max(1, (int)(w / 40f));
            for (int j = 0; j < k; j++)
                if (dr.NextDouble() < 0.75 && w > 24)
                    drips.Add(new Drip { Frac = (float)((6 + dr.NextDouble() * (w - 12)) / w), L = Rnd(dr, 1.2f, 5.5f), W = Rnd(dr, 1.5f, 3.6f) });
            drips.Sort((a, b) => b.Frac.CompareTo(a.Frac));
            Drips = drips.ToArray();
            int g = Math.Max(1, (int)(w / 64f));
            Glints = new Glint[g];
            for (int j = 0; j < g; j++) Glints[j] = new Glint { Frac = (float)dr.NextDouble(), Ph = (float)(dr.NextDouble() * 6.28), Sp = Rnd(dr, 0.5f, 1.4f) };
            Version++;
            Urgent = true;
        }

        private static int CellsFor(float width) => Math.Max(3, (int)Math.Ceiling(width / Cell) + 1);

        /// <summary>
        /// The element moved or resized: follow it. Inside a quarter of the width it was shaped at the profile only
        /// stretches (a hover scale never touches it); past that it is resampled once, decor from the same seed.
        /// </summary>
        public void Place(float x0, float x1, float y, float rh)
        {
            X0 = x0; X1 = x1; Y = y; Rh = rh;
            float w = x1 - x0;
            if (_madeWidth > 0 && Math.Abs(w - _madeWidth) <= _madeWidth * 0.25f) return;
            Shape(new Random(_seed), fresh: false);
        }

        /// <summary>Cell under a layer x, or -1 when off the edge.</summary>
        public int CellAt(float x)
        {
            if (x < X0 || x > X1 || N < 2) return -1;
            return Math.Clamp((int)MathF.Round((x - X0) / CellW), 0, N - 1);
        }

        /// <summary>Surface of the cap at a layer x (the edge's top when off the edge).</summary>
        public float SurfaceY(float x)
        {
            int c = CellAt(x);
            return c < 0 ? Y : Y - H[c];
        }

        /// <summary>Knock a share of the snow off; <paramref name="takes"/> gets the height removed per cell.</summary>
        public float Knock(float frac, float[] takes)
        {
            float total = 0;
            for (int i = 0; i < N; i++)
            {
                float take = H[i] * frac;
                if (i < takes.Length) takes[i] = take;
                total += take;
                H[i] -= take;
            }
            Version++; Urgent = true;
            return total;
        }

        private static readonly float[] DepositW = { 0.12f, 0.22f, 0.32f, 0.22f, 0.12f };
        private float _pending;

        public void Deposit(int c, float amt)
        {
            for (int j = -2; j <= 2; j++)
            {
                int i = c + j;
                if (i >= 0 && i < N) { float room = 1f - H[i] / MaxH; if (room > 0) H[i] += amt * DepositW[j + 2] * room * (1.4f - room * 0.4f); }
            }
            _pending += amt;
            if (_pending > 0.4f) { _pending = 0; Version++; }
        }

        /// <summary>Slump: a step steeper than the angle of repose spills a quarter of the excess sideways.</summary>
        public void Relax()
        {
            const float repose = 1.5f * P;   // steep enough to keep rounded mounds
            var h = H;
            float moved = 0;
            for (int i = 0; i < N - 1; i++)
            {
                float d = h[i] - h[i + 1];
                if (d > repose) { float m = (d - repose) * 0.25f; h[i] -= m; h[i + 1] += m; moved += m; }
                else if (d < -repose) { float m = (-d - repose) * 0.25f; h[i] += m; h[i + 1] -= m; moved += m; }
            }
            if (moved > 0.3f) Version++;
        }

        public float Mean()
        {
            if (N == 0) return 0;
            float s = 0; for (int i = 0; i < N; i++) s += H[i];
            return s / N;
        }

        public void DisposeCap() { Cap?.Dispose(); Cap = null; CapVersion = -1; }

        internal static float Rnd(Random r, float a, float b) => a + (float)r.NextDouble() * (b - a);
    }
}
