using System;
using System.Collections.Generic;
using System.Linq;
using ConditioningControlPanel.Services.Haptics.Core;
using Xunit;

namespace CCP.Core.Tests;

/// <summary>
/// ccp-bugs #1971: the Buttplug provider gave every hardware-timed position move one output tick whatever the
/// distance, so a toy standing far from where the app believed took one move at its own top speed. MovePacer sizes
/// each move for the pace its writer names. A simulated toy that runs each move in a straight line from where it
/// really stands, no faster than its own top speed; no hardware.
/// </summary>
public sealed class MovePacerTests
{
    private const int Max = 100, Tick = 100;

    [Theory]
    [InlineData(2.0, 1.0, 1, -1, false)]   // the toy stands at the top, the writer starts from the bottom
    [InlineData(2.0, 0.5, 1, -1, false)]
    [InlineData(0.64, 1.0, 1, -1, false)]  // a capped level's pace
    [InlineData(0.4, 1.0, 1, -1, false)]
    [InlineData(2.0, 1.0, 3, -1, false)]   // a wire that delivers only every third target
    [InlineData(0.64, 0.0, 4, -1, false)]
    [InlineData(2.0, 0.0, 3, 40, true)]    // a stop in mid move that halts the toy
    [InlineData(2.0, 0.0, 3, 40, false)]   // a stop the toy does not act on: it runs its move out
    [InlineData(0.64, 1.0, 4, 41, true)]
    public void A_paced_move_never_runs_faster_than_its_pace_wherever_the_toy_stands(
        double pace, double toyStart, int deliverEvery, int stopAtTick, bool stopHalts)
    {
        var moves = Run(pace, toyStart, deliverEvery, stopAtTick, stopHalts);
        Assert.True(moves.Count > 20);
        Assert.All(moves, m => Assert.InRange(m.Speed, 0, pace + 1e-6));
    }

    [Fact]
    public void A_toy_that_caught_up_moves_in_single_ticks_again()
    {
        var late = Run(2.0, toyStart: 1.0).Skip(40).ToList();
        Assert.NotEmpty(late);
        Assert.All(late, m => Assert.InRange(m.Ms, Tick, Tick + 15));
        Assert.Contains(late, m => m.Speed > 1.5);   // and it strokes at its pace, not slower for ever
    }

    [Fact]
    public void The_first_move_gets_the_time_of_the_longest_way_there()
    {
        var pacer = new MovePacer();
        Assert.Equal(1860, pacer.DurationFor(7, Max, 0.5, Tick, now: 0));        // at most 93 steps away, at half a travel a second
        Assert.Equal(Tick, pacer.DurationFor(7, Max, 0.5, Tick, now: 10_000));   // arrived long ago: nothing to cover
        Assert.Equal(MovePacer.MaxMoveMs, new MovePacer().DurationFor(7, Max, 0.01, Tick, now: 0));   // never longer than the cap
        Assert.Equal(6000, new MovePacer().DurationFor(7, Max, 0.01, 6000, now: 0));                  // nor shorter than the toy's own shortest move
    }

    // The provider forgets on a write that failed or was cancelled: the move may never have left.
    [Fact]
    public void A_write_that_failed_makes_the_place_unknown_again()
    {
        var pacer = new MovePacer();
        pacer.DurationFor(50, Max, 0.5, Tick, now: 0);
        Assert.Equal(Tick, pacer.DurationFor(50, Max, 0.5, Tick, now: 10_000));
        pacer.Forget();
        Assert.Equal(1000, pacer.DurationFor(50, Max, 0.5, Tick, now: 20_000));   // 50 steps either way, at half a travel a second
    }

    // The provider halts once when the stop sets out and again when its reply is back, both counted from when it set
    // out. A move that slipped out in between was cut by the stop at the toy, nobody knows where.
    [Fact]
    public void A_move_written_behind_a_stop_counts_whole()
    {
        var pacer = new MovePacer();
        pacer.DurationFor(0, Max, 0.5, Tick, now: 0);
        Assert.Equal(Tick, pacer.DurationFor(0, Max, 2.0, Tick, now: 10_000));    // at rest at the bottom
        pacer.Halt(now: 10_100);
        Assert.Equal(Tick, pacer.DurationFor(20, Max, 2.0, Tick, now: 10_102));   // slips out behind the stop
        pacer.Halt(now: 10_100);   // the reply came back at 10,300: that move looks finished by then, and is not
        Assert.Equal(300, pacer.DurationFor(40, Max, 2.0, Tick, now: 10_400));    // up to 40 steps away plus the 20 in doubt
    }

    [Fact]
    public void A_stop_in_mid_move_costs_the_rest_of_that_move_not_a_whole_travel()
    {
        var pacer = new MovePacer();
        pacer.DurationFor(50, Max, 0.5, Tick, now: 0);
        Assert.Equal(400, pacer.DurationFor(70, Max, 0.5, Tick, now: 10_000));   // 20 steps at half a travel a second
        pacer.Halt(now: 10_200);   // half way: the toy is at 60, or anywhere on the 10 steps left
        pacer.Halt(now: 10_300);   // the stop is retried: nothing more to add
        Assert.Equal(200, pacer.DurationFor(60, Max, 0.5, Tick, now: 70_000));   // however long it rested
        Assert.Equal(Tick, pacer.DurationFor(60, Max, 0.5, Tick, now: 80_000));
    }

    // Video scripts name no pace and keep their original one-tick timing.
    [Fact]
    public void A_move_nobody_paced_keeps_its_single_tick()
    {
        var pacer = new MovePacer();
        Assert.Equal(Tick, pacer.DurationFor(100, Max, 0, Tick, now: 0));
        Assert.Equal(Tick, pacer.DurationFor(0, Max, 0, Tick, now: 100));
        Assert.Equal(150, pacer.DurationFor(100, Max, 0, 150, now: 200));   // the toy's own message gap, when longer
    }

    // The toy needs far longer than that one tick for a long unpaced move. A paced move sent while it is still on its
    // way must not finish the journey at the toy's top speed.
    [Theory]
    [InlineData(100)]
    [InlineData(300)]
    [InlineData(1000)]
    public void A_paced_move_behind_an_unpaced_one_keeps_its_pace(int gapMs)
    {
        var pacer = new MovePacer();
        var toy = new Toy(0, topTravelsPerSecond: 3.0);
        toy.Move(0, pacer.DurationFor(0, Max, 0.5, Tick, now: 0), now: 0);   // known to stand at the bottom
        long now = 10_000;
        toy.Move(100, pacer.DurationFor(100, Max, 0, Tick, now), now);       // a script: the whole travel in one tick
        now += gapMs;
        Assert.InRange(toy.Move(80, pacer.DurationFor(80, Max, 0.5, Tick, now), now), 0, 0.5 + 1e-6);
    }

    /// <summary>A writer stroking the full travel at <paramref name="pace"/>, one target per tick, into a pacer and a
    /// toy that starts at <paramref name="toyStart"/>. Returns each delivered move with the speed the toy ran it at.</summary>
    private static List<(double Speed, int Ms)> Run(double pace, double toyStart, int deliverEvery = 1,
                                                    int stopAtTick = -1, bool stopHalts = false)
    {
        var pacer = new MovePacer();
        var toy = new Toy(toyStart * Max);
        var moves = new List<(double, int)>();
        double target = 0;
        var up = true;
        long now = 5000;
        for (var i = 0; i < 160; i++, now += Tick)
        {
            target += (up ? 1 : -1) * pace * Tick / 1000.0;
            if (target >= 1) { target = 1; up = false; }
            else if (target <= 0) { target = 0; up = true; }

            if (i == stopAtTick)
            {
                // Half a tick before this one: a stop, as the provider's all-stop tells the pacer.
                pacer.Halt(now - Tick / 2);
                if (stopHalts) toy.Halt(now - Tick / 2);
            }
            if (i % deliverEvery != 0) continue;
            var steps = (int)Math.Round(target * Max);
            var ms = pacer.DurationFor(steps, Max, pace, Tick, now);
            moves.Add((toy.Move(steps, ms, now), ms));
        }
        return moves;
    }

    /// <summary>The real toy: it runs the newest move in a straight line from where it stood when the move arrived,
    /// in the time the move gave it, or at its own top speed when that is not enough.</summary>
    private sealed class Toy
    {
        private readonly double _top;       // steps per ms
        private double _at, _to, _speed;    // steps, steps, steps per ms
        private long _last;

        public Toy(double at, double topTravelsPerSecond = double.PositiveInfinity)
        {
            _at = _to = at;
            _top = topTravelsPerSecond * Max / 1000;
        }

        private void Advance(long now)
        {
            var step = _speed * (now - _last);
            _at = Math.Abs(_to - _at) <= step ? _to : _at + Math.Sign(_to - _at) * step;
            _last = now;
        }

        public void Halt(long now) { Advance(now); _to = _at; _speed = 0; }

        /// <summary>Takes a move and returns the speed it runs at, in travels per second.</summary>
        public double Move(int steps, int ms, long now)
        {
            Advance(now);
            _to = steps;
            _speed = Math.Min(Math.Abs(steps - _at) / ms, _top);
            return _speed * 1000 / Max;
        }
    }
}
