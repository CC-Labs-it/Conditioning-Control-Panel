using System;
using System.Collections.Generic;
using SkiaSharp;

namespace ConditioningControlPanel.Services.Season
{
    /// <summary>
    /// The rest of WPF Services/Season/SnowScene.cs that lives on the caps, ported for the Avalonia head with every
    /// constant kept: flakes that land on a cap build it up and melt into it (SnowScene.Land + the melt sprites), the
    /// pointer over a cap ploughs a furrow with a small berm ahead of it and a little powder (SnowScene.Plow), and the cap
    /// surfaces catch the light now and then (SnowScene.PaintCaps glints). WPF still compiles its own SnowScene and never
    /// references this class. Units are layer DIP.
    /// </summary>
    internal sealed partial class SnowKnock
    {
        private struct Melt { public SnowLedge L; public float Frac, Size, Rot, Age, Life, A0; public byte Sprite; }
        private readonly Melt[] _melts = new Melt[256]; private int _nMelts;
        private double _plowUntil;
        private float _sprayAcc, _plowPrevX;
        private SnowLedge? _plowLedge;

        /// <summary>Landed flakes still melting into their cap.</summary>
        internal int Melts => _nMelts;
        public bool HasMelts => _nMelts > 0;
        public bool HasVisuals => Airborne || HasMelts;
        public bool Plowing(double now) => now < _plowUntil;

        /// <summary>WPF SnowScene.Busy: a furrow was ploughed in the last 0.35 s, or a landed flake is still melting.</summary>
        public bool CapsBusy(double now) => now < _plowUntil || _nMelts > 0;

        /// <summary>
        /// WPF SnowScene.Land: a landing flake crossed a live cap surface. It is taken, its snow deposited into the cap
        /// (2.2 times its size), and its sprite lingers on the surface while it melts in. Call <see cref="Bucket"/> first.
        /// </summary>
        public bool Land(SnowFall fall, float x, float py, float y, int i)
        {
            var l = Crossed(x, py, y, null, out _);
            if (l == null) return false;
            ref var f = ref fall.Flakes[i];
            int c = l.CellAt(x);
            if (c < 0) return false;
            l.Deposit(c, f.Size * 2.2f);
            if (_nMelts < _melts.Length)
                _melts[_nMelts++] = new Melt
                {
                    L = l, Frac = (x - l.X0) / Math.Max(1, l.Width), Size = f.Size, Rot = f.Rot, Sprite = f.Sprite,
                    Age = 0, Life = 0.6f + (float)_r.NextDouble() * 0.5f, A0 = f.A,
                };
            return true;
        }

        /// <summary>WPF SnowScene.StepJuice, its melt part: a melt ends with its life or when its cap leaves the screen.</summary>
        public void StepMelts(float dt)
        {
            for (int i = _nMelts - 1; i >= 0; i--)
            {
                ref var m = ref _melts[i];
                m.Age += dt;
                if (m.Age >= m.Life || !m.L.Shown) { _melts[i] = _melts[--_nMelts]; _melts[_nMelts] = default; }
            }
        }

        /// <summary>WPF SnowScene.CapNear: the live cap the pointer is over or just above (its snow band, a little below the edge).</summary>
        public static SnowLedge? CapNear(IReadOnlyList<SnowLedge> ledges, float x, float y)
        {
            if (!float.IsFinite(x) || !float.IsFinite(y)) return null;
            SnowLedge? best = null; float bd = float.MaxValue;
            foreach (var l in ledges)
            {
                if (!Live(l) || x < l.X0 - 2 || x > l.X1 + 2) continue;
                float s = l.SurfaceY(Math.Clamp(x, l.X0, l.X1));
                if (float.IsNaN(s) || y < s - 16 || y > s + 30) continue;
                float d = MathF.Abs(y - l.Y);
                if (d < bd) { bd = d; best = l; }
            }
            return best;
        }

        /// <summary>
        /// WPF SnowScene.Plow: the pointer over a cap ploughs a furrow that follows it. Snow under it is pushed aside
        /// into small berms ahead of the stroke and a little powder sprays up (calm: no spray). Resting still it only
        /// dents. Feed <paramref name="wd"/> the pointer (<see cref="SnowWind.Pointer"/>) first.
        /// </summary>
        public void Plow(IReadOnlyList<SnowLedge> ledges, SnowWind wd, float dt, bool calm, double now)
        {
            if (!wd.PtrOn || dt <= 0) { if (!wd.PtrOn) _plowLedge = null; return; }
            var l = CapNear(ledges, wd.Px, wd.Py);
            if (l == null) { _plowLedge = null; return; }
            float sp = MathF.Sqrt(wd.Pvx * wd.Pvx + wd.Pvy * wd.Pvy);
            // sweep the whole stretch the pointer crossed since the last frame, so a fast stroke leaves one smooth
            // furrow (one dent per frame left a row of scallops)
            float a = _plowLedge == l ? Math.Clamp(_plowPrevX, l.X0, l.X1) : wd.Px, b = wd.Px;
            _plowLedge = l; _plowPrevX = wd.Px;
            float lo = Math.Min(a, b), hi = Math.Max(a, b);
            bool moving = hi - lo > 0.5f || sp > 40;
            float pass = moving ? Math.Clamp(0.25f + sp / 900f, 0.25f, 0.7f) : 0.5f * dt;   // resting only dents
            const float rad = 8f;
            float cw = l.CellW;
            int c0 = l.CellAt(Math.Max(l.X0, lo - rad * 2.2f)), c1 = l.CellAt(Math.Min(l.X1, hi + rad * 2.2f));
            if (c0 < 0 || c1 < 0) return;
            float removed = 0;
            for (int c = c0; c <= c1; c++)
            {
                float x = l.X0 + c * cw;
                float d = x < lo ? lo - x : x > hi ? x - hi : 0;
                float take = l.H[c] * pass * MathF.Exp(-(d / rad) * (d / rad));
                l.H[c] -= take; removed += take;
            }
            if (removed < 0.01f) return;
            // the snow is pushed ahead of the pointer like a little plough, so a stroke carries a soft ridge along
            int dir = b >= a ? 1 : -1;
            if (moving)
                for (int k = 0; k < 3; k++)
                {
                    int front = l.CellAt(Math.Clamp(b + dir * rad * (0.9f + k * 0.8f), l.X0, l.X1));
                    if (front >= 0) l.Deposit(front, removed * (k == 0 ? 0.16f : 0.1f));
                }
            l.Version++; l.Urgent = true;
            _plowUntil = now + 0.35;
            if (calm) return;
            // a little powder lifts off and drifts with the pointer
            _sprayAcc += removed * 0.5f;
            while (_sprayAcc >= 1f && _nMotes < _motes.Length)
            {
                _sprayAcc -= 1f;
                float x = wd.Px + R(-rad, rad);
                _motes[_nMotes++] = new Mote
                {
                    X = x, Y = Fin(l.SurfaceY(Math.Clamp(x, l.X0, l.X1)), wd.Py) - 1, Vx = wd.Pvx * 0.25f + R(-35, 35), Vy = R(-95, -30),
                    Size = R(1f, 2.2f), A0 = R(0.5f, 0.9f), Age = 0, Life = R(1.2f, 2.6f),
                };
            }
            if (removed > 1.2f && _r.NextDouble() < dt * 6) AddPuff(wd.Px, wd.Py - 2, R(8, 14), 0.22f);
            // where the furrow bites deep, a little lump slides off right there
            if (removed > 2.5f && _nChunks < _chunks.Length && _r.NextDouble() < dt * 5)
                _chunks[_nChunks++] = new Chunk
                {
                    X = wd.Px + R(-6, 6), Y = Fin(l.SurfaceY(Math.Clamp(wd.Px, l.X0, l.X1)), wd.Py), Vx = wd.Pvx * 0.15f + R(-15, 15), Vy = R(-30, 5),
                    Size = R(2.2f, 4.2f), Rot = R(0, 6.28f), Spin = R(-5, 5), A = 1, Sprite = (byte)(SnowSprites.Chunk0 + _r.Next(2)), From = l,
                };
        }
        private static float Fin(float v, float fallback) => float.IsNaN(v) ? fallback : v;

        /// <summary>WPF SnowScene.Clear (melts) and Still (the plough's hold): nothing melting, no furrow pending.</summary>
        public void ClearCaps()
        {
            Array.Clear(_melts, 0, _nMelts);
            _nMelts = 0; _plowUntil = 0; _plowLedge = null; _sprayAcc = 0;
        }

        /// <summary>WPF SnowScene.PaintFront's melts: a landed flake sinks into the surface and fades.</summary>
        public void PaintMelts(SpriteBatch batch, float capsA, SKColor tint)
        {
            for (int i = 0; i < _nMelts; i++)
            {
                ref var m = ref _melts[i];
                var l = m.L;
                float x = l.X0 + m.Frac * l.Width;
                float sy = l.SurfaceY(x);
                if (float.IsNaN(sy)) continue;
                float t = m.Age / m.Life;
                float y = sy - m.Size * 0.2f * (1 - t);
                batch.Add(m.Sprite, x, y, m.Size * (1 - 0.45f * t), m.Rot, tint.WithAlpha(A(m.A0 * (1 - t) * (1 - t) * l.Alpha * capsA)));
            }
        }

        /// <summary>
        /// WPF SnowScene.PaintCaps glints: a cap surface catching the light now and then. Only the top tenth of a slow
        /// sine shows, so a glint swells and fades over a fraction of a second and never blinks.
        /// </summary>
        public static int PaintGlints(SpriteBatch batch, IReadOnlyList<SnowLedge> ledges, float capsA, double now)
        {
            int drawn = 0;
            foreach (var l in ledges)
            {
                if (l.Alpha <= 0 || l.Mean() < 2f) continue;
                foreach (var g in l.Glints)
                {
                    float sn = MathF.Sin((float)now * g.Sp + g.Ph);
                    if (sn <= 0.9f) continue;
                    float x = l.X0 + g.Frac * l.Width;
                    int c = l.CellAt(x);
                    if (c < 0 || l.H[c] < 1.5f || float.IsNaN(l.TopAt(c))) continue;
                    float k = (sn - 0.9f) / 0.1f;
                    batch.Add(SnowSprites.Sparkle, x, l.TopAt(c) + l.H[c] * 0.08f - 0.5f, 3 + k * 6, 0.4f, SKColors.White.WithAlpha(A(capsA * l.Alpha * l.Fade * k)));
                    drawn++;
                }
            }
            return drawn;
        }
    }
}
