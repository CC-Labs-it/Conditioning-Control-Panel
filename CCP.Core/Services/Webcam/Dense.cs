using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.InteropServices;

namespace ConditioningControlPanel.Services.Webcam
{
    /// <summary>The little matrix arithmetic <see cref="GazeModel"/> needs. Matrices are row by row in one array.</summary>
    internal static class Dense
    {
        public static float Dot(ReadOnlySpan<float> a, ReadOnlySpan<float> b)
        {
            var va = MemoryMarshal.Cast<float, Vector<float>>(a); var vb = MemoryMarshal.Cast<float, Vector<float>>(b);
            var s0 = Vector<float>.Zero; var s1 = Vector<float>.Zero; int i = 0;
            for (; i + 1 < va.Length; i += 2) { s0 += va[i] * vb[i]; s1 += va[i + 1] * vb[i + 1]; }
            if (i < va.Length) { s0 += va[i] * vb[i]; i++; }
            float s = Vector.Sum(s0 + s1);
            for (int k = i * Vector<float>.Count; k < a.Length; k++) s += a[k] * b[k];
            return s;
        }

        public static double Dot(ReadOnlySpan<double> a, ReadOnlySpan<double> b)
        {
            var va = MemoryMarshal.Cast<double, Vector<double>>(a); var vb = MemoryMarshal.Cast<double, Vector<double>>(b);
            var s0 = Vector<double>.Zero; var s1 = Vector<double>.Zero; int i = 0;
            for (; i + 1 < va.Length; i += 2) { s0 += va[i] * vb[i]; s1 += va[i + 1] * vb[i + 1]; }
            if (i < va.Length) { s0 += va[i] * vb[i]; i++; }
            double s = Vector.Sum(s0 + s1);
            for (int k = i * Vector<double>.Count; k < a.Length; k++) s += a[k] * b[k];
            return s;
        }

        /// <summary>to += by * from</summary>
        public static void Add(Span<float> to, ReadOnlySpan<float> from, float by)
        {
            var vt = MemoryMarshal.Cast<float, Vector<float>>(to); var vf = MemoryMarshal.Cast<float, Vector<float>>(from); var v = new Vector<float>(by);
            for (int i = 0; i < vt.Length; i++) vt[i] += v * vf[i];
            for (int k = vt.Length * Vector<float>.Count; k < to.Length; k++) to[k] += by * from[k];
        }

        /// <summary>to += by * from</summary>
        private static void Add(Span<double> to, ReadOnlySpan<double> from, double by)
        {
            var vt = MemoryMarshal.Cast<double, Vector<double>>(to); var vf = MemoryMarshal.Cast<double, Vector<double>>(from); var v = new Vector<double>(by);
            for (int i = 0; i < vt.Length; i++) vt[i] += v * vf[i];
            for (int k = vt.Length * Vector<double>.Count; k < to.Length; k++) to[k] += by * from[k];
        }

        /// <summary>The lower half of a symmetric matrix becomes its Cholesky factor. False when it is not positive definite.</summary>
        public static bool Cholesky(double[] a, int n)
        {
            for (int i = 0; i < n; i++)
            {
                var row = a.AsSpan(i * n, n);
                for (int j = 0; j < i; j++) row[j] = (row[j] - Dot(row[..j], a.AsSpan(j * n, j))) / a[j * n + j];
                double v = row[i] - Dot(row[..i], row[..i]);
                if (!(v > 0)) return false;
                row[i] = Math.Sqrt(v);
            }
            return true;
        }

        /// <summary>b becomes L⁻¹ b, for a b of <paramref name="columns"/> columns.</summary>
        public static void Forward(double[] l, int n, double[] b, int columns)
        {
            for (int i = 0; i < n; i++)
            {
                var row = b.AsSpan(i * columns, columns);
                for (int k = 0; k < i; k++) Add(row, b.AsSpan(k * columns, columns), -l[i * n + k]);
                for (int k = 0; k < columns; k++) row[k] /= l[i * n + i];
            }
        }

        /// <summary>b becomes L⁻ᵀ b.</summary>
        public static void Backward(double[] l, int n, double[] b, int columns)
        {
            for (int i = n - 1; i >= 0; i--)
            {
                var row = b.AsSpan(i * columns, columns);
                for (int k = 0; k < columns; k++) row[k] /= l[i * n + i];
                for (int k = 0; k < i; k++) Add(b.AsSpan(k * columns, columns), row, -l[i * n + k]);
            }
        }

        public static void Solve(double[] l, int n, double[] b, int columns) { Forward(l, n, b, columns); Backward(l, n, b, columns); }

        public static double[] Transpose(double[] a, int rows, int columns)
        {
            var o = new double[rows * columns];
            for (int i = 0; i < rows; i++) for (int j = 0; j < columns; j++) o[j * rows + i] = a[i * columns + j];
            return o;
        }

        /// <summary>The <paramref name="most"/> strongest directions of a matrix: right and left, one direction per row, and their sizes.</summary>
        public static (double[] Right, double[] Left, double[] Size) Strongest(double[] a, int rows, int columns, int most)
        {
            int k = Math.Min(most + 10, Math.Min(rows, columns));
            var random = new Random(1); var right = new double[k * columns]; var left = new double[k * rows];
            for (int i = 0; i < right.Length; i++) right[i] = random.NextDouble() - .5;
            Straighten(right, k, columns);
            for (int round = 0; round < 12; round++)
            {
                Times();
                Array.Clear(right);
                for (int q = 0; q < k; q++) for (int r = 0; r < rows; r++) Add(right.AsSpan(q * columns, columns), a.AsSpan(r * columns, columns), left[q * rows + r]);
                Straighten(right, k, columns);
            }
            Times();
            // Turn them against each other until the left ones are square too: their lengths are then the sizes.
            for (int sweep = 0; sweep < 12; sweep++)
            {
                bool still = true;
                for (int p = 0; p < k; p++)
                    for (int q = p + 1; q < k; q++)
                    {
                        Span<double> lp = left.AsSpan(p * rows, rows), lq = left.AsSpan(q * rows, rows);
                        double pp = Dot(lp, lp), qq = Dot(lq, lq), pq = Dot(lp, lq);
                        if (Math.Abs(pq) <= 1e-12 * Math.Sqrt(pp * qq) + 1e-300) continue;
                        still = false;
                        double z = (qq - pp) / (2 * pq), t = (z >= 0 ? 1 : -1) / (Math.Abs(z) + Math.Sqrt(1 + z * z)), c = 1 / Math.Sqrt(1 + t * t), s = c * t;
                        Spin(lp, lq, c, s); Spin(right.AsSpan(p * columns, columns), right.AsSpan(q * columns, columns), c, s);
                    }
                if (still) break;
            }
            var size = new double[k]; var order = new int[k];
            for (int q = 0; q < k; q++) { size[q] = -Math.Sqrt(Dot(left.AsSpan(q * rows, rows), left.AsSpan(q * rows, rows))); order[q] = q; }
            Array.Sort(size, order);
            var (r2, l2, s2) = (new double[most * columns], new double[most * rows], new double[most]);
            for (int q = 0; q < Math.Min(most, k); q++)
            {
                s2[q] = -size[q];
                right.AsSpan(order[q] * columns, columns).CopyTo(r2.AsSpan(q * columns));
                for (int i = 0; i < rows; i++) l2[q * rows + i] = left[order[q] * rows + i] / Math.Max(s2[q], 1e-300);
            }
            return (r2, l2, s2);

            void Times() { for (int q = 0; q < k; q++) for (int r = 0; r < rows; r++) left[q * rows + r] = Dot(a.AsSpan(r * columns, columns), right.AsSpan(q * columns, columns)); }
        }

        private static void Spin(Span<double> p, Span<double> q, double c, double s)
        {
            for (int i = 0; i < p.Length; i++) (p[i], q[i]) = (c * p[i] - s * q[i], s * p[i] + c * q[i]);
        }

        /// <summary>Makes the rows square to each other and one long.</summary>
        private static void Straighten(double[] a, int rows, int columns)
        {
            for (int i = 0; i < rows; i++)
            {
                var row = a.AsSpan(i * columns, columns);
                for (int twice = 0; twice < 2; twice++)
                    for (int j = 0; j < i; j++) Add(row, a.AsSpan(j * columns, columns), -Dot(row, a.AsSpan(j * columns, columns)));
                double length = Math.Sqrt(Dot(row, row));
                for (int k = 0; k < columns; k++) row[k] = length > 1e-150 ? row[k] / length : 0;
            }
        }

        public static double Median(IEnumerable<double> values)
        {
            var v = new List<double>(values);
            if (v.Count == 0) return 0;
            v.Sort();
            return (v[(v.Count - 1) / 2] + v[v.Count / 2]) / 2;
        }
    }
}
