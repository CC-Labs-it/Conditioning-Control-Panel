using System;
using System.Collections.Generic;
using System.Windows;
using SkiaSharp;

namespace ConditioningControlPanel.Services.Season
{
    /// <summary>
    /// Everything snow in one window, with no WPF in it (snow v2, owner 2026-12-01: "dense particles ... feel real
    /// almost ... add juice and feel and fix the flickering"): the settled caps, the falling flakes, and the knock juice
    /// (a powder puff that drifts with the wind, chunks with gravity that bounce on the next ledge below and settle into
    /// it, fine dust that lingers, and a little settle wobble of what stays on the edge). <see cref="WinterLayer"/>
    /// feeds it the edges it finds and paints it between the frost and the lights; the offscreen frame test drives it
    /// over a fixed fake layout.
    /// <para>
    /// Edge bookkeeping lives here so it can be tested: an edge is shown while the LAST WALK found it, never by a timer
    /// against the walk. The first cut hid every cap whose last sighting was more than 1.0 s old while the window was
    /// walked every 1.2 s, so all settled snow blinked out for 0.2 s of every 1.2 s: the owner's flicker.
    /// </para>
    /// </summary>
    internal sealed class SnowScene
    {
        public readonly List<SnowLedge> Ledges = new();
        private readonly Dictionary<object, SnowLedge> _byKey = new();
        public readonly SnowFall Fall;
        private readonly Random _r;
        private int _nextSeed = 17;

        /// <summary>Snowfall fade, 0..1: falling snow fades in and out as a whole; flapping gates never restart it.</summary>
        public float FallA;
        private bool _seeded;

        // ---- knock juice ----
        private struct Chunk { public float X, Y, Vx, Vy, Size, Rot, Spin, A, Age; public byte Sprite, Bounces; public SnowLedge? From; }
        private struct Puff { public float X, Y, Vx, Vy, Size, Grow, A0, Age, Life; }
        private struct Mote { public float X, Y, Vx, Vy, Size, A0, Age, Life; }
        private struct Melt { public SnowLedge L; public float Frac, Size, Rot, Age, Life, A0; public byte Sprite; }
        private Chunk[] _chunks = new Chunk[256]; private int _nChunks;
        private Puff[] _puffs = new Puff[128]; private int _nPuffs;
        private Mote[] _motes = new Mote[512]; private int _nMotes;
        private Melt[] _melts = new Melt[256]; private int _nMelts;
        private float[] _takes = new float[64];

        private readonly SpriteBatch _batch = new();
        private readonly SnowSplat _splat = new();
        private List<SnowLedge>[] _buckets = Array.Empty<List<SnowLedge>>();
        private const float BucketW = 64;
        private double _now;

        public SnowScene(Random r, double now)
        {
            _r = r;
            Fall = new SnowFall(r, now);
        }

        public bool Busy => FallA > 0 || _now < _plowUntil || Fall.Count > 0 || _nChunks > 0 || _nPuffs > 0 || _nMotes > 0 || _nMelts > 0 || AnyWobble;
        private bool AnyWobble { get { foreach (var l in Ledges) if (_now - l.WobbleAt < 1.2 || (l.Alpha > 0 && l.Alpha < 1) || l.CapOld != null) return true; return false; } }
        public bool Airborne => _nChunks > 0 || _nPuffs > 0 || _nMotes > 0;
        public int Particles => Fall.Count + _nChunks + _nPuffs + _nMotes + _nMelts;

        // ---------------- edges ----------------

        /// <summary>A walk of the window started: every edge is unfound until <see cref="Saw"/> says otherwise.</summary>
        public void BeginWalk() { foreach (var l in Ledges) l.Found = false; }

        /// <summary>The walk found an edge (layer DIP). Creates its snow the first time.</summary>
        public SnowLedge Saw(object key, Rect b, Rect clip, bool occluded, double now, float[]? ground = null, float elemH = 0,
                             string? stableId = null)
        {
            if (!_byKey.TryGetValue(key, out var l))
            {
                // seeded by its stable identity when it has one, so a page rebuilt later shapes its edges the same
                int seed = stableId != null ? StableHash(stableId) : _nextSeed++ * 7919 + (int)(b.Left * 3 + b.Top);
                l = SnowLedge.Create((float)b.Left, (float)b.Right, (float)b.Top, (float)b.Height, seed);
                l.Key = key;
                l.StableId = stableId;
                // a page shown again keeps the snow it had built up
                if (stableId != null && _memory.TryGetValue(stableId, out var snap)) l.Restore(snap);
                // there on the first frame: a new edge never fades in (a flapping one still fades, see Step)
                l.Alpha = occluded ? 0 : 1;
                _byKey[key] = l;
                Ledges.Add(l);
            }
            else if (now - l.LastSeen > 1.8) l.SnapNext = true;   // back from another page: there at once
            if (ground != null && !ReferenceEquals(ground, l.GroundSrc)) l.SetGround(ground, elemH > 0 ? elemH : (float)b.Height);
            l.Found = true;
            l.LastSeen = now;
            l.Clip = clip.IsEmpty ? SKRect.Empty : new SKRect((float)clip.Left, (float)clip.Top, (float)clip.Right, (float)clip.Bottom);
            l.Occluded = occluded;
            return l;
        }

        /// <summary>The walk ended: forget edges unseen for half a minute (their snow is gone with them).</summary>
        public void EndWalk(double now)
        {
            for (int i = Ledges.Count - 1; i >= 0; i--)
            {
                var l = Ledges[i];
                if (now - l.LastSeen > 30)
                {
                    Remember(l);
                    if (l.Key != null) _byKey.Remove(l.Key);
                    l.DisposeCap();
                    Ledges.RemoveAt(i);
                }
            }
        }

        /// <summary>Follow an edge this frame. Empty bounds = not on screen now.</summary>
        public void Move(SnowLedge l, Rect b)
        {
            if (!l.Found || b.IsEmpty) { l.Shown = false; return; }
            l.Shown = !l.Clip.IsEmpty && b.Top >= l.Clip.Top - 2 && b.Top <= l.Clip.Bottom;
            l.Place((float)b.Left, (float)b.Right, (float)b.Top, (float)b.Height);
        }

        public SnowLedge? LedgeAt(float x, float y)
        {
            SnowLedge? best = null; float area = float.MaxValue;
            foreach (var l in Ledges)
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

        private bool Live(SnowLedge l) => l.Shown && !l.Occluded && l.Alpha > 0.5f;

        private void Bucket(float w)
        {
            int n = Math.Max(1, (int)Math.Ceiling((w + 2 * BucketW) / BucketW));
            if (_buckets.Length != n)
            {
                _buckets = new List<SnowLedge>[n];
                for (int i = 0; i < n; i++) _buckets[i] = new List<SnowLedge>();
            }
            foreach (var b in _buckets) b.Clear();
            foreach (var l in Ledges)
            {
                if (!Live(l)) continue;
                int a = Math.Clamp((int)((Math.Max(l.X0, (float)l.Clip.Left) + BucketW) / BucketW), 0, n - 1);
                int z = Math.Clamp((int)((Math.Min(l.X1, (float)l.Clip.Right) + BucketW) / BucketW), 0, n - 1);
                for (int i = a; i <= z; i++) _buckets[i].Add(l);
            }
        }

        private List<SnowLedge>? Column(float x)
        {
            int i = (int)((x + BucketW) / BucketW);
            return i < 0 || i >= _buckets.Length ? null : _buckets[i];
        }

        /// <summary>The first live cap surface crossed going down from <paramref name="py"/> to <paramref name="y"/> at x.</summary>
        private SnowLedge? Crossed(float x, float py, float y, SnowLedge? skip, out float surface)
        {
            surface = 0;
            var col = Column(x);
            if (col == null) return null;
            SnowLedge? hit = null; float best = float.MaxValue;
            foreach (var l in col)
            {
                if (l == skip || x <= l.X0 + 0.5f || x >= l.X1 - 0.5f || x < l.Clip.Left || x > l.Clip.Right) continue;
                float s = l.SurfaceY(x);
                if (py < s && y >= s && py > l.Y - 70 && s < best) { best = s; hit = l; }
            }
            surface = best;
            return hit;
        }

        // ---------------- step ----------------

        public void Step(double now, float dt, float w, float h, bool falling, bool calm, float capsA,
                         bool mouseInside, float mx, float my)
        {
            _now = now;
            Fall.Wind.Pointer(mouseInside, mx, my, dt, now);
            // per-edge fades (0.25 s): an edge leaving, being covered or coming back never pops
            foreach (var l in Ledges)
            {
                float t = l.Shown && !l.Occluded ? 1 : 0;
                if (l.SnapNext && t > 0) { l.Alpha = 1; l.SnapNext = false; }
                float d = dt / 0.25f;
                l.Alpha = t > l.Alpha ? Math.Min(t, l.Alpha + d) : Math.Max(t, l.Alpha - d);
                if (capsA > 0 && l.Shown) { l.Relax(); l.Grow(dt); }
            }
            Bucket(w);

            // the snowfall fades as a whole: in over 1.6 s, out over 1.4 s, then the air is emptied
            float target = falling ? 1 : 0;
            FallA = target > FallA ? Math.Min(1, FallA + dt / 1.6f) : Math.Max(target, FallA - dt / 1.4f);   // held at 1 while falling
            if (FallA <= 0 && !falling) { Fall.Clear(); _seeded = false; }
            if (falling || Fall.Count > 0)
            {
                bool start = !_seeded; _seeded = true;
                Fall.Step(now, dt, w, h, falling, start, mouseInside, mx, my, capsA > 0.5f ? Land : null);
            }
            if (capsA > 0.5f) Plow(dt, calm, now);

            StepJuice(now, dt, w, h);
        }

        private bool Land(float x, float py, float y, int i)
        {
            var l = Crossed(x, py, y, null, out float s);
            if (l == null) return false;
            ref var f = ref Fall.Flakes[i];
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

        private void StepJuice(double now, float dt, float w, float h)
        {
            var wind = Fall.Wind;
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
                if (gone) _chunks[i] = _chunks[--_nChunks];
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

            for (int i = _nMelts - 1; i >= 0; i--)
            {
                ref var m = ref _melts[i];
                m.Age += dt;
                if (m.Age >= m.Life || !m.L.Shown) _melts[i] = _melts[--_nMelts];
            }
        }

        private float R(float a, float b) => a + (float)_r.NextDouble() * (b - a);

        private double _plowUntil;

        /// <summary>The live cap the pointer is over or just above (its snow band, a little below the edge).</summary>
        public SnowLedge? CapNear(float x, float y)
        {
            SnowLedge? best = null; float bd = float.MaxValue;
            foreach (var l in Ledges)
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
        /// The pointer over a cap ploughs a furrow that follows it: snow under it is pushed aside into small berms
        /// and a little powder sprays up (owner 2026-12-01: "visibly disturbs the cap"). Resting still it only dents.
        /// </summary>
        private void Plow(float dt, bool calm, double now)
        {
            var wd = Fall.Wind;
            if (!wd.PtrOn || dt <= 0) return;
            var l = CapNear(wd.Px, wd.Py);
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
        private float _sprayAcc, _plowPrevX;
        private SnowLedge? _plowLedge;

        private void AddPuff(float x, float y, float size, float a0)
        {
            if (_nPuffs >= _puffs.Length) return;
            _puffs[_nPuffs++] = new Puff
            {
                X = x, Y = y, Vx = R(-22, 22), Vy = R(-26, -6), Size = size, Grow = R(18, 40),
                A0 = a0, Age = 0, Life = R(1.3f, 2.4f),
            };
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

        /// <summary>
        /// Knock a share of an edge's snow off. Out of the stand-down it bursts (puff, chunks, dust, wobble); stood
        /// down (session running, Gentle visuals) it only lets a soft puff fade out. Returns the snow removed (DIP).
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
            if (!calm)
            {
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
            }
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

        public void Clear()
        {
            Fall.Clear(); FallA = 0; _seeded = false;
            _nChunks = _nPuffs = _nMotes = _nMelts = 0;
        }

        /// <summary>The panel stood down while the show runs (MotionFx.AllowAmbientLoops): everything in flight
        /// is gone and every edge sits at its end state now, so one still frame holds and nothing keeps the
        /// layer on its frame clock.</summary>
        public void Still()
        {
            Clear();
            _plowUntil = 0;
            foreach (var l in Ledges)
            {
                l.Alpha = l.Shown && !l.Occluded ? 1 : 0;
                l.SnapNext = false;
                l.WobbleAt = -10;
                l.DisposeOld();
            }
        }

        public void DisposeCaps() { foreach (var l in Ledges) l.DisposeCap(); }

        /// <summary>The layer parked: forget every edge (list and key map together) and free their pictures.</summary>
        public void ForgetEdges() { foreach (var l in Ledges) Remember(l); DisposeCaps(); Ledges.Clear(); _byKey.Clear(); }

        // ---- coverage memory per page edge (owner 2026-12-01: switching away and back keeps what built up) ----
        private readonly Dictionary<string, float[]> _memory = new();
        private void Remember(SnowLedge l)
        {
            if (l.StableId == null) return;
            if (_memory.Count > 800) _memory.Clear();
            _memory[l.StableId] = l.Snapshot();
        }

        internal static int StableHash(string s)
        {
            unchecked { int h = 17; foreach (char c in s) h = h * 31 + c; return h & 0x7FFFFFFF; }
        }

        /// <summary>The real contour of an edge arrived (measured after the edge was first drawn flat).</summary>
        public void SetGroundFor(object key, float[] ground, float elemH)
        {
            if (_byKey.TryGetValue(key, out var l) && !ReferenceEquals(ground, l.GroundSrc)) l.SetGround(ground, elemH);
        }

        /// <summary>A normal show (window appears, page switched in): the snowfall is simply there, already filling
        /// the window, no fade. Fades stay for the season switching on and for panic coming back.</summary>
        public void SnapIn(bool falling)
        {
            if (falling) FallA = 1;
            foreach (var l in Ledges) if (l.Shown && !l.Occluded) l.Alpha = 1;
        }

        // ---------------- paint ----------------

        private static readonly SKColor DustTint = new(214, 228, 255);
        private static readonly SKColor PlaneTint = new(250, 252, 255);
        private readonly SKPaint _capPaint = new() { FilterQuality = SKFilterQuality.Low, IsAntialias = false };
        private readonly SKPaint _fill = new() { IsAntialias = true, Style = SKPaintStyle.Fill };
        private readonly SKPaint _line = new() { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeCap = SKStrokeCap.Round, StrokeJoin = SKStrokeJoin.Round };
        private readonly SKPath _path = new();
        private readonly SKPath _top = new();

        private static byte A(float a) => (byte)(Math.Clamp(a, 0, 1) * 255);

        /// <summary>Far dust, behind the caps and the lights.</summary>
        public void PaintBack(SKSurface surface, SKCanvas cv)
        {
            if (Fall.Count == 0 || FallA <= 0) return;
            if (!_splat.Begin(surface, cv)) return;
            var fl = Fall.Flakes;
            for (int i = 0; i < Fall.Count; i++)
            {
                ref var f = ref fl[i];
                if (f.Band != 0) continue;
                _splat.Dot(f.X, f.Y, f.Size, f.A * FallA, DustTint.Red, DustTint.Green, DustTint.Blue);
            }
            _splat.End();
        }

        /// <summary>The settled caps (cached pictures, re-rendered only when their snow changed) and their glints.</summary>
        public void PaintCaps(SKCanvas cv, float capsA, bool calm, double now)
        {
            if (capsA <= 0) return;
            float ppd = Math.Max(0.05f, cv.TotalMatrix.ScaleX);
            int budget = 2;
            foreach (var l in Ledges)
            {
                if (l.Alpha <= 0) continue;
                bool stale = l.CapVersion >= 0 && Math.Abs(l.CapPpd - ppd) > 0.001f || Math.Abs(l.Width - l.CapWidth) > Math.Max(3f, l.CapWidth * 0.06f);
                bool changed = l.CapVersion != l.Version;
                if (stale || (changed && (l.Urgent || (budget > 0 && now - l.CapAt > 0.2))))
                {
                    if (!stale && !l.Urgent) budget--;
                    RenderCap(l, ppd, now);
                }
                DrawCap(cv, l, capsA * l.Alpha * l.Fade, now);
            }
            if (calm) return;
            // glints: a cap surface catching the light now and then (slow, never a blink)
            _batch.Begin(cv);
            foreach (var l in Ledges)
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
                    _batch.Add(SnowSprites.Sparkle, x, l.TopAt(c) + l.H[c] * 0.08f - 0.5f, 3 + k * 6, 0.4f, SKColors.White.WithAlpha(A(capsA * l.Alpha * l.Fade * k)));
                }
            }
            _batch.Flush();
        }

        private void DrawCap(SKCanvas cv, SnowLedge l, float a, double now)
        {
            if (l.Cap == null) { l.DisposeOld(); return; }
            float t = 1;
            if (l.CapOld != null)
            {
                t = (float)Math.Clamp((now - l.CapSwapAt) / 0.35, 0, 1);
                if (t >= 1) l.DisposeOld();
                // the provisional picture fades out under its own band (the new cap's band is taller and would show
                // the drips and curls the old band hid)
                // (1 - t^3) under the new one at t keeps the overlap close to full instead of a 25 % dip mid-fade
                else DrawCapImage(cv, l, l.CapOld, l.CapOldTop, l.CapOldH, l.CapOldLeft, a * (1 - t * t * t), now);
            }
            DrawCapImage(cv, l, l.Cap, l.CapTop, l.CapH, l.CapLeft, a * t, now);
        }

        private void DrawCapImage(SKCanvas cv, SnowLedge l, SKImage img, float capTop, float h, float capLeft, float a, double now)
        {
            if (a <= 0) return;
            cv.Save();
            var clip = l.Clip;
            float top = l.Y + capTop;
            if (!clip.IsEmpty && clip.Width < 1e5)
                cv.ClipRect(new SKRect((float)clip.Left, top - 2, (float)clip.Right, top + h + 2));
            double since = now - l.WobbleAt;
            if (since >= 0 && since < 1.2)
            {
                // the cap that stayed squashes and settles after a knock
                float s = 1f + l.WobbleAmp * MathF.Sin((float)since * 2 * MathF.PI * 4.2f) * MathF.Exp(-(float)since / 0.28f);
                cv.Translate(0, l.Y); cv.Scale(1, s); cv.Translate(0, -l.Y);
            }
            _capPaint.Color = SKColors.White.WithAlpha(A(a));
            cv.DrawImage(img, new SKRect(l.X0 + capLeft, top, l.X1 - capLeft, top + h), _capPaint);
            cv.Restore();
        }

        /// <summary>
        /// Render one cap into its cached picture at device scale: soft underside shadow, body with a cold
        /// vertical gradient, packed-snow texture, a bright rim along the top, overhang curls at both ends and drips.
        /// </summary>
        private void RenderCap(SnowLedge l, float ppd, double now)
        {
            l.Urgent = false;
            l.CapVersion = l.Version; l.CapPpd = ppd; l.CapWidth = l.Width; l.CapAt = now;
            const float pad = 13;   // room for the overhang curls
            var h = l.H; int n = l.N;
            // the ground under each cell (the element's own contour); empty columns borrow the nearest ground so the
            // outline stays continuous, and carry no snow
            var gp = new float[n];
            float minG = float.MaxValue, maxG = float.MinValue, lastG = float.NaN;
            for (int i = 0; i < n; i++) { gp[i] = l.G(i); if (!float.IsNaN(gp[i])) lastG = gp[i]; else gp[i] = lastG; }
            lastG = float.NaN;
            for (int i = n - 1; i >= 0; i--) { if (!float.IsNaN(gp[i])) lastG = gp[i]; else gp[i] = float.IsNaN(lastG) ? 0 : lastG; }
            for (int i = 0; i < n; i++) { minG = Math.Min(minG, gp[i]); maxG = Math.Max(maxG, gp[i]); }
            float wDip = l.Width + 2 * pad;
            float topOff = minG - (l.MaxH + 6), botOff = maxG + 16;
            float hDip = botOff - topOff;
            int pw = Math.Max(1, (int)Math.Ceiling(wDip * ppd)), ph = Math.Max(1, (int)Math.Ceiling(hDip * ppd));
            l.CapLeft = -pad; l.CapTop = topOff; l.CapH = hDip;
            float mean = l.Mean();
            if (l.SwapPending && l.Cap != null)
            {
                l.DisposeOld();
                l.CapOld = l.Cap; l.CapOldTop = l.CapTop; l.CapOldH = l.CapH; l.CapOldLeft = l.CapLeft;
                l.CapSwapAt = now;
                l.Cap = null;
            }
            l.SwapPending = false;
            l.Cap?.Dispose(); l.Cap = null;
            if (mean < 0.05f || pw > 8192) return;

            var info = new SKImageInfo(pw, ph, SKColorType.Bgra8888, SKAlphaType.Premul);
            using var surf = SKSurface.Create(info);
            if (surf == null) return;
            var cv = surf.Canvas;
            cv.Clear(SKColors.Transparent);
            cv.Scale(pw / wDip, ph / hDip);
            cv.Translate(pad, -topOff);   // local: x 0..Width along the edge, y 0 = the edge's top

            float W = l.Width, cw = l.CellW;
            float Hd(int i)
            {
                float t = Math.Min(1f, Math.Min(i / 5f, (n - 1 - i) / 5f));
                return h[i] * (0.55f + 0.45f * MathF.Sin(t * MathF.PI / 2));
            }
            float h0 = Hd(0), hn = Hd(n - 1), g0 = gp[0], gn = gp[n - 1];
            const float bare = 0.5f;
            // a thin stretch eases down to the ground instead of stepping (a hard threshold drew a dotted rim)
            float Yc(int i) { float k = Math.Clamp((h[i] - 0.15f) / 0.75f, 0, 1); return gp[i] + 1.6f + (-Hd(i) - 2.2f) * k; }
            float y0 = Yc(0), yn = Yc(n - 1);
            // overhangs only where the end carries snow on level ground; a cornice is blown out far over its corner
            float ovL = h[0] < bare || l.Hold(0) < 0.6f ? 0 : Math.Min(8f, 1.5f + h[Math.Min(2, n - 1)] * 0.35f);
            float ovR = h[n - 1] < bare || l.Hold(n - 1) < 0.6f ? 0 : Math.Min(8f, 1.5f + h[Math.Max(0, n - 3)] * 0.35f);
            if (l.Family == SnowLedge.Cornice)
            {
                if (l.Side < 0 && ovL > 0) ovL = Math.Min(18f, 4f + h[Math.Min(2, n - 1)] * 0.7f);
                if (l.Side > 0 && ovR > 0) ovR = Math.Min(18f, 4f + h[Math.Max(0, n - 3)] * 0.7f);
            }

            // outline: overhang curl at the left, the surface over the ground contour (bare stretches drop onto it),
            // curl at the right, then back along the ground with the drips. The rim follows the snowy runs only.
            _path.Rewind(); _top.Rewind();
            bool run = false;
            if (ovL > 0)
            {
                _path.MoveTo(-ovL * 0.45f, g0 + 2.5f + ovL * 0.55f);
                _path.QuadTo(-ovL * 1.15f, g0 - h0 * 0.35f, 0, y0);
                _top.MoveTo(-ovL * 0.8f, g0 - h0 * 0.3f); _top.QuadTo(-ovL * 0.5f, g0 - h0 - 0.4f, 0, y0);
                run = true;
            }
            else
            {
                _path.MoveTo(0, g0 + 1.6f); _path.LineTo(0, y0);
                if (h[0] >= bare) { _top.MoveTo(0, y0); run = true; }
            }
            for (int i = 1; i < n; i++)
            {
                float xa = (i - 1) * cw, xb = i * cw;
                float ya = Yc(i - 1), yb = Yc(i);
                float mx = (xa + xb) / 2, my = (ya + yb) / 2;
                _path.QuadTo(xa, ya, mx, my);
                if (h[i - 1] >= bare && h[i] >= bare)
                {
                    if (!run) { _top.MoveTo(xa, ya); run = true; }
                    _top.QuadTo(xa, ya, mx, my);
                }
                else run = false;
            }
            _path.LineTo(W, yn);
            if (run) _top.LineTo(W, yn);
            if (ovR > 0)
            {
                _path.QuadTo(W + ovR * 1.15f, gn - hn * 0.35f, W + ovR * 0.45f, gn + 2.5f + ovR * 0.55f);
                if (run) _top.QuadTo(W + ovR * 0.5f, gn - hn - 0.4f, W + ovR * 0.8f, gn - hn * 0.3f);
            }
            else _path.LineTo(W, gn + 1.6f);
            // back along the ground, right to left, with the drips hanging under snowy stretches only
            int di = 0;
            var drips = l.Drips;
            for (int i = n - 1; i >= 0; i--)
            {
                float x = i * cw;
                while (di < drips.Length && drips[di].Frac * W >= x)
                {
                    var d = drips[di++];
                    float dx = d.Frac * W;
                    int dc = Math.Clamp((int)MathF.Round(dx / Math.Max(0.01f, cw)), 0, n - 1);
                    if (mean <= 1.2f || h[dc] < 1f || l.Hold(dc) < 0.5f) continue;
                    float gy = gp[dc] + 1.6f;
                    _path.LineTo(dx + d.W, gy);
                    _path.QuadTo(dx, gy + d.L * 2, dx - d.W, gy);
                }
                _path.LineTo(x, gp[i] + 1.6f);
            }
            _path.Close();

            // nothing is drawn beyond the snowy span: empty columns only borrow a ground height to keep the outline whole
            int firstSnow = 0, lastSnow = n - 1;
            while (firstSnow < n - 1 && h[firstSnow] < 0.15f) firstSnow++;
            while (lastSnow > 0 && h[lastSnow] < 0.15f) lastSnow--;
            cv.ClipRect(new SKRect(firstSnow * cw - (firstSnow == 0 ? ovL * 1.3f + 2 : cw), minG - l.MaxH - 6,
                                   lastSnow * cw + (lastSnow == n - 1 ? ovR * 1.3f + 2 : cw), maxG + 16));

            float depth = Math.Min(1f, mean / 4f);
            // a soft underside shadow that follows the snow (bare gaps cast none)
            _fill.Shader = null;
            _fill.MaskFilter = null;
            using (var blur = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, 1.6f))
            {
                _fill.MaskFilter = blur;
                _fill.Color = new SKColor(12, 6, 30, A(0.4f * depth + 0.1f));
                cv.Save(); cv.Translate(0.6f, 2.2f); cv.DrawPath(_path, _fill); cv.Restore();
                _fill.MaskFilter = null;
            }

            // body
            float maxH = l.MaxH;
            float peak = 1;
            for (int i = 0; i < n; i++) peak = Math.Max(peak, Hd(i));
            // lit from above: bright crown, cooler blue-grey toward the shaded underside and the draped lip
            using (var sh = SKShader.CreateLinearGradient(new SKPoint(0, minG - peak - 1), new SKPoint(0, maxG + 6),
                       new[] { new SKColor(255, 255, 255), new SKColor(240, 245, 255), new SKColor(204, 217, 243), new SKColor(156, 175, 222) },
                       new[] { 0f, 0.45f, 0.8f, 1f }, SKShaderTileMode.Clamp))
            {
                _fill.Shader = sh;
                _fill.Color = SKColors.White;
                cv.DrawPath(_path, _fill);
                _fill.Shader = null;
            }

            // packed-snow texture: faint cool pits and bright grains, the same pattern every render (ledge seed)
            cv.Save();
            cv.ClipPath(_path, SKClipOperation.Intersect, true);
            var tr = new Random(l.Drips.Length * 977 + n * 13 + (int)maxH);
            int grains = (int)(W * maxH / 9f);
            for (int g = 0; g < grains; g++)
            {
                float x = (float)tr.NextDouble() * W, yy = gp[Math.Clamp((int)(x / Math.Max(0.01f, cw)), 0, n - 1)] - (float)tr.NextDouble() * maxH;
                bool pit = tr.NextDouble() < 0.55;
                _fill.Color = pit ? new SKColor(190, 206, 240, 46) : new SKColor(255, 255, 255, 120);
                cv.DrawCircle(x, yy, 0.35f + (float)tr.NextDouble() * (pit ? 1.1f : 0.6f), _fill);
            }
            // a cool shade low on the cap, so it reads round
            using (var sh = SKShader.CreateLinearGradient(new SKPoint(0, minG - Math.Min(8f, peak * 0.45f)), new SKPoint(0, maxG + 4),
                       new[] { new SKColor(150, 170, 222, 0), new SKColor(132, 154, 212, 105) }, null, SKShaderTileMode.Clamp))
            {
                _fill.Shader = sh;
                cv.DrawRect(-ovL * 1.2f - 1, minG - peak, W + (ovL + ovR) * 1.2f + 2, peak + maxG - minG + 16, _fill);
                _fill.Shader = null;
            }
            cv.Restore();

            // bright rim along the top: where the light falls on the snow
            _line.Color = new SKColor(255, 255, 255, 235);
            _line.StrokeWidth = 1.1f;
            cv.DrawPath(_top, _line);
            _line.Color = new SKColor(255, 255, 255, 70);
            _line.StrokeWidth = 3.2f;
            cv.DrawPath(_top, _line);

            cv.Flush();
            l.Cap = surf.Snapshot();
        }

        /// <summary>Plane flakes, melts, chunks, dust, puffs, then the close out-of-focus flakes on top.</summary>
        public void PaintFront(SKSurface surface, SKCanvas cv, float capsA)
        {
            var fl = Fall.Flakes;
            // the fine flakes and the lingering dust go straight into the pixels (no twinkle), the rest as sprites
            if (_splat.Begin(surface, cv))
            {
                if (FallA > 0)
                    for (int i = 0; i < Fall.Count; i++)
                    {
                        ref var f = ref fl[i];
                        if (f.Band != 1 || f.Sprite != SnowSprites.Flake) continue;
                        // a tumbling flake shows its face and its edge in turn: a slow, soft brightness flutter
                        float face = 0.85f + 0.15f * MathF.Abs(MathF.Cos(f.Rot * 0.5f));
                        _splat.Dot(f.X, f.Y, f.Size, f.A * face * FallA, PlaneTint.Red, PlaneTint.Green, PlaneTint.Blue);
                    }
                for (int i = 0; i < _nMotes; i++)
                {
                    ref var m = ref _motes[i];
                    float t = m.Age / m.Life;
                    float a = m.A0 * Math.Min(1, m.Age / 0.12f) * (t < 0.6f ? 1 : (1 - t) / 0.4f);
                    _splat.Dot(m.X, m.Y, m.Size, a * capsA, PlaneTint.Red, PlaneTint.Green, PlaneTint.Blue);
                }
                _splat.End();
            }
            _batch.Begin(cv);
            if (FallA > 0)
                for (int i = 0; i < Fall.Count; i++)
                {
                    ref var f = ref fl[i];
                    if (f.Band != 1) continue;
                    float face = 0.78f + 0.22f * MathF.Abs(MathF.Cos(f.Rot * 0.8f));
                    float a = f.A * face * FallA;
                    if (f.Sprite != SnowSprites.Flake)
                        _batch.Add(f.Sprite, f.X, f.Y, f.Size * 1.35f, f.Rot, PlaneTint.WithAlpha(A(a)));
                    if (f.Spark > 0)
                    {
                        float k = MathF.Sin(f.Spark / 0.5f * MathF.PI);
                        _batch.Add(SnowSprites.Sparkle, f.X, f.Y, f.Size * (2.2f + 1.6f * k), 0.3f, SKColors.White.WithAlpha(A(k * 0.9f * FallA)));
                    }
                }
            for (int i = 0; i < _nMelts; i++)
            {
                ref var m = ref _melts[i];
                var l = m.L;
                float x = l.X0 + m.Frac * l.Width;
                float t = m.Age / m.Life;
                float y = l.SurfaceY(x) - m.Size * 0.2f * (1 - t);
                _batch.Add(m.Sprite, x, y, m.Size * (1 - 0.45f * t), m.Rot, PlaneTint.WithAlpha(A(m.A0 * (1 - t) * (1 - t) * l.Alpha * capsA)));
            }
            for (int i = 0; i < _nChunks; i++)
            {
                ref var c = ref _chunks[i];
                _batch.Add(c.Sprite, c.X, c.Y, c.Size * 1.6f, c.Rot, SKColors.White.WithAlpha(A(c.A * capsA)));
            }
            for (int i = 0; i < _nPuffs; i++)
            {
                ref var p = ref _puffs[i];
                float t = p.Age / p.Life;
                float a = p.A0 * Math.Min(1, p.Age / 0.07f) * (1 - t) * (1 - t);
                _batch.Add(SnowSprites.Puff, p.X, p.Y, p.Size, 0, new SKColor(246, 250, 255, A(a * capsA)));
            }
            if (FallA > 0)
                for (int i = 0; i < Fall.Count; i++)
                {
                    ref var f = ref fl[i];
                    if (f.Band != 2) continue;
                    _batch.Add(SnowSprites.Bokeh, f.X, f.Y, f.Size, 0, SKColors.White.WithAlpha(A(f.A * FallA)));
                }
            _batch.Flush();
        }

        /// <summary>Sprites drawn since the counter was last read (frame-time tests).</summary>
        public int TakeDrawn() { int d = _batch.Drawn; _batch.Drawn = 0; return d; }
    }
}
