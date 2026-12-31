using System;

namespace ConditioningControlPanel.Services.Webcam
{
    /// <summary>
    /// Where the eyes rest. Single frames stray by a centimetre or two, so after every frame this weighs up how
    /// likely the eyes have been resting since this frame, since the one before, and so on, and answers with the
    /// average over all of these. The dot is there at once after a jump, goes along with small steps and stands
    /// still in between, which no filter with one fixed speed does. All lengths in cm on the screen.
    /// </summary>
    internal sealed class GazeSteady
    {
        private const double Shake = 1.5 * 1.5;      // how far one frame strays
        private const double Move = .04;             // how likely a new look begins with any frame
        private const double Stray = .12, Wide = 5 * 5;  // how likely a frame is far off for no reason, and how much farther (squared)
        private const double Near = 3.0 * 3.0;       // how far small steps go
        private const double Room = 70.0 * 40;       // a big step can end anywhere on a screen
        private const double Forget = .45;           // seconds without a frame after which everything starts again
        private const int Most = 45;                 // frames looked back

        // One entry per frame a look may have begun with, the newest first.
        private readonly double[] _likely = new double[Most + 1], _x = new double[Most + 1], _y = new double[Most + 1], _n = new double[Most + 1];
        private int _count;
        private double _last = double.NegativeInfinity;

        public void Clear() => _count = 0;

        public (double X, double Y) Add(double x, double y, double seconds)
        {
            if (_count == 0 || seconds - _last > Forget)
            {
                _last = seconds; _count = 1;
                _likely[0] = 1; _x[0] = x; _y[0] = y; _n[0] = 1;
                return (x, y);
            }
            _last = seconds;
            double mx = 0, my = 0;
            for (int i = 0; i < _count; i++) { mx += _likely[i] * _x[i]; my += _likely[i] * _y[i]; }
            double begins = Move * (Bell(Sq(x - mx) + Sq(y - my), Near + Shake) + 1 / Room) / 2;
            double sum = begins;
            for (int i = _count - 1; i >= 0; i--)
            {
                double d = Sq(x - _x[i]) + Sq(y - _y[i]);
                double fits = (1 - Stray) * Bell(d, Shake * (1 + 1 / _n[i])), strays = Stray * Bell(d, Shake * Wide);
                double counts = fits / (fits + strays), pull = counts / (_n[i] + counts);
                if (!(fits + strays > 0)) { counts = 0; pull = 0; }
                _likely[i + 1] = (1 - Move) * _likely[i] * (fits + strays);
                _x[i + 1] = _x[i] + pull * (x - _x[i]); _y[i + 1] = _y[i] + pull * (y - _y[i]);
                _n[i + 1] = Math.Min(_n[i] + counts, Most);
                sum += _likely[i + 1];
            }
            _likely[0] = begins; _x[0] = x; _y[0] = y; _n[0] = 1;
            if (++_count > Most)
            {
                // A long rest: the two oldest become one.
                int a = Most - 1, b = Most;
                if (_likely[b] > _likely[a]) { _x[a] = _x[b]; _y[a] = _y[b]; _n[a] = _n[b]; }
                _likely[a] += _likely[b]; _count = Most;
            }
            double ox = 0, oy = 0;
            for (int i = 0; i < _count; i++) { _likely[i] /= sum; ox += _likely[i] * _x[i]; oy += _likely[i] * _y[i]; }
            return (ox, oy);
        }

        private static double Sq(double v) => v * v;
        private static double Bell(double squared, double spread) => Math.Exp(-squared / (2 * spread)) / (2 * Math.PI * spread);
    }
}
