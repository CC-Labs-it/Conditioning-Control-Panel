using System;

namespace ConditioningControlPanel.Services.Webcam
{
    /// <summary>
    /// One eye cut out of a camera frame as if the camera looked straight at it: level with the head and always
    /// the same size, however the person sits. <see cref="Numbers"/> then turns it into a short row of numbers that
    /// a lamp or a dim room hardly changes, and that is all <see cref="GazeModel"/> ever compares. The cut-out itself
    /// is gone with its frame; nothing keeps it.
    /// </summary>
    internal static class EyePicture
    {
        public const int Width = 104, Height = 60, Size = Width * Height;
        private const double PerCm = 24;          // so 4.3 x 2.5 cm of the face
        private const int Across = 26, Down = 15, Rim = 3;
        /// <summary>How many numbers describe one eye.</summary>
        public const int Count = Across * Down;

        /// <summary>Cuts eye 0 (left in the picture) or 1 out of a BGR frame, in grey.</summary>
        public static byte[] Cut(ReadOnlySpan<byte> bgr, int width, int height, int stride, HeadPlace head, int eye)
        {
            var c = head.Seen(HeadPlace.EyeMiddle(eye));
            double far = Math.Sqrt(c[0] * c[0] + c[1] * c[1] + c[2] * c[2]);
            double zx = c[0] / far, zy = c[1] / far, zz = c[2] / far;                                 // towards the eye
            double hx = head.Turn[0], hy = head.Turn[3], hz = head.Turn[6];                           // along the head's own level
            double yx = zy * hz - zz * hy, yy = zz * hx - zx * hz, yz = zx * hy - zy * hx, yl = Math.Sqrt(yx * yx + yy * yy + yz * yz);
            yx /= yl; yy /= yl; yz /= yl;
            double xx = yy * zz - yz * zy, xy = yz * zx - yx * zz, xz = yx * zy - yy * zx;
            var cut = new byte[Size];
            double unit = 1 / (PerCm * far);
            Span<double> wx = stackalloc double[4], wy = stackalloc double[4];
            for (int v = 0, i = 0; v < Height; v++)
                for (int u = 0; u < Width; u++, i++)
                {
                    double a = (u - (Width - 1) / 2.0) * unit, b = (v - (Height - 1) / 2.0) * unit, rz = xz * a + yz * b + zz;
                    double sx = head.Focal * (xx * a + yx * b + zx) / rz + head.MiddleX, sy = head.Focal * (xy * a + yy * b + zy) / rz + head.MiddleY;
                    if (!(Math.Abs(sx) < 1e6 && Math.Abs(sy) < 1e6)) continue;
                    int x0 = (int)Math.Floor(sx), y0 = (int)Math.Floor(sy);
                    Cubic(sx - x0, wx); Cubic(sy - y0, wy);
                    double grey = 0;
                    for (int q = 0; q < 4; q++)
                    {
                        int row = Math.Clamp(y0 - 1 + q, 0, height - 1) * stride;
                        double line = 0;
                        for (int p = 0; p < 4; p++)
                        {
                            int at = row + Math.Clamp(x0 - 1 + p, 0, width - 1) * 3;
                            line += wx[p] * (.114 * bgr[at] + .587 * bgr[at + 1] + .299 * bgr[at + 2]);
                        }
                        grey += wy[q] * line;
                    }
                    cut[i] = (byte)Math.Clamp(grey + .5, 0, 255);
                }
            return cut;
        }

        /// <summary>The same eye as if the head had been measured a little wrong: moved by (dx, dy) cm and scaled.
        /// Learning these too makes such mistakes, which every frame has, stop to matter.</summary>
        public static byte[] CutWrong(byte[] cut, double dx, double dy, double scale)
        {
            var o = new byte[Size];
            for (int v = 0, i = 0; v < Height; v++)
            {
                double sy = (v - (Height - 1) / 2.0) * scale + dy * PerCm + (Height - 1) / 2.0;
                int y0 = (int)Math.Floor(sy), ya = Math.Clamp(y0, 0, Height - 1) * Width, yb = Math.Clamp(y0 + 1, 0, Height - 1) * Width; double fy = sy - y0;
                for (int u = 0; u < Width; u++, i++)
                {
                    double sx = (u - (Width - 1) / 2.0) * scale + dx * PerCm + (Width - 1) / 2.0;
                    int x0 = (int)Math.Floor(sx), xa = Math.Clamp(x0, 0, Width - 1), xb = Math.Clamp(x0 + 1, 0, Width - 1); double fx = sx - x0;
                    o[i] = (byte)((1 - fy) * ((1 - fx) * cut[ya + xa] + fx * cut[ya + xb]) + fy * ((1 - fx) * cut[yb + xa] + fx * cut[yb + xb]) + .5);
                }
            }
            return o;
        }

        private static void Cubic(double x, Span<double> w)
        {
            const double A = -.75;
            w[0] = ((A * (x + 1) - 5 * A) * (x + 1) + 8 * A) * (x + 1) - 4 * A;
            w[1] = ((A + 2) * x - (A + 3)) * x * x + 1;
            w[2] = ((A + 2) * (1 - x) - (A + 3)) * (1 - x) * (1 - x) + 1;
            w[3] = 1 - w[0] - w[1] - w[2];
        }

        // Every step but the last is a fixed weighted sum along rows and columns, so each is one small table.
        private const int W = Across + 2 * Rim, H = Down + 2 * Rim;
        private static readonly float[] LogOf = Logs();
        private static readonly float[] SmallX = Shrink(Width, W), SmallY = Shrink(Height, H);
        private static readonly float[] SlowX = Blur(W, 2.9), SlowY = Blur(H, 2.9), AroundX = Blur(W, 4.5), AroundY = Blur(H, 4.5);

        /// <summary>Brightness as a logarithm, made small, without its slope and its slow part, over how lively
        /// it is around there; then the rim is dropped and the row is centred and brought to length one.</summary>
        public static void Numbers(byte[] cut, Span<float> into)
        {
            var light = new float[Size];
            for (int i = 0; i < Size; i++) light[i] = LogOf[cut[i]];
            var q = Apply(light, Width, Height, SmallX, W, SmallY, H);

            // The flat board of light that fits best.
            double mean = 0, tx = 0, ty = 0, xx = 0, yy = 0;
            for (int y = 0; y < H; y++)
                for (int x = 0; x < W; x++)
                {
                    double px = 2.0 * x / (W - 1) - 1, py = 2.0 * y / (H - 1) - 1, v = q[y * W + x];
                    mean += v; tx += v * px; ty += v * py; xx += px * px; yy += py * py;
                }
            mean /= W * H; tx /= xx; ty /= yy;
            for (int y = 0; y < H; y++)
                for (int x = 0; x < W; x++)
                    q[y * W + x] -= (float)(mean + tx * (2.0 * x / (W - 1) - 1) + ty * (2.0 * y / (H - 1) - 1));

            var slow = Apply(q, W, H, SlowX, W, SlowY, H);
            var lively = new float[W * H];
            for (int i = 0; i < q.Length; i++) { q[i] -= slow[i]; lively[i] = q[i] * q[i]; }
            var around = Apply(lively, W, H, AroundX, W, AroundY, H);

            double sum = 0, squares = 0;
            for (int y = 0, i = 0; y < Down; y++)
                for (int x = 0; x < Across; x++, i++)
                {
                    int at = (y + Rim) * W + x + Rim;
                    float v = q[at] / (MathF.Sqrt(Math.Max(around[at], 0)) + .03f);
                    into[i] = v; sum += v; squares += v * v;
                }
            double m = sum / Count, scale = 1 / ((Math.Sqrt(Math.Max(squares / Count - m * m, 0)) + 1e-3) * Math.Sqrt(Count));
            for (int i = 0; i < Count; i++) into[i] = (float)((into[i] - m) * scale);
        }

        private static float[] Apply(float[] picture, int w, int h, float[] tableX, int toW, float[] tableY, int toH)
        {
            Span<float> row = stackalloc float[w];
            var o = new float[toH * toW];
            for (int y = 0; y < toH; y++)
            {
                row.Clear();
                for (int k = 0; k < h; k++)
                    if (tableY[y * h + k] is not 0 and var t) Dense.Add(row, picture.AsSpan(k * w, w), t);
                for (int x = 0; x < toW; x++) o[y * toW + x] = Dense.Dot(tableX.AsSpan(x * w, w), row);
            }
            return o;
        }

        private static float[] Logs()
        {
            var o = new float[256];
            for (int i = 0; i < 256; i++) o[i] = MathF.Log(i + 6);
            return o;
        }

        /// <summary>A bell-shaped average of <paramref name="sigma"/> pixels; the edge pixel goes on outside.</summary>
        private static float[] Blur(int n, double sigma)
        {
            int reach = ((int)Math.Round(sigma * 8 + 1) | 1) / 2;
            var bell = new double[2 * reach + 1]; double sum = 0;
            for (int k = -reach; k <= reach; k++) sum += bell[k + reach] = Math.Exp(-k * k / (2 * sigma * sigma));
            var t = new float[n * n];
            for (int i = 0; i < n; i++)
                for (int k = -reach; k <= reach; k++) t[i * n + Math.Clamp(i + k, 0, n - 1)] += (float)(bell[k + reach] / sum);
            return t;
        }

        /// <summary>A light blur, then each new pixel the average of what it covers.</summary>
        private static float[] Shrink(int from, int to)
        {
            var soft = Blur(from, 1.0); var t = new float[to * from]; double step = (double)from / to;
            for (int i = 0; i < to; i++)
                for (int k = 0; k < from; k++)
                {
                    double part = (Math.Min(k + 1, (i + 1) * step) - Math.Max(k, i * step)) / step;
                    if (part <= 0) continue;
                    for (int j = 0; j < from; j++) t[i * from + j] += (float)(part * soft[k * from + j]);
                }
            return t;
        }
    }
}
