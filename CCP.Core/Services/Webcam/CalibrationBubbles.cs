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

        /// <summary>Quick Recal: the middle and the corners. Five this far apart put a dot right that is off; one in the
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
        /// where none was lately.</summary>
        public static (double X, double Y) Next(double w, double h, Func<double, double, bool> free, IReadOnlyList<(double X, double Y)> before, Random random)
        {
            (double X, double Y) best = (Edge, Edge);
            double most = -1;
            for (int i = 0, found = 0; i < 400 && found < 6; i++)
            {
                var p = (X: Edge + random.NextDouble() * (w - 2 * Edge), Y: Edge + random.NextDouble() * (h - 2 * Edge));
                if (!free(p.X, p.Y) || (before.Count > 0 && Apart(before[^1], p, h) < .45)) continue;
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
