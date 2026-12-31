using System;
using System.Collections.Generic;
using System.Linq;

namespace ConditioningControlPanel.Services.Webcam
{
    /// <summary>Where the bubbles of both calibrations come up, as points of a w×h window.</summary>
    public static class CalibrationBubbles
    {
        /// <summary>The first so many of <see cref="All"/> do for a calibration. The four between them make it better, and come last.</summary>
        public const int Needed = 9;

        /// <summary>A whole calibration: three rows of three reaching the edges, and four between them. The gaze dot that
        /// remembers its person learns as much from these as from the sixteen dots of old (measured on a recording).</summary>
        public static (double X, double Y)[] All(double w, double h) => Corners(w, h)
            .Concat(new[] { (w / 2, h / 2), (w / 2, Edge), (w / 2, h - Edge), (Edge, h / 2), (w - Edge, h / 2) })
            .Concat(new[] { (w * .26, h * .27), (w * .74, h * .27), (w * .26, h * .73), (w * .74, h * .73) }).ToArray();

        /// <summary>How long the bubble that is followed in Quick Recal is on its way, in ms. His eyes trailed it by less than
        /// a fifth of a second at this speed (measured on three recordings); nobody has tried a faster one.</summary>
        public const int WayMs = 6500;

        /// <summary>Where that bubble is, from 0 (it sets off) to 1 (it has arrived): along the top, back through the middle
        /// and along the bottom, so that it comes by everywhere. A shorter way that leaves out parts of the screen puts the
        /// dot right much worse. It sets off and arrives gently.</summary>
        public static (double X, double Y) Along(double way, double w, double h)
        {
            const double Gentle = .06;
            double u = Math.Clamp(way, 0, 1), v = 1 / (1 - Gentle);
            u = u < Gentle ? v * u * u / (2 * Gentle) : u > 1 - Gentle ? 1 - v * (1 - u) * (1 - u) / (2 * Gentle) : v * (u - Gentle / 2);
            double at = u * (Way.Length - 1);
            int i = Math.Min((int)at, Way.Length - 2);
            var (a, b) = (Way[i], Way[i + 1]);
            return ((a.X + (b.X - a.X) * (at - i)) * w, (a.Y + (b.Y - a.Y) * (at - i)) * h);
        }

        /// <summary>Points on that way, all equally far apart, as shares of the screen.</summary>
        private static readonly (double X, double Y)[] Way = Smooth(new[]
        {
            (.05, .08), (.35, .06), (.65, .06), (.92, .08), (.95, .28), (.90, .48), (.65, .50), (.35, .50), (.10, .52), (.05, .72), (.08, .92), (.35, .94), (.65, .94), (.95, .92),
        });

        /// <summary>A curve through all of these (Catmull-Rom).</summary>
        private static (double X, double Y)[] Smooth((double X, double Y)[] by)
        {
            var p = by.Prepend((X: 2 * by[0].X - by[1].X, Y: 2 * by[0].Y - by[1].Y)).Append((X: 2 * by[^1].X - by[^2].X, Y: 2 * by[^1].Y - by[^2].Y)).ToArray();
            static double On(double a, double b, double c, double d, double f) => .5 * (2 * b + (c - a) * f + (2 * a - 5 * b + 4 * c - d) * f * f + (3 * b - a - 3 * c + d) * f * f * f);
            var line = new List<(double X, double Y)>();
            for (int i = 1; i < p.Length - 2; i++)
                for (int k = 0; k < 60; k++)
                    line.Add((On(p[i - 1].X, p[i].X, p[i + 1].X, p[i + 2].X, k / 60.0), On(p[i - 1].Y, p[i].Y, p[i + 1].Y, p[i + 2].Y, k / 60.0)));
            line.Add(by[^1]);
            var gone = new double[line.Count];                     // screens are wider than high
            for (int i = 1; i < gone.Length; i++) gone[i] = gone[i - 1] + Math.Sqrt(Math.Pow((line[i].X - line[i - 1].X) * 1.6, 2) + Math.Pow(line[i].Y - line[i - 1].Y, 2));
            return Enumerable.Range(0, 600).Select(n =>
            {
                double goal = gone[^1] * n / 599;
                int i = Math.Clamp(Array.FindIndex(gone, g => g >= goal), 1, gone.Length - 1);
                double f = Math.Min(1, (goal - gone[i - 1]) / (gone[i] - gone[i - 1]));
                return (line[i - 1].X + (line[i].X - line[i - 1].X) * f, line[i - 1].Y + (line[i].Y - line[i - 1].Y) * f);
            }).ToArray();
        }

        /// <summary>Quick Recal for the calibrated way: the middle and the corners. Five this far apart put a dot right that is off; one in the
        /// middle, or five nearer to it, hardly did.</summary>
        public static (double X, double Y)[] Few(double w, double h) => Corners(w, h).Append((w / 2, h / 2)).ToArray();

        private const double Edge = WebcamCalibrationFit.EdgeMargin;
        private static IEnumerable<(double X, double Y)> Corners(double w, double h) => new[] { (Edge, Edge), (w - Edge, Edge), (Edge, h - Edge), (w - Edge, h - Edge) };

        /// <summary>The same places, the <see cref="Needed"/> ones first, in an order in which the eyes always have far to go,
        /// so that their arrival shows. They start from the middle, where the words were.</summary>
        public static (double X, double Y)[] Shuffled(IReadOnlyList<(double X, double Y)> places, double w, double h, Random random)
        {
            var best = places.ToArray();
            double most = -1;
            for (int i = 0; i < 300 && best.Length > 1; i++)
            {
                var order = places.Take(Needed).OrderBy(_ => random.Next()).Concat(places.Skip(Needed).OrderBy(_ => random.Next())).ToArray();
                double least = Apart((w / 2, h / 2), order[0], h);
                for (int k = 1; k < order.Length; k++) least = Math.Min(least, Apart(order[k - 1], order[k], h));
                if (least > most) (best, most) = (order, least);
            }
            return best;
        }

        /// <summary>The next bubble to pop by looking: at a <paramref name="free"/> place away from the last one, and rather
        /// where none was lately. On a small screen there may be room only near the last one.</summary>
        public static (double X, double Y) Next(double w, double h, Func<double, double, bool> free, IReadOnlyList<(double X, double Y)> before, Random random)
        {
            (double X, double Y) best = (Edge, Edge);
            double most = -1, near = -1;
            for (int i = 0, found = 0; i < 3000 && found < 6; i++)
            {
                var p = (X: Edge + random.NextDouble() * (w - 2 * Edge), Y: Edge + random.NextDouble() * (h - 2 * Edge));
                if (!free(p.X, p.Y)) continue;
                if (before.Count > 0 && Apart(before[^1], p, h) is var step and < .45)
                {
                    if (found == 0 && step > near) (best, near) = (p, step);
                    continue;
                }
                found++;
                double alone = before.TakeLast(8).Select(b => Apart(b, p, h)).DefaultIfEmpty(0).Min();
                if (alone > most) (best, most) = (p, alone);
            }
            return best;
        }

        /// <summary>In heights of the window.</summary>
        private static double Apart((double X, double Y) a, (double X, double Y) b, double h) => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y)) / h;
    }
}
