using System;
using System.Collections.Generic;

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
    ///
    /// Strokes run around the middle of the travel the ceilings allow, so a louder passage makes them
    /// longer at both ends. They used to start at the bottom every time, and a video that built up
    /// pushed the whole stroke towards the far end instead of making it larger. With beats at hand a
    /// stroke is timed to turn on one.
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

        /// <summary>How quickly a stroke grows and shrinks with the sound (time constants). A single clap
        /// would otherwise swing the length from one tick to the next. A ceiling is never eased.</summary>
        public const int GrowMs = 300, ShrinkMs = 500;
        /// <summary>A stroke is slowed down for a beat no further off than this many times its quickest time.
        /// With a longer pause it carries on at its own pace.</summary>
        public const double MaxStretch = 2.5;

        private int _direction = 1;
        private double _length;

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

        /// <summary>One output tick of a stroke around the middle of <paramref name="travel"/>, the part of the
        /// toy's travel the ceilings allow (0 to 1). <paramref name="beatsInMs"/> are the coming beats, ascending.
        /// Returns the position to send, or null when the mixer should halt any outstanding move.</summary>
        public double? Step(double level, int tickMs, double travel, IReadOnlyList<double>? beatsInMs)
        {
            travel = double.IsFinite(travel) ? Math.Clamp(travel, 0, 1) : 0;
            if (!double.IsFinite(level) || !(level > 0) || !(travel > 0) || tickMs <= 0) { Rest(); return null; }

            level = Math.Min(level, travel);
            _length = _length <= 0 ? level
                : _length + (level - _length) * (1 - Math.Exp(-tickMs / (double)(level > _length ? GrowMs : ShrinkMs)));
            _length = Math.Min(_length, travel);

            double low = (travel - _length) / 2, high = (travel + _length) / 2;
            // Outside its stroke (it just shortened, or something else placed the toy): head back in first.
            if (Position > high) _direction = -1;
            else if (Position < low) _direction = 1;
            var end = _direction > 0 ? high : low;
            var distance = Math.Abs(end - Position);

            var top = SpeedFor(Math.Min(_length, level));   // turned down, it slows at once and shortens after
            var pace = top;
            var quickest = distance / top * 1000;
            foreach (var beat in beatsInMs ?? Array.Empty<double>())
            {
                if (beat < quickest - tickMs / 2.0 || !(beat > 0)) continue;   // too soon for this stroke: the next one
                if (beat <= quickest * MaxStretch) pace = Math.Min(top, distance / beat * 1000);
                break;
            }

            Speed = Math.Min(pace, Speed + MaxSpeed * tickMs / RampMs);
            var step = Speed * tickMs / 1000.0;
            if (distance <= step + 1e-9) { Position = end; _direction = -_direction; }
            else Position += _direction * step;
            return Position;
        }

        /// <summary>The toy stopped (a stop, a panic, a yield): the next stroke starts slowly again.</summary>
        public void Rest() { Speed = 0; _length = 0; }

        /// <summary>Something else placed the toy: the next stroke starts from there.</summary>
        public void PlacedAt(double position01)
        {
            Position = double.IsNaN(position01) ? Position : Math.Clamp(position01, 0, 1);
            Rest();
        }
    }
}
