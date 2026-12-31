using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using static ConditioningControlPanel.Avalonia.Controls.HelpLoops.LoopMath;

namespace ConditioningControlPanel.Avalonia.Controls.HelpLoops.Scenes
{
    /// <summary>Webcam Calibration: bubbles come up one by one on a dark screen, close in on the dot in their middle and
    /// pop, an eye at the bottom goes to each, the counter climbs and every place goes mint at 13 of 13. Hands off: no
    /// cursor. The first one takes its time, the others come as fast as in the calibration.</summary>
    internal sealed class WebcamCalibrationLoop : HelpLoopScene
    {
        private const double Dur = 7200, NextAt = 2400, EachMs = 400, DoneAt = 5200;
        private const int Shown = 8;   // bubbles really shown before the counter jumps to 13
        private static readonly Point EyeAt = new(240, 238), Ahead = new(240, 118);
        // In the order they come up: always far to go.
        private static readonly Point[] Places =
        {
            new(60, 50), new(330, 152), new(60, 118), new(420, 50), new(150, 152), new(420, 186), new(150, 84), new(420, 118),
            new(60, 186), new(330, 84), new(240, 186), new(240, 50), new(240, 118),
        };

        private static readonly IBrush Veil = LoopPalette.Solid("#07050dcc");
        private static readonly IPen MintRing = new ImmutablePen(LoopPalette.Solid("#5fffd0"), 2);   // palette Mint
        private static readonly IPen DotRim = new ImmutablePen(LoopPalette.Solid("#1e0a28"), 1.5);
        private static readonly string[] Labels = Enumerable.Range(0, Places.Length + 1)
            .Select(n => $"{n} / {Places.Length}{(n == Places.Length ? "  done" : "")}").ToArray();

        public override string Id => "WebcamCalibration";
        public override double DurationMs => Dur;
        public override double StillMs => 1500;

        public override IReadOnlyList<HelpLoopStep> Steps { get; } = new[]
        {
            new HelpLoopStep("help_loop_webcamcalibration_1", 0, 2400),
            new HelpLoopStep("help_loop_webcamcalibration_2", 2400, 5200),
            new HelpLoopStep("help_loop_webcamcalibration_3", 5200, 7000),
        };

        private static double RiseAt(int n) => n == 0 ? 300 : NextAt + (n - 1) * EachMs;
        private static double PopAt(int n) => n == 0 ? 2200 : RiseAt(n) + 340;

        public override void Draw(LoopFrame f, double t)
        {
            var dc = f.Front;
            f.Desktop();
            dc.DrawRectangle(Veil, null, new Rect(0, 0, LoopFrame.StageWidth, LoopFrame.StageHeight));

            int popped = 0, up = -1;
            for (int n = 0; n < Shown; n++) { if (t >= PopAt(n)) popped++; if (t >= RiseAt(n)) up = n; }
            if (t >= DoneAt) popped = Places.Length;
            var done = Seg(t, DoneAt, DoneAt + 320);

            using (f.Fade(dc, 1 - Seg(t, 6600, 7000)))
            {
                // A mint tick where one has popped; the bubbles not shown here get theirs at once in the end.
                for (int n = 0; n < popped; n++)
                {
                    var p = Places[n];
                    using (f.At(dc, p.X, p.Y, n < Shown ? 1 : Back(Seg(t, DoneAt + n * 25, DoneAt + n * 25 + 260))))
                        dc.DrawEllipse(f.P.Mint, null, p, 3, 3);
                    if (done > 0)
                        using (f.Fade(dc, (1 - Seg(t, DoneAt + 320, DoneAt + 1100)) * .5))
                            dc.DrawEllipse(null, MintRing, p, 5 + 8 * EaseOut(done), 5 + 8 * EaseOut(done));
                }

                for (int n = 0; n <= up; n++)
                {
                    var p = Places[n];
                    if (t < PopAt(n))
                    {
                        var open = 1 - Seg(t, RiseAt(n), PopAt(n) - 80);
                        f.Bubble(p.X, p.Y, .55 + 1.05 * open * open, Seg(t, RiseAt(n), RiseAt(n) + 100));
                        dc.DrawEllipse(f.P.White, DotRim, p, 2.6, 2.6);
                    }
                    else if (Seg(t, PopAt(n), PopAt(n) + 300) is var k and < 1)
                        using (f.Fade(dc, 1 - k))
                            dc.DrawEllipse(null, new Pen(f.P.Accent, 2), p, 9 + 15 * EaseOut(k), 9 + 15 * EaseOut(k));
                }

                // The eye goes to each bubble, a beat after it came.
                Point from = up < 1 ? Ahead : Places[up - 1], to = up < 0 ? Ahead : Places[up];
                double go = up < 0 ? 0 : EaseInOut(Seg(t, RiseAt(up) + 60, RiseAt(up) + 200));
                if (t >= DoneAt) (from, to, go) = (Places[Shown - 1], Ahead, EaseInOut(Seg(t, DoneAt, DoneAt + 200)));
                f.Eye(EyeAt.X, EyeAt.Y, 1 - Tri(Seg(t, 5900, 6140) * 2),
                    Clamp((Lerp(from.X, to.X, go) - Ahead.X) / 180, -1, 1), Clamp((Lerp(from.Y, to.Y, go) - Ahead.Y) / 72, -1, 1), 1.1);

                f.Chip(14, 12, Labels[popped], hot: popped == Places.Length, opacity: Seg(t, 0, 300));
            }
        }
    }
}
