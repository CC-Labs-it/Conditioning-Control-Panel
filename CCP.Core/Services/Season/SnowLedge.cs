using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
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
        public SKRect Clip = SKRect.Empty;
        /// <summary>The last walk of the window found this edge (it is still in the tree and visible).</summary>
        public bool Found;
        /// <summary>Found, on screen inside its clip, this frame.</summary>
        public bool Shown;
        public bool Occluded;
        public double LastSeen;
        public object? Key;
        /// <summary>Per-edge fade (0..1): an edge that leaves or comes back fades instead of popping.</summary>
        public float Alpha;
        /// <summary>How opaque the element itself is right now (0..1): the cap is drawn at the same strength.</summary>
        public float Fade = 1f;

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

        /// <summary>The free height above this edge, 0 = no limit. A pile keeps its shape and is cut flat at it, so it
        /// never climbs over words that stand close above.</summary>
        public float Room;

        public static SnowLedge Create(float x0, float x1, float y, float rh, int seed, float room = 0)
        {
            var l = new SnowLedge(seed) { X0 = x0, X1 = x1, Y = y, Rh = rh, Room = room };
            l.Shape(new Random(seed), fresh: true);
            return l;
        }

        private SnowLedge(int seed) { _seed = seed; }

        private void Shape(Random r, bool fresh)
        {
            float w = Width;
            _madeWidth = w;
            int n = CellsFor(w);
            float full = MaxHeightFor(w);
            MaxH = Room > 0 ? Math.Min(full, Room) : full;
            if (fresh || H.Length == 0)
            {
                N = n;
                H = new float[n];
                // no two caps alike (owner 2026-12-01, "the piles all look samey"): each edge draws a profile
                // family from its own seed, small chips and buttons mostly get a dusting
                Family = PickFamily(r, w);
                var v = new float[n];
                float fill = Profile(r, v, n);
                // thickness also drifts across the window (one side of a window catches more than the other)
                float side = 0.75f + 0.25f * MathF.Sin(X0 * 0.0029f + 1.7f);
                float top = 0;
                for (int i = 0; i < n; i++) top = Math.Max(top, v[i]);
                TBase = new float[n];
                for (int i = 0; i < n; i++) TBase[i] = top <= 0 ? 0 : Math.Min(MaxH, Math.Max(0, v[i]) / top * fill * side * 0.85f * full);
                // coverage on arrival (owner 2026-12-01): about half the edges fully covered, a quarter half
                // covered, a quarter bare or a light dusting; each then builds up toward its full cap at its own pace
                double u = r.NextDouble();
                float cov = u < 0.5 ? 1f : u < 0.75 ? Rnd(r, 0.42f, 0.58f) : Rnd(r, 0.18f, 0.28f);
                BuildSecs = Rnd(r, 40f, 90f);
                T = (float[])TBase.Clone();
                for (int i = 0; i < n; i++) H[i] = TBase[i] * cov;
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
                TBase = Resample(TBase, n); T = Resample(T, n);
            }
            // decor from the ledge's own seed: the same drips every time this edge is shaped
            var dr = new Random(_seed * 31 + 7);
            var drips = new List<Drip>();
            // icicles on a few edges only; the rest carry at most a couple of small sags under the lip
            bool icicles = w > 60 && dr.NextDouble() < 0.3;
            int k = icicles ? Math.Max(2, (int)(w / 26f)) : dr.Next(3);
            for (int j = 0; j < k; j++)
                if (w > 24 && (icicles || dr.NextDouble() < 0.6))
                    drips.Add(new Drip
                    {
                        Frac = (float)((6 + dr.NextDouble() * (w - 12)) / w),
                        L = icicles ? Rnd(dr, 2.5f, 8.5f) : Rnd(dr, 0.8f, 2.6f),
                        W = icicles ? Rnd(dr, 1.2f, 2.4f) : Rnd(dr, 1.8f, 3.6f),
                    });
            drips.Sort((a, b) => b.Frac.CompareTo(a.Frac));
            Drips = drips.ToArray();
            int g = Math.Max(1, (int)(w / 64f));
            Glints = new Glint[g];
            for (int j = 0; j < g; j++) Glints[j] = new Glint { Frac = (float)dr.NextDouble(), Ph = (float)(dr.NextDouble() * 6.28), Sp = Rnd(dr, 0.5f, 1.4f) };
            Version++;
            Urgent = true;
        }

        public const byte Mound = 0, TwoHumps = 1, Bank = 2, Dusting = 3, Patchy = 4, Cornice = 5;
        /// <summary>The profile family this edge was given (stable per seed).</summary>
        public byte Family;
        /// <summary>Cornice and bank: the side the snow is blown to (-1 left, +1 right).</summary>
        public int Side;

        private static byte PickFamily(Random r, float w)
        {
            double u = r.NextDouble();
            if (w < 170) return u < 0.62 ? Dusting : u < 0.78 ? Patchy : u < 0.9 ? Mound : Bank;
            return u < 0.17 ? Mound : u < 0.34 ? TwoHumps : u < 0.5 ? Bank : u < 0.67 ? Dusting : u < 0.84 ? Patchy : Cornice;
        }

        private static float G(float x, float c, float w) { float q = (x - c) / w; return MathF.Exp(-q * q); }

        /// <summary>Fill <paramref name="v"/> with the family's shape (0..1 x along the edge); returns the share of
        /// the height ceiling the tallest point reaches.</summary>
        private float Profile(Random r, float[] v, int n)
        {
            Side = r.NextDouble() < 0.5 ? -1 : 1;
            float f1 = Rnd(r, 7f, 13f), f2 = Rnd(r, 17f, 29f), p1 = Rnd(r, 0, 6.28f), p2 = Rnd(r, 0, 6.28f);
            float rip = Rnd(r, 0.02f, 0.07f);
            float c1 = Rnd(r, 0.25f, 0.75f), c2 = Rnd(r, 0.15f, 0.4f), c3 = Rnd(r, 0.6f, 0.88f);
            float w1 = Rnd(r, 0.18f, 0.34f), w2 = Rnd(r, 0.08f, 0.16f), w3 = Rnd(r, 0.08f, 0.16f), a3 = Rnd(r, 0.5f, 1f);
            // patchy: a few bare gaps with soft edges
            int gaps = 2 + r.Next(3);
            var gc = new float[gaps]; var gw = new float[gaps];
            for (int g = 0; g < gaps; g++) { gc[g] = Rnd(r, 0.08f, 0.92f); gw[g] = Rnd(r, 0.04f, 0.1f); }
            for (int i = 0; i < n; i++)
            {
                float x = n > 1 ? i / (n - 1f) : 0.5f;
                float e = Side > 0 ? x : 1 - x;
                float ripple = rip * (MathF.Sin(x * f1 + p1) + 0.6f * MathF.Sin(x * f2 + p2));
                float y = Family switch
                {
                    Mound => 0.12f + G(x, c1, w1) + ripple,
                    TwoHumps => 0.12f + G(x, c2, w2 + 0.04f) + a3 * G(x, c3, w3 + 0.04f) + ripple,
                    Bank => 0.08f + MathF.Pow(e, 2.2f) + ripple,
                    Dusting => 0.75f + ripple * 2.2f,
                    Patchy => 0.55f + 0.45f * G(x, c1, w1) + ripple * 2,
                    _ => 0.06f + MathF.Pow(e, 3f) * (e > 0.94f ? 1f - (e - 0.94f) * 4f : 1f) + ripple,   // Cornice
                };
                if (Family == Patchy)
                    for (int g = 0; g < gaps; g++) { float q = MathF.Abs(x - gc[g]) / gw[g]; if (q < 1) y *= Math.Clamp(q * 1.6f - 0.6f, 0, 1); }
                v[i] = y;
            }
            return Family switch
            {
                Dusting => Rnd(r, 0.12f, 0.24f),
                Patchy => Rnd(r, 0.2f, 0.4f),
                Mound => Rnd(r, 0.4f, 0.75f),
                TwoHumps => Rnd(r, 0.35f, 0.65f),
                Bank => Rnd(r, 0.45f, 0.8f),
                _ => Rnd(r, 0.55f, 0.85f),
            };
        }

        /// <summary>How much of its cap a column whose ground is a word keeps (owner 2026-12-01: "less amount of snow
        /// on words for readability"): a light dusting, never a drift over the letters.</summary>
        public const float OnWords = 0.18f;

        private static readonly ConditionalWeakTable<float[], float[]> WordScale = new();

        /// <summary>Per-column hold scale for a measured ground (1 = full, <see cref="OnWords"/> over text), or null.</summary>
        public static float[]? HoldScale(float[] ground) => WordScale.TryGetValue(ground, out var s) ? s : null;

        /// <summary>Attach a per-column hold scale to a measured ground array.</summary>
        public static void SetHoldScale(float[] ground, float[] scale) => WordScale.AddOrUpdate(ground, scale);

        // ---- ground: the element's real top contour (SnowSilhouette), as a share of its height per column ----
        private float[]? _gn, _sup;
        /// <summary>The silhouette array this ledge was last given (WinterLayer hands the same array until it re-measures).</summary>
        public float[]? GroundSrc;

        /// <summary>
        /// Rest the snow on the element's real contour (local DIP per DIP column, NaN = nothing there). Where the
        /// contour is steep the snow cannot stay (the sides of a round icon, a tile's rounded corner), so each column
        /// also gets a capacity from its slope. The first time, the starting profile is shaped by that capacity.
        /// </summary>
        public void SetGround(float[] groundDip, float elemH)
        {
            bool first = _gn == null;
            GroundSrc = groundDip;
            int m = groundDip.Length;
            var gn = new float[m]; var sup = new float[m];
            float hh = Math.Max(1, elemH);
            for (int i = 0; i < m; i++) gn[i] = float.IsNaN(groundDip[i]) ? float.NaN : groundDip[i] / hh;
            for (int i = 0; i < m; i++)
            {
                float g = groundDip[i];
                if (float.IsNaN(g)) { sup[i] = 0; continue; }
                float a = i > 1 ? groundDip[i - 2] : float.NaN, b = i < m - 2 ? groundDip[i + 2] : float.NaN;
                float slope = !float.IsNaN(a) && !float.IsNaN(b) ? MathF.Abs(b - a) / 4
                            : !float.IsNaN(a) ? MathF.Abs(g - a) / 2 : !float.IsNaN(b) ? MathF.Abs(b - g) / 2 : 1;
                sup[i] = Math.Clamp(1.15f - slope * 1.25f, 0, 1);
            }
            // columns resting on a word hold only a dusting (SnowSilhouette.MarkWords), widened by one column each
            // side so a letter's edge never catches a drift
            var words = HoldScale(groundDip);
            if (words != null)
                for (int i = 0; i < m && i < words.Length; i++)
                {
                    float w = words[i];
                    if (i > 0) w = Math.Min(w, words[i - 1]);
                    if (i < m - 1) w = Math.Min(w, words[i + 1]);
                    sup[i] *= w;
                }
            _gn = gn; _sup = sup;
            for (int c = 0; c < N; c++)
            {
                float hold = Hold(c);
                T[c] = TBase[c] * hold;
                H[c] = first && !Restored ? H[c] * hold : Math.Min(H[c], hold * MaxH);
            }
            Version++; Urgent = true;
            // the provisional flat cap cross-fades into the one on the real contour (SnowScene.DrawCap)
            SwapPending = true;
        }

        private float Sample(float[] a, int cell)
        {
            float frac = N > 1 ? cell / (N - 1f) : 0.5f;
            float idx = frac * (a.Length - 1);
            int i0 = Math.Clamp((int)idx, 0, a.Length - 1), i1 = Math.Min(a.Length - 1, i0 + 1);
            float v0 = a[i0], v1 = a[i1], t = idx - i0;
            if (float.IsNaN(v0)) return t > 0.5f ? v1 : float.NaN;
            if (float.IsNaN(v1)) return t <= 0.5f ? v0 : float.NaN;
            return v0 + (v1 - v0) * t;
        }

        /// <summary>Ground under a cell, DIP below the edge's top (0 = flat top), NaN where nothing is there.</summary>
        public float G(int cell) => _gn == null ? 0 : Sample(_gn, cell) * Rh;

        /// <summary>How much of the height ceiling a cell can hold (0 on steep or empty ground, 1 on flat).</summary>
        public float Hold(int cell)
        {
            if (_sup == null) return 1;
            if (float.IsNaN(G(cell))) return 0;
            float v = Sample(_sup, cell);
            return float.IsNaN(v) ? 0 : v;
        }

        /// <summary>The cap's surface over a cell (layer DIP), NaN where nothing is there.</summary>
        public float TopAt(int cell) => Y + G(cell) - H[cell];

        // ---- coverage and build-up ----
        /// <summary>The full cap this edge builds toward (shape at full coverage), before and after the ground's hold.</summary>
        public float[] TBase = Array.Empty<float>(), T = Array.Empty<float>();
        /// <summary>Seconds from bare to full while the page is on screen (2 to 4 minutes, per edge).</summary>
        public float BuildSecs = 180;
        /// <summary>Stable identity across a page being rebuilt (WinterLayer: the element's place in the tree).</summary>
        public string? StableId;
        public bool Restored;
        /// <summary>Set when the ground arrived: the next cap picture cross-fades from the old one.</summary>
        public bool SwapPending;
        /// <summary>WinterLayer: the element was visible at the last frame (page-switch detection).</summary>
        public bool SeenVisible;
        /// <summary>Back after being away: show at full the first frame it is on screen again (no fade).</summary>
        public bool SnapNext;
        public SKImage? CapOld;
        public double CapSwapAt = -10;
        public float CapOldTop, CapOldH, CapOldLeft;
        private float _grown;

        private float[] Resample(float[] a, int n)
        {
            if (a.Length == n || a.Length == 0) return a.Length == 0 ? new float[n] : a;
            var o = new float[n]; int on = a.Length;
            for (int i = 0; i < n; i++)
            {
                float src = on <= 1 ? 0 : i * (on - 1f) / Math.Max(1, n - 1);
                int x = Math.Min(on - 1, (int)src), y = Math.Min(on - 1, x + 1); float t = src - x;
                o[i] = a[x] * (1 - t) + a[y] * t;
            }
            return o;
        }

        /// <summary>Build up toward the full cap while on screen: bare to full in <see cref="BuildSecs"/>.</summary>
        public void Grow(float dt)
        {
            if (T.Length != N) return;
            float k = dt / Math.Max(1, BuildSecs), added = 0;
            for (int i = 0; i < N; i++)
            {
                if (H[i] >= T[i]) continue;
                float add = Math.Min(T[i] - H[i], T[i] * k);
                H[i] += add; added += add;
            }
            _grown += added;
            if (_grown > 0.5f) { _grown = 0; Version++; }
        }

        /// <summary>How far along toward the full cap (0 bare, 1 full).</summary>
        public float Coverage()
        {
            float h = 0, t = 0;
            for (int i = 0; i < N && i < T.Length; i++) { h += Math.Min(H[i], T[i]); t += T[i]; }
            return t <= 0 ? 1 : h / t;
        }

        public float[] Snapshot() => (float[])H.Clone();

        /// <summary>Back on a page: take the snow it had when it was last seen.</summary>
        public void Restore(float[] h)
        {
            if (h.Length != N) return;
            Array.Copy(h, H, N);
            Restored = true;
            Version++; Urgent = true;
        }

        public void DisposeOld() { CapOld?.Dispose(); CapOld = null; }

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
            return c < 0 ? Y : Y + G(c) - H[c];
        }

        /// <summary>Knock a share of the snow off; <paramref name="takes"/> gets the height removed per cell.</summary>
        public float Knock(float frac, float[] takes, float cx = float.NaN, float halfWidth = 0)
        {
            float total = 0;
            bool local = !float.IsNaN(cx) && halfWidth > 0;
            for (int i = 0; i < N; i++)
            {
                float m = 1;
                if (local)
                {
                    // a section around the pointer: full inside 70 % of the half width, easing out to its edge
                    float d = MathF.Abs(X0 + i * CellW - cx) / halfWidth;
                    m = d <= 0.7f ? 1 : d >= 1 ? 0 : 1 - (d - 0.7f) / 0.3f;
                }
                float take = H[i] * frac * m;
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
                if (i >= 0 && i < N) { float capH = MaxH * Hold(i); if (capH < 0.3f) continue; float room = 1f - H[i] / capH; if (room > 0) H[i] += amt * DepositW[j + 2] * room * (1.4f - room * 0.4f); }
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
                if (_sup != null && (Hold(i) <= 0 || Hold(i + 1) <= 0)) continue;   // never slump onto empty air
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

        public void DisposeCap() { Cap?.Dispose(); Cap = null; CapVersion = -1; DisposeOld(); }

        internal static float Rnd(Random r, float a, float b) => a + (float)r.NextDouble() * (b - a);
    }
}
