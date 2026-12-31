using System;
using System.Collections.Generic;
using System.Linq;

namespace ConditioningControlPanel.Services.Webcam
{
    /// <summary>A few frames taken while somebody looked at a known place on the screen. Numbers only.</summary>
    internal sealed class GazeLook
    {
        /// <summary>Frames kept of one look, and how many slightly wrong cuts of each are learned with it.</summary>
        public const int Frames = 5, Copies = 3;
        /// <summary>Numbers per frame: both eyes, the frame itself first and then its copies.</summary>
        public const int Row = 2 * EyePicture.Count;

        /// <param name="Turn">The head's turn, as <see cref="HeadPlace.Turn"/>.</param>
        /// <param name="Eyes">The point between the eyes, cm from the camera.</param>
        /// <param name="X">The known place, cm from the left edge of the screen.</param>
        /// <param name="Y">The known place, cm from the top of the screen.</param>
        public sealed record Frame(double[] Turn, double[] Eyes, double X, double Y, float[] Numbers);

        public required Frame[] Seen { get; init; }
        public DateTime When { get; init; }
    }

    /// <summary>
    /// What this person's eyes look like for every place on the screen, learned from their known looks. Each eye
    /// answers by how much its picture is like the remembered ones, times a weight for each, plus a little for where
    /// the camera is seen from the head. The average of both eyes has to fit the known places, and on every picture
    /// both eyes have to agree; one solve gives all weights. Immutable: a new look means a new model, which takes
    /// milliseconds for a few looks and about a second for the most (<see cref="RememberedGaze.MostLooks"/>).
    /// </summary>
    internal sealed class GazeModel
    {
        private const double Strong = 1200;          // how far the pictures may move the answer (degrees squared)
        private const double Spot = .75, Agree = 4;  // how exactly a known place is known; how closely the eyes must agree (degrees)
        private const double Reach = 2.5;            // how unlike a picture may be and still count
        private const int PerLook = 3, Most = 600;   // remembered pictures the others are compared with
        private const int Flat = 3;                  // the part that is no comparison: a middle and the camera's place
        private const double CameraAbove = 1.5;      // the webcam sits about this far above the picture, in the middle

        private readonly SharedView _view;
        private readonly double _width, _tiltCos, _tiltSin, _spread;
        private readonly int _models;
        private readonly float[][] _known = new float[2][], _knownLength = new float[2][];
        private readonly double[][] _flat = new double[2][];
        private readonly float[][] _weights = new float[2][];

        /// <summary>Learns everything from scratch. Null when there is nothing to learn from.</summary>
        public static GazeModel? Learn(IReadOnlyList<GazeLook> looks, double screenWidthCm)
        {
            if (looks.Count == 0) return null;
            var model = new GazeModel(looks, screenWidthCm);
            var (s, answer) = model.Believed();
            model.Sum(looks, s, answer);
            model.Solve(s, answer);
            return model;
        }

        /// <summary>Looks asked of each other. What each adds to the sums is kept apart, so leaving some out costs next to
        /// nothing. How pictures are seen and compared still comes from all of them, also from the one asked, so this is
        /// good for telling one from another, not for how far off they are: that takes a <see cref="Learn"/> without it.</summary>
        public sealed class Among
        {
            private readonly IReadOnlyList<GazeLook> _looks;
            private readonly GazeModel _model;
            private readonly double[] _believed;
            private readonly (double[] S, double[] Answer)[] _adds;

            public Among(IReadOnlyList<GazeLook> looks, double screenWidthCm)
            {
                (_looks, _model) = (looks, new GazeModel(looks, screenWidthCm));
                _believed = _model.Believed().S;
                _adds = looks.Select(look =>
                {
                    var (s, answer) = (new double[_model.Size * _model.Size], new double[_model.Size * 2]);
                    _model.Sum(new[] { look }, s, answer);
                    return (s, answer);
                }).ToArray();
            }

            /// <summary>How far each of these looks is off, in degrees, when only the others of them are known.</summary>
            public double[] Off(IReadOnlyList<int> these) => these.Select(i =>
            {
                var (s, answer) = ((double[])_believed.Clone(), new double[_model.Size * 2]);
                foreach (int j in these)
                    if (j != i) { Dense.Add(s, _adds[j].S, 1); Dense.Add(answer, _adds[j].Answer, 1); }
                _model.Solve(s, answer);
                var (side, up) = _model.Off(_looks[i]);
                return Math.Sqrt(side * side + up * up);
            }).ToArray();
        }

        /// <summary>Everything but the weights.</summary>
        private GazeModel(IReadOnlyList<GazeLook> looks, double width)
        {
            _width = width;
            // A webcam is tipped down a little. How much follows from where people sit: eyes about a quarter down the screen.
            double y = Dense.Median(looks.SelectMany(l => l.Seen).Select(f => f.Eyes[1])), z = Dense.Median(looks.SelectMany(l => l.Seen).Select(f => f.Eyes[2]));
            double tilt = Math.Atan2(7.5, z) - Math.Atan2(y, z);
            _tiltCos = Math.Cos(tilt); _tiltSin = Math.Sin(tilt);
            _view = new SharedView(looks.SelectMany(l => l.Seen).Select(f => f.Numbers).ToList());
            _spread = Reach * _view.Far;

            // The remembered pictures the others are compared with.
            int each = Math.Clamp(Most / looks.Count, 1, PerLook), dim = SharedView.Length;
            var chosen = looks.SelectMany(l => Spread(l.Seen.Length, each).Select(i => l.Seen[i])).ToList();
            _models = chosen.Count;
            for (int e = 0; e < 2; e++)
            {
                _known[e] = new float[_models * dim]; _knownLength[e] = new float[_models];
                for (int m = 0; m < _models; m++)
                {
                    var row = _known[e].AsSpan(m * dim, dim);
                    _view.See(chosen[m].Numbers.AsSpan(e * EyePicture.Count, EyePicture.Count), e, row);
                    _knownLength[e][m] = Dense.Dot(row, row);
                }
            }
        }

        private int Size => 2 * (Flat + _models);

        /// <summary>Adds these looks to the sums, over all pictures and their copies, a block at a time.</summary>
        private void Sum(IReadOnlyList<GazeLook> looks, double[] s, double[] answer)
        {
            const int Block = 256;
            int dim = SharedView.Length, d = Flat + _models, n = 2 * d;
            var p = new[] { new double[d * Block], new double[d * Block] };
            var want = new double[2 * Block];
            double own = 1 / (4 * Spot * Spot) + 1 / (Agree * Agree), both = 1 / (4 * Spot * Spot) - 1 / (Agree * Agree), known = 1 / (2 * Spot * Spot);
            var seen = new float[dim]; var like = new float[_models]; Span<double> flat = stackalloc double[Flat];
            int at = 0;
            foreach (var look in looks)
                foreach (var f in look.Seen)
                {
                    int copies = f.Numbers.Length / GazeLook.Row;
                    double root = Math.Sqrt(1.0 / (look.Seen.Length * copies));
                    var (side, up) = Wanted(f); FlatPart(f.Turn, f.Eyes, flat);
                    for (int c = 0; c < copies; c++)
                    {
                        for (int e = 0; e < 2; e++)
                        {
                            _view.See(f.Numbers.AsSpan(c * GazeLook.Row + e * EyePicture.Count, EyePicture.Count), e, seen);
                            Alike(seen, e, like);
                            for (int k = 0; k < Flat; k++) p[e][k * Block + at] = flat[k] * root;
                            for (int m = 0; m < _models; m++) p[e][(Flat + m) * Block + at] = like[m] * root;
                        }
                        want[at] = side * root; want[Block + at] = up * root;
                        if (++at == Block) { Add(at); at = 0; }
                    }
                }
            if (at > 0) Add(at);

            void Add(int rows)
            {
                for (int i = 0; i < d; i++)
                {
                    var a0 = p[0].AsSpan(i * Block, rows); var a1 = p[1].AsSpan(i * Block, rows);
                    for (int j = 0; j <= i; j++)
                    {
                        s[i * n + j] += own * Dense.Dot(a0, p[0].AsSpan(j * Block, rows));
                        s[(d + i) * n + d + j] += own * Dense.Dot(a1, p[1].AsSpan(j * Block, rows));
                    }
                    for (int j = 0; j < d; j++) s[(d + i) * n + j] += both * Dense.Dot(a1, p[0].AsSpan(j * Block, rows));
                    for (int k = 0; k < 2; k++)
                    {
                        answer[i * 2 + k] += known * Dense.Dot(a0, want.AsSpan(k * Block, rows));
                        answer[(d + i) * 2 + k] += known * Dense.Dot(a1, want.AsSpan(k * Block, rows));
                    }
                }
            }
        }

        /// <summary>The sums before any look: small weights, and alike pictures mean alike answers.</summary>
        private (double[] S, double[] Answer) Believed()
        {
            int dim = SharedView.Length, d = Flat + _models, n = 2 * d;
            var s = new double[n * n]; var like = new float[_models];
            for (int e = 0; e < 2; e++)
            {
                int o = e * d;
                for (int k = 0; k < Flat; k++) s[(o + k) * n + o + k] += 1;
                for (int i = 0; i < _models; i++)
                {
                    Alike(_known[e].AsSpan(i * dim, dim), e, like);
                    for (int j = 0; j <= i; j++) s[(o + Flat + i) * n + o + Flat + j] += (like[j] + (i == j ? 1e-4 : 0)) / Strong;
                }
            }
            return (s, new double[n * 2]);
        }

        private void Solve(double[] s, double[] answer)
        {
            int d = Flat + _models, n = 2 * d;
            if (!Dense.Cholesky(s, n)) throw new InvalidOperationException("the known looks could not be learned");
            Dense.Solve(s, n, answer, 2);
            for (int e = 0; e < 2; e++)
            {
                _flat[e] = answer.AsSpan(e * d * 2, Flat * 2).ToArray();
                _weights[e] = new float[_models * 2];
                for (int i = 0; i < _models * 2; i++) _weights[e][i] = (float)answer[(e * d + Flat) * 2 + i];
            }
        }

        /// <summary>Where on the screen these eyes look, in cm from its top left corner.</summary>
        public (double X, double Y) Look(double[] turn, double[] eyes, ReadOnlySpan<float> numbers)
        {
            var (side, up) = Answer(turn, eyes, numbers);
            side *= Math.PI / 180; up *= Math.PI / 180;
            // The direction inside the head, then as the camera sees it, then in the room.
            double a = Math.Sin(side) * Math.Cos(up), b = -Math.Sin(up), c = -Math.Cos(side) * Math.Cos(up);
            var (dx, dy, dz) = Room(turn[0] * a + turn[1] * b + turn[2] * c, turn[3] * a + turn[4] * b + turn[5] * c, turn[6] * a + turn[7] * b + turn[8] * c);
            var (ox, oy, oz) = Room(eyes[0], eyes[1], eyes[2]);
            double far = oz / Math.Min(dz, -1e-3);
            return (_width / 2 - (ox - far * dx), oy - far * dy - CameraAbove);
        }

        /// <summary>How far the answer for a known look is off, in degrees of the eyes.</summary>
        public (double Side, double Up) Off(GazeLook look)
        {
            var answers = look.Seen.Select(f => (Got: Answer(f.Turn, f.Eyes, f.Numbers), Want: Wanted(f))).ToList();
            return (Dense.Median(answers.Select(a => a.Got.Side)) - Dense.Median(answers.Select(a => a.Want.Side)),
                Dense.Median(answers.Select(a => a.Got.Up)) - Dense.Median(answers.Select(a => a.Want.Up)));
        }

        private (double Side, double Up) Answer(double[] turn, double[] eyes, ReadOnlySpan<float> numbers)
        {
            Span<double> flat = stackalloc double[Flat]; FlatPart(turn, eyes, flat);
            Span<float> seen = stackalloc float[SharedView.Length];
            var like = new float[_models];
            double side = 0, up = 0;
            for (int e = 0; e < 2; e++)
            {
                _view.See(numbers.Slice(e * EyePicture.Count, EyePicture.Count), e, seen);
                Alike(seen, e, like);
                for (int k = 0; k < Flat; k++) { side += flat[k] * _flat[e][k * 2] / 2; up += flat[k] * _flat[e][k * 2 + 1] / 2; }
                for (int m = 0; m < _models; m++) { side += like[m] * _weights[e][m * 2] / 2; up += like[m] * _weights[e][m * 2 + 1] / 2; }
            }
            return (side, up);
        }

        private void Alike(ReadOnlySpan<float> seen, int eye, Span<float> into)
        {
            float own = Dense.Dot(seen, seen), scale = (float)(-1 / _spread); int dim = SharedView.Length;
            for (int m = 0; m < into.Length; m++)
                into[m] = MathF.Exp(Math.Max(own + _knownLength[eye][m] - 2 * Dense.Dot(seen, _known[eye].AsSpan(m * dim, dim)), 0) * scale);
        }

        /// <summary>A middle, and where the camera is seen from the head: what is left over when the head was measured a little wrong.</summary>
        private static void FlatPart(double[] turn, double[] eyes, Span<double> into)
        {
            var (side, up) = InHead(turn, -eyes[0], -eyes[1], -eyes[2]);
            into[0] = 20; into[1] = (side + 5) * .4; into[2] = (up - 20) * .4;
        }

        /// <summary>The angles the eyes must have inside the head to look at the known place.</summary>
        private (double Side, double Up) Wanted(GazeLook.Frame f)
        {
            double x = _width / 2 - f.X, y = f.Y + CameraAbove;
            return InHead(f.Turn, x - f.Eyes[0], _tiltCos * y - f.Eyes[1], _tiltSin * y - f.Eyes[2]);
        }

        /// <summary>A direction seen from the camera as angles inside the head: to the person's left, and up, in degrees.</summary>
        private static (double Side, double Up) InHead(double[] turn, double x, double y, double z)
        {
            double a = turn[0] * x + turn[3] * y + turn[6] * z, b = -(turn[1] * x + turn[4] * y + turn[7] * z), c = -(turn[2] * x + turn[5] * y + turn[8] * z);
            return (Math.Atan2(a, c) * 180 / Math.PI, Math.Atan2(b, Math.Sqrt(a * a + c * c)) * 180 / Math.PI);
        }

        private (double X, double Y, double Z) Room(double x, double y, double z) => (x, _tiltCos * y + _tiltSin * z, _tiltCos * z - _tiltSin * y);

        /// <summary>Up to <paramref name="most"/> indices spread evenly over <paramref name="count"/>.</summary>
        internal static IEnumerable<int> Spread(int count, int most) => count <= most ? Enumerable.Range(0, count)
            : most == 1 ? new[] { 0 } : Enumerable.Range(0, most).Select(i => (int)Math.Round(i * (count - 1.0) / (most - 1)));
    }

    /// <summary>
    /// What a picture of one eye says about the other is where the eyes look, how the head is turned and how open the
    /// lids are; the rest is that eye's own noise (a lash, a glint, a bad cut). This finds the few things both eyes
    /// show alike, from the pictures alone, and pictures are then compared mostly by those.
    /// </summary>
    internal sealed class SharedView
    {
        private const int Alike = 20, Count = EyePicture.Count;
        private const double Share = .7;             // how much the shared things count against the bare picture
        /// <summary>Numbers per eye that are compared.</summary>
        public const int Length = Alike + Count;

        private readonly float[][] _middle = { new float[Count], new float[Count] }, _shared = { new float[Alike * Count], new float[Alike * Count] };
        private readonly float[] _bare = new float[2];
        /// <summary>How far apart two pictures usually are.</summary>
        public double Far { get; }

        public SharedView(IReadOnlyList<float[]> pictures)
        {
            int n = pictures.Count;
            var columns = new[] { new double[Count * n], new double[Count * n] };
            for (int e = 0; e < 2; e++)
                for (int k = 0; k < Count; k++)
                {
                    double mean = 0;
                    for (int i = 0; i < n; i++) mean += pictures[i][e * Count + k];
                    _middle[e][k] = (float)(mean /= n);
                    for (int i = 0; i < n; i++) columns[e][k * n + i] = (pictures[i][e * Count + k] - mean) / Math.Sqrt(n);
                }
            var c = new[] { new double[Count * Count], new double[Count * Count] };
            var cross = new double[Count * Count];
            for (int i = 0; i < Count; i++)
            {
                for (int e = 0; e < 2; e++)
                    for (int j = 0; j <= i; j++) c[e][i * Count + j] = Dense.Dot(columns[e].AsSpan(i * n, n), columns[e].AsSpan(j * n, n));
                for (int j = 0; j < Count; j++) cross[i * Count + j] = Dense.Dot(columns[0].AsSpan(i * n, n), columns[1].AsSpan(j * n, n));
            }
            for (int e = 0; e < 2; e++)
            {
                double trace = 0;
                for (int i = 0; i < Count; i++) trace += c[e][i * (Count + 1)];
                for (int i = 0; i < Count; i++) c[e][i * (Count + 1)] += trace / Count + 1e-12;   // careful: a few looks do not teach much
                if (!Dense.Cholesky(c[e], Count)) throw new InvalidOperationException("the eye pictures could not be compared");
            }
            // The strongest agreements between both eyes, each eye measured in its own usual variation.
            Dense.Forward(c[0], Count, cross, Count);
            var turned = Dense.Transpose(cross, Count, Count);
            Dense.Forward(c[1], Count, turned, Count);
            var (right, left, size) = Dense.Strongest(turned, Count, Count, Alike);
            foreach (var (e, found) in new[] { (0, right), (1, left) })
            {
                var b = Dense.Transpose(found, Alike, Count);
                Dense.Backward(c[e], Count, b, Alike);
                for (int a = 0; a < Alike; a++) for (int k = 0; k < Count; k++) _shared[e][a * Count + k] = (float)(b[k * Alike + a] * size[a]);
            }

            // Bring both parts to one scale, so that two usual pictures are about one apart.
            var some = GazeModel.Spread(n, 200).ToArray();
            var rows = new float[some.Length][];
            for (int e = 0; e < 2; e++)
            {
                _bare[e] = 1;
                for (int i = 0; i < some.Length; i++) See(pictures[some[i]].AsSpan(e * Count, Count), e, rows[i] = new float[Length]);
                double shared = Math.Sqrt(Share / Math.Max(Apart(rows, 0, Alike), 1e-12)), bare = Math.Sqrt((1 - Share) / Math.Max(Apart(rows, Alike, Count), 1e-12));
                for (int i = 0; i < _shared[e].Length; i++) _shared[e][i] *= (float)shared;
                _bare[e] = (float)bare;
                for (int i = 0; i < some.Length; i++) See(pictures[some[i]].AsSpan(e * Count, Count), e, rows[i]);
                Far += Apart(rows, 0, Length) / 2;
            }
            if (!(Far > 1e-9)) Far = 1;
        }

        public void See(ReadOnlySpan<float> numbers, int eye, Span<float> into)
        {
            Span<float> off = into.Slice(Alike, Count);
            for (int i = 0; i < Count; i++) off[i] = numbers[i] - _middle[eye][i];
            for (int a = 0; a < Alike; a++) into[a] = Dense.Dot(off, _shared[eye].AsSpan(a * Count, Count));
            for (int i = 0; i < Count; i++) off[i] *= _bare[eye];
        }

        private static double Apart(float[][] rows, int from, int length)
        {
            var all = new List<double>(rows.Length * rows.Length / 2 + 1);
            for (int i = 0; i < rows.Length; i++)
                for (int j = 0; j < i; j++)
                {
                    double d = 0;
                    for (int k = from; k < from + length; k++) { double v = rows[i][k] - rows[j][k]; d += v * v; }
                    all.Add(d);
                }
            return all.Count == 0 ? 0 : Dense.Median(all);
        }
    }
}
