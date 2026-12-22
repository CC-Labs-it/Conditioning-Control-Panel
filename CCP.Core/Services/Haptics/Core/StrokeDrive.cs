using System;

namespace ConditioningControlPanel.Services.Haptics.Core
{
    /// <summary>
    /// ccp-bugs #1971: a toy whose only output is a position (The Handy through Intiface) has no
    /// level to set, so triggers, audio sync and every other mixed source never reached it. The
    /// mixer now turns the level it would have sent into strokes: a higher level strokes faster
    /// and longer, and a level of zero holds the toy where it stands.
    ///
    /// The level arrives already finished (master intensity, master cap, the toy's trim), so
    /// everything that lowers or stops a vibration lowers or stops the strokes the same way.
    /// One instance per toy, touched by the mixer's output loop only.
    /// </summary>
    internal sealed class StrokeDrive
    {
        /// <summary>Stroke speed at the faintest and at the full level, in travels per second.
        /// 2.0 is one full-length stroke in half a second.</summary>
        public const double MinSpeed = 0.30, MaxSpeed = 2.00;
        /// <summary>Slow start: the time to climb from rest to <see cref="MaxSpeed"/>. Slowing down
        /// and stopping are immediate.</summary>
        public const int RampMs = 300;
        /// <summary>After a video script placed the toy the
        /// mixer makes no stroke on it for this long.</summary>
        public const int YieldMs = 1000;

        private int _direction = 1;

        /// <summary>Where the mixer believes the toy stands, 0..1.</summary>
        public double Position { get; private set; }
        /// <summary>Speed of the last step, in travels per second. Zero while the toy holds.</summary>
        public double Speed { get; private set; }

        public static double SpeedFor(double level)
            => level > 0 ? MinSpeed + (MaxSpeed - MinSpeed) * Math.Clamp(level, 0, 1) : 0;

        /// <summary>One output tick at <paramref name="level"/>. Returns the position to send, or
        /// null when the mixer should halt any outstanding move.</summary>
        public double? Step(double level, int tickMs)
        {
            if (!double.IsFinite(level) || !(level > 0) || tickMs <= 0) { Speed = 0; return null; }

            Speed = Math.Min(SpeedFor(level), Speed + MaxSpeed * tickMs / RampMs);
            // A 5% preview must stay in the first 5% of travel, even on its first move.
            var end = _direction > 0 ? Math.Min(level, 1.0) : 0;
            var step = Speed * tickMs / 1000.0;
            // A shorter stroke still gets a timed move back inside its new limit.
            if (Position > level) { Position = level; _direction = -1; }
            else if (Math.Abs(end - Position) <= step) { Position = end; _direction = -_direction; }
            else Position += Math.Sign(end - Position) * step;
            return Position;
        }

        /// <summary>The toy stopped (a stop, a panic, a yield): the next stroke starts slowly again.</summary>
        public void Rest() => Speed = 0;

        /// <summary>Something else placed the toy: the next stroke starts from there.</summary>
        public void PlacedAt(double position01)
        {
            Position = double.IsNaN(position01) ? Position : Math.Clamp(position01, 0, 1);
            Speed = 0;
        }
    }
}
