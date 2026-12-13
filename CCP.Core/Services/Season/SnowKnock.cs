using System;
using System.Collections.Generic;
using SkiaSharp;

namespace ConditioningControlPanel.Services.Season
{
    /// <summary>
    /// The knock juice of WPF Services/Season/SnowScene.cs (fb31f148bf), with no UI in it: a click knocks snow off an edge
    /// as a powder puff that drifts with the wind, chunks with gravity that fall in front of their own edge, bounce once on
    /// the next ledge below and settle into it, and fine dust that lingers; the cap that stays wobbles. The Avalonia
    /// WinterLayer keeps the edges itself; this class only needs the live ones (<see cref="Bucket"/>). Named apart from
    /// WPF's SnowScene, which the WPF head still compiles in the same namespace. Units are layer DIP.
    /// </summary>
    internal sealed partial class SnowKnock
    {
        private struct Chunk { public float X, Y, Vx, Vy, Size, Rot, Spin, A, Age; public byte Sprite, Bounces; public SnowLedge? From; }
        private struct Puff { public float X, Y, Vx, Vy, Size, Grow, A0, Age, Life; }
        private struct Mote { public float X, Y, Vx, Vy, Size, A0, Age, Life; }
        private readonly Chunk[] _chunks = new Chunk[256]; private int _nChunks;
        private readonly Puff[] _puffs = new Puff[128]; private int _nPuffs;
        private readonly Mote[] _motes = new Mote[512]; private int _nMotes;
        private float[] _takes = new float[64];
        private List<SnowLedge>[] _buckets = Array.Empty<List<SnowLedge>>();
        private const float BucketW = 64;
        private readonly Random _r;

        public SnowKnock(Random r) { _r = r; }

        public bool Airborne => _nChunks > 0 || _nPuffs > 0 || _nMotes > 0;
        internal int Chunks => _nChunks;
        internal int Puffs => _nPuffs;
        internal int Motes => _nMotes;

        private static bool Live(SnowLedge l) => l.Shown && !l.Occluded && l.Alpha > 0.5f;

        /// <summary>WPF SnowScene.LedgeAt: the smallest live edge under a click (its top band and a little above).</summary>
        public static SnowLedge? LedgeAt(IReadOnlyList<SnowLedge> ledges, float x, float y)
        {
            SnowLedge? best = null; float area = float.MaxValue;
            foreach (var l in ledges)
            {
                if (!l.Shown || l.Occluded || l.Alpha < 0.5f) continue;
                if (x >= l.X0 && x <= l.X1 && y >= l.Y - 24 && y <= l.Y + l.Rh)
                {
                    float a = l.Width * l.Rh;
                    if (a < area) { area = a; best = l; }
                }
            }
            return best;
        }

        /// <summary>The live edges by 64 DIP column, so a falling chunk finds the ledge below it cheaply. Once per step.</summary>
        public void Bucket(IReadOnlyList<SnowLedge> ledges, float w)
        {
            int n = Math.Max(1, (int)Math.Ceiling((w + 2 * BucketW) / BucketW));
            if (_buckets.Length != n)
            {
                _buckets = new List<SnowLedge>[n];
                for (int i = 0; i < n; i++) _buckets[i] = new List<SnowLedge>();
            }
            foreach (var b in _buckets) b.Clear();
            foreach (var l in ledges)
            {
                if (!Live(l)) continue;
                int a = Math.Clamp((int)((Math.Max(l.X0, l.Clip.Left) + BucketW) / BucketW), 0, n - 1);
                int z = Math.Clamp((int)((Math.Min(l.X1, l.Clip.Right) + BucketW) / BucketW), 0, n - 1);
                for (int i = a; i <= z; i++) _buckets[i].Add(l);
            }
        }

        /// <summary>The first live cap surface crossed going down from <paramref name="py"/> to <paramref name="y"/> at x.</summary>
        private SnowLedge? Crossed(float x, float py, float y, SnowLedge? skip, out float surface)
        {
            surface = 0;
            int ci = (int)((x + BucketW) / BucketW);
            if (ci < 0 || ci >= _buckets.Length) return null;
            SnowLedge? hit = null; float best = float.MaxValue;
            foreach (var l in _buckets[ci])
            {
                if (l == skip || x <= l.X0 + 0.5f || x >= l.X1 - 0.5f || x < l.Clip.Left || x > l.Clip.Right) continue;
                float s = l.SurfaceY(x);
                if (py < s && y >= s && py > l.Y - 70 && s < best) { best = s; hit = l; }
            }
            surface = best;
            return hit;
        }

        /// <summary>
        /// WPF SnowScene.Knock: knock a share of an edge's snow off. With snow falling it bursts (puff, chunks, dust,
        /// wobble); calm (no snowfall) it only lets a soft puff fade out. Returns the snow removed (DIP).
        /// </summary>
        public float Knock(SnowLedge l, float frac, bool calm, double now, float cx = float.NaN, float halfWidth = 0)
        {
            if (_takes.Length < l.N) _takes = new float[l.N + 16];
            float total = l.Knock(frac, _takes, cx, halfWidth);
            if (total < 0.5f) return total;
            float cw = l.CellW;
            int puffs = Math.Clamp((int)(total / 16f), 3, 14);
            for (int k = 0; k < puffs; k++)
            {
                // puffs start where the most snow came off
                int c = PickByTake(l.N);
                if (float.IsNaN(l.TopAt(c))) continue;
                AddPuff(l.X0 + c * cw + R(-4, 4), l.TopAt(c) - _takes[c] * 0.5f, R(14, 28) + _takes[c], calm ? 0.2f : R(0.32f, 0.5f));
            }
            if (calm) return total;
            int chunks = Math.Clamp((int)(total / 9f), 3, 22);
            for (int k = 0; k < chunks && _nChunks < _chunks.Length; k++)
            {
                int i = PickByTake(l.N);
                float take = _takes[i];
                if (float.IsNaN(l.TopAt(i))) continue;
                _chunks[_nChunks++] = new Chunk
                {
                    X = l.X0 + i * cw + R(-cw, cw), Y = l.TopAt(i) - take * R(0.2f, 0.8f), Vx = R(-55, 55), Vy = R(-120, -10),
                    Size = Math.Clamp(R(2.5f, 6.5f) + take * 0.45f, 2.5f, 11f), Rot = R(0, 6.28f), Spin = R(-7, 7), A = 1,
                    Sprite = (byte)(SnowSprites.Chunk0 + _r.Next(2)), From = l,
                };
            }
            int motes = Math.Clamp((int)(total / 4f), 6, 70);
            for (int k = 0; k < motes && _nMotes < _motes.Length; k++)
            {
                int c = PickByTake(l.N);
                if (!float.IsNaN(l.TopAt(c))) AddMotes(l.X0 + c * cw, l.TopAt(c) - 1, 1, 0.6f);
            }
            l.WobbleAt = now;
            l.WobbleAmp = Math.Clamp(0.1f + 0.14f * frac, 0, 0.26f);
            return total;
        }

        private int PickByTake(int n)
        {
            for (int tries = 0; tries < 6; tries++)
            {
                int c = _r.Next(n);
                if (_takes[c] > 0.6f || tries == 5) return c;
            }
            return 0;
        }

        /// <summary>WPF SnowScene.StepJuice (chunks, puffs, dust). Call <see cref="Bucket"/> first.</summary>
        public void Step(SnowWind wind, double now, float dt, float h)
        {
            for (int i = _nChunks - 1; i >= 0; i--)
            {
                ref var c = ref _chunks[i];
                c.Age += dt;
                wind.At(c.X, c.Y, now, out float wx, out _);
                c.Vy += 980f * dt;
                c.Vx += (wx * 0.3f - c.Vx) * Math.Min(1, dt * 0.9f);
                float py = c.Y;
                c.X += c.Vx * dt; c.Y += c.Vy * dt; c.Rot += c.Spin * dt;
                bool gone = c.Y > h + 20 || c.Age > 6;
                if (!gone && c.Vy > 0)
                {
                    // a chunk falls in front of its own edge (never lands back on it), and can hit the next one below
                    var l = Crossed(c.X, py, c.Y, c.From, out float s);
                    if (l != null)
                    {
                        if (c.Bounces == 0 && c.Vy > 140)
                        {
                            // a little bounce on the ledge below, and the lump breaks
                            c.Y = s - 0.5f; c.Vy = -c.Vy * 0.26f; c.Vx *= 0.55f; c.Spin *= -0.6f; c.Bounces = 1;
                            AddMotes(c.X, s, 3, 1.2f);
                            if (c.Size > 5f && _nChunks < _chunks.Length)
                            {
                                float half = c.Size * 0.55f; c.Size *= 0.78f;
                                _chunks[_nChunks++] = new Chunk
                                {
                                    X = c.X + 2, Y = c.Y, Vx = -c.Vx + R(-30, 30), Vy = c.Vy * 0.8f, Size = half, Rot = c.Rot + 1,
                                    Spin = R(-6, 6), A = c.A, Sprite = c.Sprite, Bounces = 1,
                                };
                            }
                        }
                        else
                        {
                            // it settles into the snow on that ledge
                            int cell = l.CellAt(c.X);
                            if (cell >= 0) { l.Deposit(cell, c.Size * 0.9f); l.Urgent = true; }
                            AddPuff(c.X, s - 1, c.Size * 1.3f, 0.16f);
                            gone = true;
                        }
                    }
                }
                if (gone) { _chunks[i] = _chunks[--_nChunks]; _chunks[_nChunks] = default; }
            }

            for (int i = _nPuffs - 1; i >= 0; i--)
            {
                ref var p = ref _puffs[i];
                p.Age += dt;
                wind.At(p.X, p.Y, now, out float wx, out float wy);
                float k = Math.Min(1, dt * 1.6f);
                p.Vx += (wx * 0.8f - p.Vx) * k;
                p.Vy += (wy * 0.6f + 5f - p.Vy) * k;
                wind.Local(p.X, p.Y, out float lx, out float ly);
                p.X += (p.Vx + lx * 0.5f) * dt; p.Y += (p.Vy + ly * 0.5f) * dt;
                p.Size += p.Grow * dt; p.Grow *= MathF.Exp(-dt * 1.4f);
                if (p.Age >= p.Life) _puffs[i] = _puffs[--_nPuffs];
            }

            for (int i = _nMotes - 1; i >= 0; i--)
            {
                ref var m = ref _motes[i];
                m.Age += dt;
                wind.At(m.X, m.Y, now, out float wx, out float wy);
                float k = Math.Min(1, dt * 2.2f);
                m.Vx += (wx - m.Vx) * k;
                m.Vy += (wy + 11f - m.Vy) * Math.Min(1, dt * 0.9f);
                wind.Local(m.X, m.Y, out float lx, out float ly);
                m.Vx += lx * dt * 1.5f;
                m.X += (m.Vx + lx) * dt; m.Y += (m.Vy + ly) * dt;
                if (m.Age >= m.Life || m.Y > h + 10) _motes[i] = _motes[--_nMotes];
            }
        }

        private static float MoteAlpha(in Mote m)
        {
            float t = m.Age / m.Life;
            return m.A0 * Math.Min(1, m.Age / 0.12f) * (t < 0.6f ? 1 : (1 - t) / 0.4f);
        }

        /// <summary>WPF SnowScene.PaintFront (:828-834): the lingering dust goes straight into the pixels with the fine
        /// flakes, in the near-white plane tint, at the caps' strength.</summary>
        public void PaintMotes(SnowSplat splat, float capsA, SKColor tint)
        {
            for (int i = 0; i < _nMotes; i++)
            {
                ref var m = ref _motes[i];
                splat.Dot(m.X, m.Y, m.Size, MoteAlpha(m) * capsA, tint.Red, tint.Green, tint.Blue);
            }
        }

        /// <summary>The dust as small flake sprites, for a canvas the splat cannot write into (a flake sprite this
        /// small reads the same as WPF's splatted dot).</summary>
        public void PaintMotes(SpriteBatch batch, float capsA, SKColor tint)
        {
            for (int i = 0; i < _nMotes; i++)
            {
                ref var m = ref _motes[i];
                batch.Add(SnowSprites.Flake, m.X, m.Y, m.Size, 0, tint.WithAlpha(A(MoteAlpha(m) * capsA)));
            }
        }

        /// <summary>WPF SnowScene.PaintFront (:862-873): the knocked chunks, then the puffs, at the caps' strength.</summary>
        public void PaintPieces(SpriteBatch batch, float capsA)
        {
            for (int i = 0; i < _nChunks; i++)
            {
                ref var c = ref _chunks[i];
                batch.Add(c.Sprite, c.X, c.Y, c.Size * 1.6f, c.Rot, SKColors.White.WithAlpha(A(c.A * capsA)));
            }
            for (int i = 0; i < _nPuffs; i++)
            {
                ref var p = ref _puffs[i];
                float t = p.Age / p.Life;
                float a = p.A0 * Math.Min(1, p.Age / 0.07f) * (1 - t) * (1 - t);
                batch.Add(SnowSprites.Puff, p.X, p.Y, p.Size, 0, new SKColor(246, 250, 255, A(a * capsA)));
            }
        }

        /// <summary>Drop any chunk, bucket, melt, or plow reference to a forgotten ledge.</summary>
        public void Forget(SnowLedge l)
        {
            if (ReferenceEquals(_plowLedge, l)) _plowLedge = null;
            for (int i = 0; i < _nChunks; i++)
                if (ReferenceEquals(_chunks[i].From, l)) _chunks[i].From = null;
            foreach (var b in _buckets) b.Remove(l);
            for (int i = _nMelts - 1; i >= 0; i--)
                if (ReferenceEquals(_melts[i].L, l)) { _melts[i] = _melts[--_nMelts]; _melts[_nMelts] = default; }
        }

        /// <summary>Everything in the air goes (panic, stand-down, parking).</summary>
        public void Clear()
        {
            Array.Clear(_chunks, 0, _nChunks);
            foreach (var b in _buckets) b.Clear();
            _nChunks = _nPuffs = _nMotes = 0;
        }

        /// <summary>WPF DrawCapImage: the cap that stayed squashes and settles for 1.2 s after a knock (1 = still).</summary>
        public static float WobbleScale(SnowLedge l, double now)
        {
            double since = now - l.WobbleAt;
            return since >= 0 && since < 1.2 ? 1f + l.WobbleAmp * MathF.Sin((float)since * 2 * MathF.PI * 4.2f) * MathF.Exp(-(float)since / 0.28f) : 1f;
        }

        private void AddPuff(float x, float y, float size, float a0)
        {
            if (_nPuffs >= _puffs.Length) return;
            _puffs[_nPuffs++] = new Puff { X = x, Y = y, Vx = R(-22, 22), Vy = R(-26, -6), Size = size, Grow = R(18, 40), A0 = a0, Age = 0, Life = R(1.3f, 2.4f) };
        }

        private void AddMotes(float x, float y, int n, float spread)
        {
            for (int k = 0; k < n && _nMotes < _motes.Length; k++)
                _motes[_nMotes++] = new Mote
                {
                    X = x + R(-6, 6) * spread, Y = y + R(-3, 2), Vx = R(-30, 30), Vy = R(-40, -8),
                    Size = R(1.1f, 2.4f), A0 = R(0.45f, 0.85f), Age = 0, Life = R(2.4f, 4.6f),
                };
        }

        private float R(float a, float b) => a + (float)_r.NextDouble() * (b - a);
        private static byte A(float a) => (byte)(Math.Clamp(a, 0, 1) * 255);
    }
}
