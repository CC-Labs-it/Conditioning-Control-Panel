using System;

namespace ConditioningControlPanel.Services.Webcam
{
    /// <summary>
    /// Where the head is and how it is turned in one camera frame, in centimetres from the camera. Lays
    /// <see cref="StandardFace"/> over the 468 face points by least squares, so one badly measured point
    /// (a hand, a strand of hair) hardly counts. Camera axes: x right in the picture, y down, z away from it.
    /// </summary>
    public sealed class HeadPlace
    {
        private const int Rounds = 8;             // from a straight start; measured: within 0.01 degrees of the final answer
        private const double DepthWeight = .35;   // the landmark model's depth is rough, but it tells a nod from a lean
        private const double EyeDistance = 6.3;   // cm between the eye middles, the usual adult
        private const double BallBack = .92;      // the eyeball turns about this far behind the line between its corners

        /// <summary>Face axes to camera axes, row by row (x to the person's right in the picture, y down, z away).</summary>
        public double[] Turn { get; }
        /// <summary>The face's own origin, seen from the camera.</summary>
        public double[] Place { get; }
        /// <summary>The camera's focal length and picture middle this was measured with, in pixels.</summary>
        public double Focal { get; }
        public double MiddleX { get; }
        public double MiddleY { get; }

        private HeadPlace(double[] turn, double[] place, double focal, double mx, double my)
            => (Turn, Place, Focal, MiddleX, MiddleY) = (turn, place, focal, mx, my);

        /// <summary>A usual webcam lens. Wide pictures show the whole of it, 4:3 pictures its middle.</summary>
        public static double FocalLength(int width, int height) => width > 1.5 * height ? .74 * width : .95 * width;

        // Points that count, their weights and their place on the face in camera axes.
        private static readonly int[] Used;
        private static readonly double[] Weights, Face;
        private static readonly double WeightSum;
        private static readonly double[] EyeCorners = new double[3];

        static HeadPlace()
        {
            int n = 0;
            for (int i = 0; i < StandardFace.Points; i++) if (StandardFace.Weight(i) > 0) n++;
            Used = new int[n]; Weights = new double[n]; Face = new double[n * 3];
            n = 0;
            for (int i = 0; i < StandardFace.Points; i++)
            {
                double w = StandardFace.Weight(i);
                if (w <= 0) continue;
                var p = OnFace(i);
                Used[n] = i; Weights[n] = w; WeightSum += w;
                for (int k = 0; k < 3; k++) Face[n * 3 + k] = p[k];
                n++;
            }
            foreach (int i in new[] { FaceMeshDetector.LeftEyeOuterIdx, FaceMeshDetector.LeftEyeInnerIdx, FaceMeshDetector.RightEyeOuterIdx, FaceMeshDetector.RightEyeInnerIdx })
                for (int k = 0; k < 3; k++) EyeCorners[k] += OnFace(i)[k] / 4;
        }

        private static double[] OnFace(int i) => new[] { StandardFace.At(i, 0), -StandardFace.At(i, 1), -StandardFace.At(i, 2) };

        /// <summary>Middle between the corners of one eye, on the face (0 = left in the picture, 1 = right).</summary>
        internal static double[] EyeMiddle(int eye)
        {
            var (a, b) = eye == 0
                ? (OnFace(FaceMeshDetector.LeftEyeOuterIdx), OnFace(FaceMeshDetector.LeftEyeInnerIdx))
                : (OnFace(FaceMeshDetector.RightEyeOuterIdx), OnFace(FaceMeshDetector.RightEyeInnerIdx));
            return new[] { (a[0] + b[0]) / 2, (a[1] + b[1]) / 2, (a[2] + b[2]) / 2 };
        }

        private static readonly double[] BetweenEyes = Between();
        private static double[] Between()
        {
            var (a, b) = (EyeMiddle(0), EyeMiddle(1));
            return new[] { (a[0] + b[0]) / 2, (a[1] + b[1]) / 2, (a[2] + b[2]) / 2 + BallBack };
        }

        /// <summary>The point between the eyeballs, seen from the camera: where a look starts.</summary>
        public double[] Eyes() => Seen(BetweenEyes);

        internal double[] Seen(double[] onFace)
        {
            var o = new double[3];
            for (int r = 0; r < 3; r++) o[r] = Turn[r * 3] * onFace[0] + Turn[r * 3 + 1] * onFace[1] + Turn[r * 3 + 2] * onFace[2] + Place[r];
            return o;
        }

        /// <summary>Null when the points do not look like a face in front of a webcam.</summary>
        public static HeadPlace? Fit(float[][] points, float[] depth, int width, int height)
        {
            if (points.Length < StandardFace.Points || depth.Length < StandardFace.Points || width <= 0 || height <= 0) return null;
            double f = FocalLength(width, height), mx = width / 2.0, my = height / 2.0;
            int n = Used.Length;

            // Start: looking straight ahead, tipped as the line through the outer eye corners, as far away as the eyes are apart.
            float[] ro = points[FaceMeshDetector.LeftEyeOuterIdx], ri = points[FaceMeshDetector.LeftEyeInnerIdx],
                    lo = points[FaceMeshDetector.RightEyeOuterIdx], li = points[FaceMeshDetector.RightEyeInnerIdx];
            double apart = Math.Sqrt(Sq((ro[0] + ri[0] - lo[0] - li[0]) / 2.0) + Sq((ro[1] + ri[1] - lo[1] - li[1]) / 2.0));
            if (!(apart > 4)) return null;
            double roll = Math.Atan2(lo[1] - ro[1], lo[0] - ro[0]), c = Math.Cos(roll), s = Math.Sin(roll), far = f * EyeDistance / apart;
            var turn = new[] { c, -s, 0, s, c, 0, 0, 0, 1.0 };
            var place = new[]
            {
                ((ro[0] + ri[0] + lo[0] + li[0]) / 4.0 - mx) / f * far - (c * EyeCorners[0] - s * EyeCorners[1]),
                ((ro[1] + ri[1] + lo[1] + li[1]) / 4.0 - my) / f * far - (s * EyeCorners[0] + c * EyeCorners[1]),
                far - EyeCorners[2],
            };

            double meanDepth = 0;
            for (int m = 0; m < n; m++) meanDepth += depth[Used[m]] * Weights[m] / WeightSum;

            Span<double> a = stackalloc double[36], b = stackalloc double[6], ju = stackalloc double[6], jv = stackalloc double[6];
            var at = new double[n * 3];
            var eu = new double[n]; var ev = new double[n]; var off = new double[n]; var sorted = new double[n];
            for (int round = 0; round < Rounds; round++)
            {
                double mz = 0, mpx = 0, mpy = 0;
                for (int m = 0; m < n; m++)
                {
                    double x = Face[m * 3], y = Face[m * 3 + 1], z = Face[m * 3 + 2];
                    double px = turn[0] * x + turn[1] * y + turn[2] * z, py = turn[3] * x + turn[4] * y + turn[5] * z, pz = turn[6] * x + turn[7] * y + turn[8] * z;
                    at[m * 3] = px; at[m * 3 + 1] = py; at[m * 3 + 2] = pz;
                    double iz = 1 / (pz + place[2]); var seen = points[Used[m]];
                    eu[m] = seen[0] - f * (px + place[0]) * iz - mx;
                    ev[m] = seen[1] - f * (py + place[1]) * iz - my;
                    off[m] = Math.Sqrt(eu[m] * eu[m] + ev[m] * ev[m]);
                    double w = Weights[m] / WeightSum; mz += pz * w; mpx += px * w; mpy += py * w;
                }
                off.CopyTo(sorted, 0); Array.Sort(sorted);
                double fair = (sorted[(n - 1) / 2] + sorted[n / 2]) / 2 * 2.5 + 1e-3, k = f / place[2];
                a.Clear(); b.Clear();
                for (int m = 0; m < n; m++)
                {
                    double px = at[m * 3], py = at[m * 3 + 1], pz = at[m * 3 + 2], one = f / (pz + place[2]);
                    double x = (px + place[0]) / (pz + place[2]), y = (py + place[1]) / (pz + place[2]);
                    ju[0] = -x * py * one; ju[1] = (pz + x * px) * one; ju[2] = -py * one; ju[3] = one; ju[4] = 0; ju[5] = -x * one;
                    jv[0] = (-pz - y * py) * one; jv[1] = y * px * one; jv[2] = px * one; jv[3] = 0; jv[4] = one; jv[5] = -y * one;
                    double g = Weights[m] / Math.Max(1, off[m] / fair);
                    // Depth: only its differences between points say something, and only about the turn.
                    double d0 = (py - mpy) * k * DepthWeight, d1 = -(px - mpx) * k * DepthWeight;
                    double ez = (depth[Used[m]] - meanDepth - (pz - mz) * k) * DepthWeight, w = Weights[m];
                    for (int i = 0; i < 6; i++)
                    {
                        for (int j = 0; j <= i; j++) a[i * 6 + j] += g * (ju[i] * ju[j] + jv[i] * jv[j]);
                        b[i] += g * (eu[m] * ju[i] + ev[m] * jv[i]);
                    }
                    a[0] += w * d0 * d0; a[6] += w * d1 * d0; a[7] += w * d1 * d1;
                    b[0] += w * ez * d0; b[1] += w * ez * d1;
                }
                double trace = 0;
                for (int i = 0; i < 6; i++) trace += a[i * 7];
                for (int i = 0; i < 6; i++) a[i * 7] += 1e-6 * trace;
                if (!Solve6(a, b)) return null;
                turn = Rotate(b, turn);
                for (int i = 0; i < 3; i++) place[i] += b[3 + i];
                if (!(place[2] > 10 && place[2] < 400)) return null;
            }
            return new HeadPlace(turn, place, f, mx, my);
        }

        private static double Sq(double v) => v * v;

        /// <summary>A small turn (axis times angle) after the turn so far.</summary>
        private static double[] Rotate(ReadOnlySpan<double> by, double[] turn)
        {
            double a = Math.Sqrt(by[0] * by[0] + by[1] * by[1] + by[2] * by[2]) + 1e-12, x = by[0] / a, y = by[1] / a, z = by[2] / a, s = Math.Sin(a), c = 1 - Math.Cos(a);
            ReadOnlySpan<double> r = stackalloc double[]
            {
                1 - c * (y * y + z * z), c * x * y - s * z, c * x * z + s * y,
                c * x * y + s * z, 1 - c * (x * x + z * z), c * y * z - s * x,
                c * x * z - s * y, c * y * z + s * x, 1 - c * (x * x + y * y),
            };
            var o = new double[9];
            for (int i = 0; i < 3; i++)
                for (int j = 0; j < 3; j++)
                    o[i * 3 + j] = r[i * 3] * turn[j] + r[i * 3 + 1] * turn[3 + j] + r[i * 3 + 2] * turn[6 + j];
            return o;
        }

        /// <summary>Cholesky on the lower half of a 6x6; the answer replaces <paramref name="b"/>.</summary>
        private static bool Solve6(Span<double> a, Span<double> b)
        {
            for (int i = 0; i < 6; i++)
                for (int j = 0; j <= i; j++)
                {
                    double v = a[i * 6 + j];
                    for (int k = 0; k < j; k++) v -= a[i * 6 + k] * a[j * 6 + k];
                    if (i != j) a[i * 6 + j] = v / a[j * 7];
                    else if (v > 0) a[i * 7] = Math.Sqrt(v);
                    else return false;   // also not a number
                }
            for (int i = 0; i < 6; i++) { for (int k = 0; k < i; k++) b[i] -= a[i * 6 + k] * b[k]; b[i] /= a[i * 7]; }
            for (int i = 5; i >= 0; i--) { for (int k = i + 1; k < 6; k++) b[i] -= a[k * 6 + i] * b[k]; b[i] /= a[i * 7]; }
            return true;
        }
    }
}
