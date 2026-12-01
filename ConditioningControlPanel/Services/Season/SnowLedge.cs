using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;
using SkiaSharp;

namespace ConditioningControlPanel.Services.Season
{
    /// <summary>
    /// Settled snow on one top edge (winter brief lane 1, handoff-1201/WINTER-BRIEF.md): a 1D height map in cells of
    /// <see cref="Cell"/> DIP that flakes deposit into, that slumps toward its neighbours, and that a hover or a click
    /// knocks off as falling chunks. Ported from the owner-approved mockup (xmas/index.src.html, mkLedge / knock /
    /// deposit / relax): uneven drifts at start, drips under the lip, the odd glint. Units are layer DIP; the mockup
    /// worked in screenshot pixels at 125 %, so its lengths come in here times <see cref="P"/>.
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

        /// <summary>Visible part of the edge in layer coords (scroll viewers and clipping parents).</summary>
        public Rect Clip = Rect.Empty;
        public bool Shown;
        public bool Occluded;
        public double LastSeen;
        public FrameworkElement? Element;

        // cached fill shader, rebuilt when the edge moves vertically
        public SKShader? Shader;
        public float ShaderY = float.NaN;

        public struct Drip { public float Frac, L, W; }
        public struct Glint { public int I; public float Ph, Sp; }

        public float Width => X1 - X0;

        public static float MaxHeightFor(float width) => Math.Min(20f, 5f + width * 0.024f);

        public static SnowLedge Create(float x0, float x1, float y, float rh, Random r)
        {
            var l = new SnowLedge { X0 = x0, X1 = x1, Y = y, Rh = rh };
            l.N = CellsFor(x1 - x0);
            l.H = new float[l.N];
            l.MaxH = MaxHeightFor(x1 - x0);
            float fill = r.NextDouble() < 0.2 ? Rnd(r, 0.08f, 0.25f) : Rnd(r, 0.45f, 1f);
            int bumpCount = 2 + r.Next(4);
            var bc = new float[bumpCount]; var bw = new float[bumpCount]; var ba = new float[bumpCount];
            for (int b = 0; b < bumpCount; b++)
            {
                bc[b] = (float)(r.NextDouble() * l.N);
                bw[b] = Rnd(r, 4f, Math.Max(6f, l.N * 0.28f));
                ba[b] = Rnd(r, 0.25f, 0.85f);
            }
            for (int i = 0; i < l.N; i++)
            {
                float v = 0.18f;
                for (int b = 0; b < bumpCount; b++) { float q = (i - bc[b]) / bw[b]; v += ba[b] * MathF.Exp(-(q * q)); }
                v += 0.07f * MathF.Sin(i * 0.9f + x0) + 0.05f * MathF.Sin(i * 2.3f + y);
                l.H[i] = Math.Clamp(v * fill, 0f, 1f) * l.MaxH;
            }
            l.BuildDecor(r);
            return l;
        }

        private void BuildDecor(Random r)
        {
            float w = Width;
            var drips = new List<Drip>();
            int k = Math.Max(1, (int)(w / (55f * P)));
            for (int j = 0; j < k; j++)
                if (r.NextDouble() < 0.7 && w > 24)
                    drips.Add(new Drip { Frac = (float)((10 * P + r.NextDouble() * (w - 20 * P)) / w), L = Rnd(r, 1.5f, 7f) * P, W = Rnd(r, 1.6f, 4f) * P });
            drips.Sort((a, b) => b.Frac.CompareTo(a.Frac));
            Drips = drips.ToArray();
            int g = Math.Max(1, (int)(w / (90f * P)));
            Glints = new Glint[g];
            for (int j = 0; j < g; j++) Glints[j] = new Glint { I = r.Next(N), Ph = (float)(r.NextDouble() * 6.28), Sp = Rnd(r, 0.6f, 1.6f) };
        }

        private static int CellsFor(float width) => Math.Max(3, (int)Math.Ceiling(width / Cell) + 1);

        /// <summary>The element moved or resized: follow it, resampling the profile when the cell count changes.</summary>
        public void Place(float x0, float x1, float y, float rh, Random r)
        {
            bool widthChanged = Math.Abs((x1 - x0) - Width) > 0.5f;
            X0 = x0; X1 = x1; Y = y; Rh = rh;
            if (!widthChanged) return;
            int n = CellsFor(x1 - x0);
            MaxH = MaxHeightFor(x1 - x0);
            if (n != N)
            {
                var old = H; int on = N;
                var h = new float[n];
                for (int i = 0; i < n; i++)
                {
                    float src = on <= 1 ? 0 : i * (on - 1f) / Math.Max(1, n - 1);
                    int a = Math.Min(on - 1, (int)src); int b = Math.Min(on - 1, a + 1); float t = src - a;
                    h[i] = Math.Min(MaxH, on == 0 ? 0 : old[a] * (1 - t) + old[b] * t);
                }
                H = h; N = n;
                BuildDecor(r);
            }
        }

        /// <summary>Knock a share of the snow off. Returns the height removed (sum over cells, DIP).</summary>
        public float Knock(float frac, List<SnowChunk> chunks, bool calm, Random r, int chunkCap)
        {
            float total = 0;
            for (int i = 0; i < N; i++)
            {
                float take = H[i] * frac; total += take;
                if (!calm && i % 2 == 0 && take > 0.7f * P && chunks.Count < chunkCap)
                    chunks.Add(new SnowChunk
                    {
                        X = X0 + i * Cell, Y = Y - H[i] * 0.6f,
                        Vx = (float)(r.NextDouble() - 0.5) * 1.6f * P, Vy = -(float)r.NextDouble() * 1.8f * P,
                        R = Math.Min(4.5f, 0.8f + take / P * 0.3f) * P, A = 1, Color = 0xFFFFFFFF,
                    });
                H[i] -= take;
            }
            return total;
        }

        private static readonly float[] DepositW = { 0.12f, 0.22f, 0.32f, 0.22f, 0.12f };

        public void Deposit(int c, float amt)
        {
            for (int j = -2; j <= 2; j++)
            {
                int i = c + j;
                if (i >= 0 && i < N) H[i] = Math.Min(MaxH, H[i] + amt * DepositW[j + 2]);
            }
        }

        /// <summary>Slump: a step steeper than the angle of repose spills a quarter of the excess sideways.</summary>
        public void Relax()
        {
            const float repose = 1.1f * P;
            var h = H;
            for (int i = 0; i < N - 1; i++)
            {
                float d = h[i] - h[i + 1];
                if (d > repose) { float m = (d - repose) * 0.25f; h[i] -= m; h[i + 1] += m; }
                else if (d < -repose) { float m = (-d - repose) * 0.25f; h[i] += m; h[i + 1] -= m; }
            }
        }

        public float Mean()
        {
            if (N == 0) return 0;
            float s = 0; for (int i = 0; i < N; i++) s += H[i];
            return s / N;
        }

        public void DisposeShader() { Shader?.Dispose(); Shader = null; ShaderY = float.NaN; }

        internal static float Rnd(Random r, float a, float b) => a + (float)r.NextDouble() * (b - a);
    }

    /// <summary>A knocked-off lump of snow or a glitter bit: falls with gravity, drifts with the wind, fades.</summary>
    internal sealed class SnowChunk
    {
        public float X, Y, Vx, Vy, R, A;
        public uint Color;
    }
}
