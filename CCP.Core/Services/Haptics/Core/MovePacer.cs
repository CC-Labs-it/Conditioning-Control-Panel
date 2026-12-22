using System;

namespace ConditioningControlPanel.Services.Haptics.Core
{
    /// <summary>
    /// ccp-bugs #1971: keeps a hardware-timed position move (Buttplug's position with duration)
    /// under the speed its writer names. Every move used to get one output tick whatever the
    /// distance, so a target far from where the toy really stood (a toy not placed yet, a stop in
    /// mid move, a wire slower than the mixer) became one move at the toy's own top speed.
    ///
    /// The pacer follows where the toy can be: a believed place, plus how far off that belief may
    /// be (the slack). A timed move runs in a straight line from wherever the toy stands, so the
    /// slack shrinks to nothing as a move completes. A move with a pace gets enough time to cover
    /// the believed distance and the slack at that pace. A move without one keeps the old single
    /// tick, and counts as slack until the toy can have arrived.
    ///
    /// What it cannot know: a move that reaches the toy late (radio jitter) starts later than the
    /// pacer counted, which can shorten the move after it, a toy whose own top speed is under the
    /// pace it was given falls behind the belief, and a toy moved by its own buttons or another
    /// app is not where the pacer believes. The stroke speed limit leaves room under the toy's
    /// own top speed for that. One per position output, under the provider's lock.
    /// </summary>
    internal sealed class MovePacer
    {
        /// <summary>Longest single move, unless the toy's own shortest move is longer still. A full
        /// travel at the slowest stroke speed fits inside it.</summary>
        public const int MaxMoveMs = 5000;
        /// <summary>The slowest a toy is taken to run a move nobody paced, in travels per second.
        /// Low on purpose: the pacer then believes such a move is still under way for longer.</summary>
        public const double UnpacedSpeed = 1.0;

        private bool _known;
        private double _from, _to, _slack;   // steps
        private long _startAt;
        /// <summary>Time the move under way was given. 0 = at rest: the slack stays as it is.</summary>
        private int _moveMs;

        /// <summary>
        /// The time to give a move to <paramref name="steps"/> (of <paramref name="maxSteps"/>),
        /// starting at <paramref name="now"/>. <paramref name="travelsPerSecond"/> is the fastest
        /// the move may run, 0 for a move nobody paced; <paramref name="floorMs"/> is the shortest
        /// move the toy takes.
        /// </summary>
        public int DurationFor(int steps, int maxSteps, double travelsPerSecond, int floorMs, long now)
        {
            var travel = Math.Max(1, maxSteps);
            // Never placed: the toy can stand anywhere on its travel.
            double at = steps, slack = travel;
            if (_known) (at, slack) = Where(now);
            var distance = Math.Abs(steps - at);
            var longest = Math.Max(MaxMoveMs, floorMs);

            if (travelsPerSecond > 0)
            {
                // Wherever it stands, the toy is never further from the target than the longer side of it.
                var reach = Math.Min(distance + slack, Math.Max(steps, travel - steps));
                var ms = (int)Math.Min(longest, Math.Max(floorMs, Math.Ceiling(reach / travel / travelsPerSecond * 1000 - 1e-6)));
                (_from, _to, _slack, _startAt, _moveMs, _known) = (at, steps, slack, now, ms, true);
                return ms;
            }

            // Nobody paced it: it goes out with the single tick it always had. The toy runs it as fast
            // as it can, which may take longer than that tick, so the whole move is slack until the
            // toy can have arrived.
            slack = Math.Min(travel, slack + distance);
            var arriveMs = (int)Math.Min(longest, Math.Max(floorMs, Math.Ceiling(slack / travel / UnpacedSpeed * 1000)));
            (_from, _to, _slack, _startAt, _moveMs, _known) = (steps, steps, slack, now, arriveMs, true);
            return floorMs;
        }

        /// <summary>A write failed or was cancelled: the move may never have left, so the toy can stand
        /// anywhere again.</summary>
        public void Forget() => _known = false;

        /// <summary>A stop set out at <paramref name="now"/>. The toy either halts where it is or runs
        /// its move out (not every toy halts a move under way), so the rest of that move becomes
        /// slack, and stays until the next move. A move written behind the stop counts whole.</summary>
        public void Halt(long now)
        {
            if (!_known || _moveMs <= 0) return;
            var (at, slack) = Where(now);
            (_from, _slack, _moveMs) = (at, slack + Math.Abs(_to - at), 0);
            _to = at;
        }

        private (double At, double Slack) Where(long now)
        {
            if (_moveMs <= 0) return (_to, _slack);
            var done = Math.Clamp((now - _startAt) / (double)_moveMs, 0, 1);
            return (_from + (_to - _from) * done, _slack * (1 - done));
        }
    }
}
