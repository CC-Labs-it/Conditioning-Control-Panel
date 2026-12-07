using System;
using System.Collections.Generic;

namespace ConditioningControlPanel.Services.Season
{
    /// <summary>One falling flake (struct, kept in a plain array: thousands are stepped every frame).</summary>
    internal struct SnowFlake
    {
        public float X, Y, Z, Size, Vx, Vy, Ph, Fq, Amp, Rot, Spin, A, Spark;
        public byte Band, Sprite;
        public bool Land;
    }

    /// <summary>
    /// The air the snow falls through (snow v2, owner 2026-12-01: "real snow, turbulence, not a sine"): a slow drift,
    /// a curl-noise turbulence field evaluated on a coarse grid once a frame and sampled bilinearly by every particle,
    /// and gust FRONTS that enter from one side and sweep across the window, so a gust is seen travelling: flakes ahead
    /// of the front still fall calm while the ones behind it are already blown. Raises <see cref="SeasonCues.Gust"/>
    /// when a front starts. Pure maths, no WPF, no Skia. Units: layer DIP and seconds.
    /// </summary>
    internal sealed class SnowWind
    {
        private readonly Random _r;
        private readonly float _seed;
        private float _w = 1, _h = 1, _cs = 100;
        private int _gx, _gy;
        private float[] _psi = Array.Empty<float>(), _vx = Array.Empty<float>(), _vy = Array.Empty<float>();
        private float _bx;

        // gust front
        public bool GustOn;
        private int _dir;
        private float _gs, _gSpeed, _gRamp, _gStartX;
        private double _gT0, _gHoldUntil = double.MaxValue, _gNext;
        private float _gEnv;

        public SnowWind(Random r, double now)
        {
            _r = r;
            _seed = (float)(r.NextDouble() * 200);
            _gNext = now + 4 + r.NextDouble() * 4;
        }

        /// <summary>Gust strength now, 0..1 (sounds and tests).</summary>
        public float GustLevel => GustOn ? _gEnv * _gs / 170f : 0;

        public void Step(double now, float dt, float w, float h, bool falling)
        {
            _w = Math.Max(1, w); _h = Math.Max(1, h);
            float t = (float)now;
            _bx = 9f * MathF.Sin(t * 0.07f + _seed) + 6f * MathF.Sin(t * 0.023f + 1.3f);

            // turbulence grid: stream function psi on the nodes, velocity = curl(psi) by central differences
            _cs = Math.Max(48f, Math.Max(_w, _h) / 22f);
            int gx = (int)Math.Ceiling(_w / _cs) + 3, gy = (int)Math.Ceiling(_h / _cs) + 3;
            if (gx != _gx || gy != _gy)
            {
                _gx = gx; _gy = gy;
                _psi = new float[gx * gy]; _vx = new float[gx * gy]; _vy = new float[gx * gy];
            }
            for (int j = 0; j < gy; j++)
                for (int i = 0; i < gx; i++)
                {
                    float x = (i - 1) * _cs, y = (j - 1) * _cs;
                    _psi[j * gx + i] = Noise(x / 380f, y / 380f, t * 0.10f + _seed)
                                     + 0.45f * Noise(x / 150f + 31, y / 150f + 17, t * 0.22f + _seed * 0.5f);
                }
            const float T = 24f; // turbulence speed scale, DIP/s
            float k = T * 380f / (2 * _cs);
            for (int j = 1; j < gy - 1; j++)
                for (int i = 1; i < gx - 1; i++)
                {
                    int c = j * gx + i;
                    _vx[c] = (_psi[c + gx] - _psi[c - gx]) * k;
                    _vy[c] = -(_psi[c + 1] - _psi[c - 1]) * k * 0.55f;
                }

            // gust fronts
            if (!GustOn && falling && now >= _gNext)
            {
                GustOn = true;
                _dir = _r.NextDouble() < 0.5 ? -1 : 1;
                _gs = 60 + (float)_r.NextDouble() * 110;
                _gSpeed = 380 + (float)_r.NextDouble() * 380;
                _gRamp = 160 + (float)_r.NextDouble() * 200;
                _gStartX = _dir > 0 ? -_gRamp : _w + _gRamp;
                _gT0 = now;
                _gHoldUntil = double.MaxValue;
                _gEnv = 1;
                try { SeasonCues.RaiseGust(Math.Clamp(_gs / 170f, 0, 1)); } catch { }
            }
            if (GustOn)
            {
                float fx = FrontX(now);
                bool crossed = _dir > 0 ? fx - _gRamp > _w : fx + _gRamp < 0;
                if (crossed && _gHoldUntil == double.MaxValue) _gHoldUntil = now + 0.8 + _r.NextDouble() * 2.2;
                if (now > _gHoldUntil || !falling) _gEnv -= dt / 1.3f;
                if (_gEnv <= 0)
                {
                    GustOn = false; _gEnv = 0;
                    _gNext = now + 5 + _r.NextDouble() * 9;
                }
            }
        }

        private float FrontX(double now) => _gStartX + _dir * _gSpeed * (float)(now - _gT0);

        /// <summary>Wind at a layer point: drift + turbulence + gust, DIP/s.</summary>
        public void At(float x, float y, double now, out float vx, out float vy)
        {
            float fx = (x / _cs) + 1, fy = (y / _cs) + 1;
            if (fx < 0) fx = 0; else if (fx > _gx - 1.001f) fx = _gx - 1.001f;
            if (fy < 0) fy = 0; else if (fy > _gy - 1.001f) fy = _gy - 1.001f;
            int i = (int)fx, j = (int)fy; float u = fx - i, v = fy - j;
            int c = j * _gx + i;
            if (_vx.Length == 0) { vx = _bx; vy = 0; return; }
            float a = _vx[c] + (_vx[c + 1] - _vx[c]) * u, b = _vx[c + _gx] + (_vx[c + _gx + 1] - _vx[c + _gx]) * u;
            vx = _bx + a + (b - a) * v;
            a = _vy[c] + (_vy[c + 1] - _vy[c]) * u; b = _vy[c + _gx] + (_vy[c + _gx + 1] - _vy[c + _gx]) * u;
            vy = a + (b - a) * v;
            if (GustOn)
            {
                float behind = (FrontX(now) - x) * _dir;
                if (behind > 0)
                {
                    float ramp = behind >= _gRamp ? 1 : Smooth(behind / _gRamp);
                    float g = _gs * ramp * _gEnv * (0.78f + 0.22f * MathF.Sin(y * 0.011f + (float)now * 2.1f + _seed));
                    vx += _dir * g;
                    // the leading edge lifts the air a little, the body pushes it down: a visible roll
                    vy += (ramp < 1 ? -0.22f : 0.08f) * g;
                }
            }
        }

        // ---- the pointer's wake (owner 2026-12-01: "visibly being displaced on hover") ----
        public bool PtrOn;
        public float Px, Py, Pvx, Pvy;
        private struct Eddy { public float X, Y, S, Age, Life; }
        private readonly Eddy[] _eddies = new Eddy[32];
        private int _nEddies;
        private double _nextEddy;
        private float _eddySide = 1;
        public const float WakeR = 105f;

        /// <summary>Follow the pointer once a frame: its smoothed velocity, and the short-lived eddies it sheds
        /// behind it while it moves (alternating sides, like a stick drawn through water).</summary>
        public void Pointer(bool inside, float x, float y, float dt, double now)
        {
            if (!inside) { PtrOn = false; Pvx = Pvy = 0; }
            else
            {
                if (PtrOn && dt > 0)
                {
                    float vx = Math.Clamp((x - Px) / dt, -1600, 1600), vy = Math.Clamp((y - Py) / dt, -1600, 1600);
                    float k = Math.Min(1, dt * 14);
                    Pvx += (vx - Pvx) * k; Pvy += (vy - Pvy) * k;
                }
                PtrOn = true; Px = x; Py = y;
            }
            for (int i = _nEddies - 1; i >= 0; i--)
            {
                _eddies[i].Age += dt;
                if (_eddies[i].Age >= _eddies[i].Life) _eddies[i] = _eddies[--_nEddies];
            }
            float sp = MathF.Sqrt(Pvx * Pvx + Pvy * Pvy);
            if (PtrOn && sp > 70 && now >= _nextEddy && _nEddies < _eddies.Length)
            {
                _nextEddy = now + 0.055;
                float ux = Pvx / sp, uy = Pvy / sp, nx = -uy, ny = ux;
                _eddySide = -_eddySide;
                float str = Math.Min(1f, sp / 650f) * 150f;
                _eddies[_nEddies++] = new Eddy
                {
                    X = x - ux * 34 + nx * 24 * _eddySide, Y = y - uy * 34 + ny * 24 * _eddySide,
                    S = str * _eddySide, Life = 0.6f + (float)_r.NextDouble() * 0.5f,
                };
            }
        }

        public bool Stirring => PtrOn || _nEddies > 0;

        /// <summary>The pointer's own push: flakes part around it radially, are dragged along its path, and swirl
        /// in the eddies left behind. Added straight to a particle's motion (DIP/s), not through the slow air.</summary>
        public void Local(float x, float y, out float vx, out float vy)
        {
            vx = vy = 0;
            if (PtrOn)
            {
                float dx = x - Px, dy = y - Py, r2 = dx * dx + dy * dy;
                if (r2 < WakeR * WakeR && r2 > 0.25f)
                {
                    float r = MathF.Sqrt(r2), k = 1 - r / WakeR; k *= k;
                    vx += dx / r * 190f * k + Pvx * 0.6f * k;
                    vy += dy / r * 190f * k + Pvy * 0.6f * k;
                }
            }
            const float rc = 42f;
            for (int i = 0; i < _nEddies; i++)
            {
                ref var e = ref _eddies[i];
                float dx = x - e.X, dy = y - e.Y, r2 = dx * dx + dy * dy;
                if (r2 > 9 * rc * rc || r2 < 0.25f) continue;
                float r = MathF.Sqrt(r2), q = r / rc, life = 1 - e.Age / e.Life;
                float vt = e.S * life * life * 2.33f * q * MathF.Exp(-q * q);
                vx += -dy / r * vt; vy += dx / r * vt;
            }
        }

        private static float Smooth(float t) => t * t * (3 - 2 * t);

        // ---- 3D value noise (hash lattice, quintic fade) ----
        private static float Hash(int x, int y, int z)
        {
            unchecked
            {
                uint h = (uint)(x * 374761393 + y * 668265263 + z * 2147483647);
                h = (h ^ (h >> 13)) * 1274126177u;
                h ^= h >> 16;
                return (h & 0xFFFFFF) / (float)0xFFFFFF * 2f - 1f;
            }
        }

        private static float Fade(float t) => t * t * t * (t * (t * 6 - 15) + 10);

        internal static float Noise(float x, float y, float z)
        {
            int xi = (int)MathF.Floor(x), yi = (int)MathF.Floor(y), zi = (int)MathF.Floor(z);
            float xf = x - xi, yf = y - yi, zf = z - zi;
            float u = Fade(xf), v = Fade(yf), w = Fade(zf);
            float L(float a, float b, float t) => a + (b - a) * t;
            float x00 = L(Hash(xi, yi, zi), Hash(xi + 1, yi, zi), u);
            float x10 = L(Hash(xi, yi + 1, zi), Hash(xi + 1, yi + 1, zi), u);
            float x01 = L(Hash(xi, yi, zi + 1), Hash(xi + 1, yi, zi + 1), u);
            float x11 = L(Hash(xi, yi + 1, zi + 1), Hash(xi + 1, yi + 1, zi + 1), u);
            return L(L(x00, x10, v), L(x01, x11, v), w);
        }
    }

    /// <summary>
    /// The falling snow (snow v2): three depth bands with parallax. Band 0 is far dust (tiny, dim, blue, slow, barely
    /// moved by the wind), band 1 the flakes on the window's plane (soft discs, fluffy clumps and the odd crystal that
    /// flutter, glide and tumble, and that land on edges), band 2 a few large out-of-focus flakes close to the glass
    /// (depth-of-field discs, fast, pushed hardest). Spawn positions follow a slow noise field so the density is patchy.
    /// Counts follow the window's DIP area times <see cref="Density"/>.
    /// </summary>
    internal sealed class SnowFall
    {
        public SnowFlake[] Flakes = new SnowFlake[1024];
        public int Count;
        public readonly SnowWind Wind;
        public float Density = 1f;
        private readonly Random _r;
        private readonly float _seed;
        private int _want0, _want1, _want2;
        private double _nextSpark;

        /// <summary>Per DIP megapixel at density 1: far dust, plane flakes, close flakes.</summary>
        public const float Dust = 365, Plane = 340, Close = 4;   // owner: "a tiny bit less" (85 %)
        /// <summary>The "Heavy snow" density (Settings): measured under 8 ms a frame at 1440p on the offscreen test.</summary>
        public const float Heavy = 2f;

        public SnowFall(Random r, double now)
        {
            _r = r;
            _seed = (float)(r.NextDouble() * 100);
            Wind = new SnowWind(r, now);
        }

        public static (int dust, int plane, int close) WantFor(double w, double h, float density)
        {
            double mp = Math.Max(0, w) * Math.Max(0, h) / 1e6;
            return ((int)(Dust * mp * density), (int)(Plane * mp * density), Math.Min(70, (int)Math.Ceiling(Close * mp * density)));
        }

        private float R(float a, float b) => a + (float)_r.NextDouble() * (b - a);

        private float SpawnX(float w, double now)
        {
            for (int k = 0; k < 8; k++)
            {
                float x = (float)_r.NextDouble() * (w + 120) - 60;
                double n = 0.5 + 0.5 * Math.Sin(x * 0.0034 + now * 0.11 + _seed) * Math.Sin(x * 0.0013 - now * 0.05 + _seed * 2);
                if (_r.NextDouble() < 0.3 + 0.7 * n * n) return x;
            }
            return (float)_r.NextDouble() * w;
        }

        private void Make(ref SnowFlake f, byte band, float w, float h, bool top, double now)
        {
            f = default;
            f.Band = band;
            switch (band)
            {
                case 0:
                    f.Z = R(0f, 0.3f); f.Size = R(0.6f, 1.2f); f.Vy = R(13f, 26f); f.A = R(0.25f, 0.5f);
                    f.Amp = R(2f, 6f); f.Fq = R(0.6f, 1.6f); f.Sprite = (byte)SnowSprites.Flake;
                    break;
                case 1:
                {
                    // mostly clearly visible soft flakes, about one in seven a big clump
                    // fine powder: most flakes 1.6 to 3 DIP, a few larger, a rare clump
                    double u = _r.NextDouble();
                    f.Z = R(0.38f, 0.75f); f.Size = u < 0.85 ? R(1f, 2.2f) : u < 0.99 ? R(2.2f, 3.4f) : R(5f, 7f); f.Vy = 30f + f.Size * 4f + R(-6f, 10f); f.A = R(0.75f, 1f);
                    f.Amp = R(7f, 22f); f.Fq = R(1.1f, 3.2f); f.Spin = R(-1.2f, 1.2f); f.Rot = R(0, 6.28f);
                    f.Land = f.Z < 0.47f;   // about a quarter: the rest pass in front of the edges, so the snow below a row of cards stays dense
                    f.Sprite = f.Size < 4.2f ? (byte)SnowSprites.Flake
                             : _r.NextDouble() < 0.3 ? (byte)(SnowSprites.Crystal0 + _r.Next(2))
                             : (byte)(SnowSprites.Clump0 + _r.Next(3));
                    break;
                }
                default:
                    f.Z = R(0.85f, 1f); f.Size = R(16f, 38f); f.Vy = R(95f, 165f); f.A = R(0.1f, 0.2f);
                    f.Amp = R(10f, 26f); f.Fq = R(0.6f, 1.4f); f.Sprite = (byte)SnowSprites.Bokeh;
                    break;
            }
            f.Ph = R(0, 6.28f);
            f.X = SpawnX(w, now);
            f.Y = top ? -f.Size - (float)_r.NextDouble() * 80 : (float)_r.NextDouble() * h;
            f.Vx = 0;
        }

        /// <summary>
        /// Step every flake. <paramref name="spawn"/> false lets no new flake in. Landing flakes call
        /// <paramref name="land"/> with the ledge and x; it returns true when the flake was taken.
        /// </summary>
        public void Step(double now, float dt, float w, float h, bool spawn, bool start,
                         bool mouseInside, float mx, float my, Func<float, float, float, int, bool>? land)
        {
            Wind.Step(now, dt, w, h, spawn);
            var (w0, w1, w2) = WantFor(w, h, Density);
            _want0 = w0; _want1 = w1; _want2 = w2;
            int want = w0 + w1 + w2;
            if (Flakes.Length < want) Array.Resize(ref Flakes, want + 256);

            if (spawn)
            {
                int c0 = 0, c1 = 0, c2 = 0;
                for (int i = 0; i < Count; i++) { var b = Flakes[i].Band; if (b == 0) c0++; else if (b == 1) c1++; else c2++; }
                while (c0 < w0 && Count < Flakes.Length) { Make(ref Flakes[Count++], 0, w, h, !start, now); c0++; }
                while (c1 < w1 && Count < Flakes.Length) { Make(ref Flakes[Count++], 1, w, h, !start, now); c1++; }
                while (c2 < w2 && Count < Flakes.Length) { Make(ref Flakes[Count++], 2, w, h, !start, now); c2++; }

                // light catching: now and then one flake in the light turns its face and flashes, about once a second
                if (now >= _nextSpark && Count > 0)
                {
                    _nextSpark = now + 0.3 + _r.NextDouble() * 1.1;
                    for (int tries = 0; tries < 12; tries++)
                    {
                        int i = _r.Next(Count);
                        if (Flakes[i].Band >= 1 && Flakes[i].Size > 3f && Flakes[i].Spark <= 0) { Flakes[i].Spark = 0.5f; break; }
                    }
                }
            }

            bool stirring = Wind.Stirring;
            for (int i = Count - 1; i >= 0; i--)
            {
                ref var f = ref Flakes[i];
                float d = 0.3f + 1.3f * f.Z;           // parallax: nearer moves more
                f.Ph += f.Fq * dt;
                Wind.At(f.X, f.Y, now, out float wx, out float wy);
                float resp = 1.4f + 3.5f / (1f + f.Size * 0.4f);   // light flakes answer the air fast
                f.Vx += (wx * d - f.Vx) * Math.Min(1f, dt * resp);
                float lx = 0, ly = 0;
                if (stirring)
                {
                    // the pointer's wake: straight into the motion, a share kept as momentum so flakes swirl on after
                    Wind.Local(f.X, f.Y, out lx, out ly);
                    float bw = f.Band == 2 ? 0.3f : f.Band == 0 ? 0.6f : 1f;
                    lx *= bw; ly *= bw;
                    f.Vx += lx * dt * 1.5f;
                }
                float sway = MathF.Sin(f.Ph) * f.Amp * d;
                float glide = 1f + 0.24f * MathF.Cos(2 * f.Ph);
                float py = f.Y;
                f.X += (f.Vx + sway + lx) * dt;
                f.Y += (f.Vy * glide + wy * d + ly) * dt;
                f.Rot += (f.Spin + 0.9f * MathF.Cos(f.Ph)) * dt;
                if (f.Spark > 0) f.Spark -= dt;

                if (f.X < -60) f.X += w + 120; else if (f.X > w + 60) f.X -= w + 120;
                bool gone = f.Y > h + f.Size + 4 || f.Y < -260;
                if (!gone && f.Land && land != null && land(f.X, py, f.Y, i)) gone = true;
                if (gone)
                {
                    int bandWant = f.Band == 0 ? _want0 : f.Band == 1 ? _want1 : _want2;
                    // recycled at the top, unless the window shrank or Heavy snow was switched off
                    if (spawn && bandWant > 0 && Count <= want) Make(ref f, f.Band, w, h, true, now);
                    else { Flakes[i] = Flakes[--Count]; }
                }
            }
        }

        public void Clear() { Count = 0; }
    }
}
