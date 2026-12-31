using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Haptics;
using ConditioningControlPanel.Services.Haptics.Core;
using Xunit;

namespace CCP.Core.Tests;

/// <summary>
/// ccp-bugs #1971: The Handy through Intiface offers one output, a position, and the mixer skipped positions, so
/// triggers, audio sync and browser video never moved it while its own Test did. The mixer now turns the level into
/// strokes for a toy with no level at all, under the same cap and the same stops. A recording stand-in provider, no toy.
/// </summary>
[Collection(SessionStatics.Name)]
public sealed class HapticStrokeTests
{
    private const string Toy = "rec:Toy";
    /// <summary>One position step of the stand-in toy (100 steps): what rounding can add to a move.</summary>
    private const double Step = 0.011;
    /// <summary>The furthest a stroke goes in its first tick from rest (the slow start).</summary>
    private static readonly double FirstMove = StrokeDrive.MaxSpeed * 100 / StrokeDrive.RampMs * 0.1;

    // ------------------------------------------------------------------ the stroke drive alone

    [Theory]
    [InlineData(0.06)]
    [InlineData(0.3)]
    [InlineData(0.7)]
    [InlineData(1.0)]
    public void A_stroke_never_moves_faster_or_further_than_its_level_allows(double level)
    {
        var drive = new StrokeDrive();
        var positions = new List<double>();
        for (var i = 0; i < 300; i++) positions.Add(drive.Step(level, 100) ?? throw new Exception("held at a live level"));
        AssertWithin(positions, level, rounding: 1e-9);
        Assert.True(Turns(positions) >= 4, "the stroke never went up and down");
    }

    [Fact]
    public void A_stroke_starts_slowly_and_starts_slowly_again_after_a_stop()
    {
        var drive = new StrokeDrive();
        Assert.InRange(drive.Step(1.0, 100)!.Value, 1e-6, FirstMove + 1e-9);
        drive.Step(1.0, 100);
        drive.Step(1.0, 100);
        Assert.Equal(StrokeDrive.MaxSpeed, drive.Speed, 6);

        Assert.Null(drive.Step(0, 100));   // a level of zero holds: nothing to send
        var held = drive.Position;
        Assert.Null(drive.Step(double.NaN, 100));
        Assert.Equal(held, drive.Position);
        Assert.Equal(0, drive.Speed);
        Assert.InRange(Math.Abs(drive.Step(1.0, 100)!.Value - held), 1e-6, FirstMove + 1e-9);
    }

    [Fact]
    public void A_stroke_carries_on_from_where_something_else_left_the_toy()
    {
        var drive = new StrokeDrive();
        drive.PlacedAt(0.8);
        Assert.InRange(Math.Abs(drive.Step(1.0, 100)!.Value - 0.8), 1e-6, FirstMove + 1e-9);
    }

    [Fact]
    public void Only_a_toy_with_no_level_and_a_position_it_can_be_paced_on_is_stroked()
    {
        static HapticActuator A(ActuatorType type, bool timed = false) => new() { Type = type, TimedMoves = timed };
        Assert.True(HapticMixer.IsStrokeOnly(new[] { A(ActuatorType.Position, timed: true) }));
        Assert.True(HapticMixer.IsStrokeOnly(new[] { A(ActuatorType.Position, timed: true), A(ActuatorType.Stroke) }));
        Assert.False(HapticMixer.IsStrokeOnly(new[] { A(ActuatorType.Position, timed: true), A(ActuatorType.Position, timed: true) }));   // which axis is the stroke?
        Assert.False(HapticMixer.IsStrokeOnly(new[] { A(ActuatorType.Position) }));   // each step would run at the toy's top speed
        Assert.False(HapticMixer.IsStrokeOnly(new[] { A(ActuatorType.Thrust), A(ActuatorType.Position, timed: true) }));
        Assert.False(HapticMixer.IsStrokeOnly(new[] { A(ActuatorType.Stroke) }));
        Assert.False(HapticMixer.IsStrokeOnly(Array.Empty<HapticActuator>()));
    }

    // ------------------------------------------------------------------ around the middle, on the beat

    /// <summary>A toy that obeys position with duration: a new move starts from wherever the last one got to.</summary>
    private sealed class SimulatedToy
    {
        private double _from, _to; private long _at; private int _ms = 1;
        public double At(long now) => _from + (_to - _from) * Math.Clamp((now - _at) / (double)_ms, 0, 1);
        public void Move(double to, int ms, long now) { _from = At(now); _to = to; _at = now; _ms = Math.Max(1, ms); }
    }

    private static List<(long Ms, double At)> Play(StrokeDrive drive, int seconds, Func<double, double> level, double travel,
        Func<double, IReadOnlyList<double>>? beats = null, int jitterMs = 0, int gapMs = 100)
    {
        var toy = new SimulatedToy(); var pacer = new MovePacer(); var trace = new List<(long, double)>();
        var random = new Random(5); long next = 0;
        for (long now = 0; now < seconds * 1000; now += 5)
        {
            if (now >= next)
            {
                next = now + 100 + (jitterMs > 0 ? random.Next(jitterMs) : 0);
                if (drive.Step(level(now / 1000.0), 100, travel, beats?.Invoke(now)) is { } to)
                {
                    var steps = (int)(to * 100);
                    toy.Move(steps / 100.0, pacer.DurationFor(steps, 100, drive.Speed, gapMs, now), now);
                }
            }
            trace.Add((now, toy.At(now)));
        }
        return trace;
    }

    private static (double Low, double High) Range(IEnumerable<(long Ms, double At)> trace, int fromS, int toS)
    {
        var part = trace.Where(t => t.Ms >= fromS * 1000 && t.Ms < toS * 1000).Select(t => t.At).ToList();
        return (part.Min(), part.Max());
    }

    // ccp-bugs #1971, the Handy 2: a video that built up pushed the stroke to the far end instead of lengthening it.
    [Theory]
    [InlineData(0, 100)]
    [InlineData(40, 100)]
    [InlineData(20, 140)]   // a toy that takes no move shorter than this
    public void A_video_that_builds_up_makes_longer_strokes_around_the_same_middle(int jitterMs, int gapMs)
    {
        var random = new Random(3);
        var trace = Play(new StrokeDrive(), 60, t => Math.Clamp(0.15 + 0.8 * t / 60 + (random.NextDouble() - 0.5) * 0.2, 0.08, 1),
            1.0, null, jitterMs, gapMs);
        var early = Range(trace, 5, 15); var late = Range(trace, 48, 60);
        Assert.InRange((early.Low + early.High) / 2, 0.42, 0.58);
        Assert.InRange((late.Low + late.High) / 2, 0.42, 0.58);
        Assert.True(late.High - late.Low > (early.High - early.Low) * 1.6, $"{early} -> {late}");
        Assert.True(late.Low < early.Low && late.High > early.High);
    }

    [Theory]
    [InlineData(500)]
    [InlineData(640)]
    [InlineData(830)]
    public void A_stroke_turns_on_the_beat(int everyMs)
    {
        IReadOnlyList<double> Beats(double now) => Enumerable.Range(0, 200).Select(i => i * (double)everyMs - now).Where(b => b > 0 && b < 3000).ToList();
        var trace = Play(new StrokeDrive(), 40, _ => 0.6, 1.0, Beats);
        var off = new List<double>();
        for (var i = 400; i < trace.Count - 1; i++)
        {
            if (Math.Sign(trace[i].At - trace[i - 1].At) * Math.Sign(trace[i + 1].At - trace[i].At) >= 0) continue;
            off.Add(Math.Abs((trace[i].Ms + everyMs / 2.0) % everyMs - everyMs / 2.0));
        }
        Assert.True(off.Count >= 10, $"only {off.Count} turns");
        Assert.True(off.Average() < 90, $"turns are {off.Average():0} ms off the beat");
    }

    [Fact]
    public void Turned_down_the_stroke_slows_at_once()
    {
        var drive = new StrokeDrive();
        for (var i = 0; i < 60; i++) drive.Step(1.0, 100, 1.0, null);
        for (var i = 0; i < 10; i++)
        {
            var before = drive.Position;
            Assert.InRange(Math.Abs(drive.Step(0.2, 100, 1.0, null)!.Value - before), 0, StrokeDrive.SpeedFor(0.2) * 0.1 + 1e-9);
        }
    }

    [Theory]
    [InlineData(0.2)]
    [InlineData(0.7)]
    public void The_ceiling_bounds_the_travel_the_length_and_the_speed_at_once(double ceiling)
    {
        var drive = new StrokeDrive();
        for (var i = 0; i < 60; i++) drive.Step(1.0, 100, 1.0, null);
        for (var i = 0; i < 40; i++)   // lowered while it strokes: back inside, never quicker than the new ceiling allows
        {
            var before = drive.Position;
            var p = drive.Step(1.0, 100, ceiling, new[] { 40.0, 90, 200 })!.Value;
            Assert.InRange(Math.Abs(p - before), 0, StrokeDrive.SpeedFor(ceiling) * 0.1 + 1e-9);
            if (i > 35) Assert.InRange(p, -1e-9, ceiling + 1e-9);
        }
        Assert.Null(drive.Step(0, 100, ceiling, null));
        Assert.Equal(0, drive.Speed);
    }

    // ------------------------------------------------------------------ through the mixer

    [Fact]
    public async Task A_level_strokes_a_position_only_toy_up_and_down()
    {
        var (haptics, toy) = await ConnectAsync();
        using (haptics)
        {
            haptics.Mixer.SetLayer(HapticLayer.AudioSync, 1.0);
            await toy.WaitForAsync(() => Turns(toy.Positions) >= 2, "the toy never stroked up and down");
            AssertWithin(toy.Positions, 1.0, Step);
            // Every move names its pace, so the provider can hold it to that wherever the toy really stands.
            Assert.NotEmpty(toy.Paces);
            Assert.All(toy.Paces, pace => Assert.InRange(pace, 1e-6, StrokeDrive.SpeedFor(1.0) + 1e-9));
            haptics.PanicStop();
        }
    }

    [Fact]
    public async Task A_trigger_pulse_moves_it_and_then_it_holds()
    {
        var (haptics, toy) = await ConnectAsync();
        using (haptics)
        {
            haptics.Mixer.Post(new HapticPulse(1.0, 0, 400, 0));
            await toy.WaitForAsync(() => toy.Count > 0, "the pulse never moved the toy");
            await Task.Delay(1200);   // the pulse is over
            var count = toy.Count;
            await Task.Delay(600);
            Assert.Equal(count, toy.Count);
            Assert.True(toy.Holds > 0);
            AssertWithin(toy.Positions, 1.0, Step);
        }
    }

    [Fact]
    public async Task The_master_cap_slows_and_shortens_the_strokes()
    {
        var (haptics, toy) = await ConnectAsync(cap: 0.2);
        using (haptics)
        {
            haptics.Mixer.SetLayer(HapticLayer.AudioSync, 1.0);
            await toy.WaitForAsync(() => Turns(toy.Positions) >= 2, "the toy never stroked up and down");
            AssertWithin(toy.Positions, 0.2, Step);
            Assert.NotEmpty(toy.Paces);
            Assert.All(toy.Paces, pace => Assert.InRange(pace, 1e-6, StrokeDrive.SpeedFor(0.2) + 1e-9));
            haptics.PanicStop();
        }
    }

    [Theory]
    [InlineData(0.05, 1, 1, 1, 0.05)]
    [InlineData(1, 1, 1, 1, 1)]
    [InlineData(1, 0.8, 0.4, 0.5, 0.2)]
    [InlineData(1, 0.25, 1, 1, 0.25)]
    public async Task Pattern_lab_honours_the_selected_intensity_master_cap_and_trim(
        double intensity, double master, double cap, double trim, double limit)
    {
        var (haptics, toy) = await ConnectAsync(cap: cap, trim: trim);
        using (haptics)
        {
            haptics.Settings.GlobalIntensity = master;
            Assert.True(await haptics.TestDeviceAsync(Toy, intensity: intensity, durationMs: 1200));
            await toy.WaitForAsync(() => toy.Holds > 0, "the preview never halted");
            Assert.InRange(toy.Positions.Max(), limit * 0.7, limit);
            Assert.All(toy.Paces, pace => Assert.InRange(pace, 1e-6, StrokeDrive.SpeedFor(limit) + 1e-9));
        }
    }

    [Fact]
    public async Task A_preview_of_an_unpaced_axis_is_refused()
    {
        var (haptics, toy) = await ConnectAsync(timed: false);
        using (haptics)
        {
            Assert.False(await haptics.TestDeviceAsync(Toy));
            Assert.False(await haptics.TestPatternAsync(0.5, 800, VibrationMode.Constant));
            Assert.Empty(toy.Positions);
        }
    }

    [Fact]
    public async Task A_role_mismatch_keeps_layers_and_triggers_off_the_toy()
    {
        var (haptics, toy) = await ConnectAsync();
        using (haptics)
        {
            haptics.DeviceManager.SetRole(Toy, ToyRole.Punish);
            haptics.Settings.V2.Rule(HapticLayer.AudioSync).Target = ToyRole.Reward;
            haptics.Mixer.SetLayer(HapticLayer.AudioSync, 1.0);
            haptics.Mixer.Post(new HapticPulse(1.0, 0, 700, 0, 1, ToyRole.Reward));
            await Task.Delay(600);
            Assert.Empty(toy.Positions);
            haptics.DeviceManager.SetRole(Toy, ToyRole.Reward);
            await toy.WaitForAsync(() => toy.Count > 0, "the matching layer never arrived");
        }
    }

    [Fact]
    public void A_busy_provider_drops_moves_and_a_stop_invalidates_the_entire_earlier_batch()
    {
        var state = new ButtplugProviderV2.SendState { InFlight = true };
        var before = state.Epoch;
        var move = new ActuatorOutput(ActuatorType.Position, 0, .6, .5);
        var script = new ActuatorOutput(ActuatorType.Position, 0, .9);
        var zero = new ActuatorOutput(ActuatorType.Vibrate, 0, 0);
        state.Park(new[] { move, script, zero });
        Assert.Equal(zero, Assert.Single(state.TakePending(before)!));
        state.Park(new[] { move });
        Assert.Null(state.TakePending(before));
        state.Park(new[] { zero });
        state.Invalidate();
        Assert.NotEqual(before, state.Epoch);
        Assert.Null(state.TakePending(before));
        Assert.Null(state.TakePending(state.Epoch));
    }

    [Theory]
    [InlineData("idle", 2)]
    [InlineData("new move", 1)]
    [InlineData("disconnect", 1)]
    public async Task A_failed_native_hold_retries_only_for_the_same_idle_device(string after, int expected)
    {
        var state = new ButtplugProviderV2.SendState();
        var gate = new object();
        var connected = true;
        var attempts = 0;
        Task halt;
        lock (gate)
        {
            halt = state.HaltAsync(gate, () => connected, _ =>
                ++attempts == 1 ? Task.FromException(new IOException("first halt lost")) : Task.CompletedTask);
            Assert.Equal(1, attempts);
            if (after == "disconnect") connected = false;
            if (after == "new move")
                Assert.True(state.TryBegin(new[] { new ActuatorOutput(ActuatorType.Position, 0, .3, .4) },
                                           () => Task.CompletedTask));
        }
        await halt.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Equal(expected, attempts);
    }

    [Theory]
    [InlineData("panic")]
    [InlineData("exit")]
    [InlineData("master off")]
    [InlineData("clear")]
    [InlineData("rule off")]
    public async Task A_stop_holds_it(string stop)
    {
        var (haptics, toy) = await ConnectAsync();
        using (haptics)
        {
            haptics.Mixer.SetLayer(HapticLayer.AudioSync, 1.0);
            await toy.WaitForAsync(() => toy.Count >= 5, "the toy never stroked");

            switch (stop)
            {
                case "panic": haptics.PanicStop(); break;
                case "exit": haptics.ShutdownStop(); break;
                case "master off": haptics.Settings.Enabled = false; break;
                case "clear": await haptics.StopAsync(); break;
                default: haptics.Settings.V2.Rule(HapticLayer.AudioSync).Enabled = false; break;
            }
            await Task.Delay(400);   // a move already on its way may still land
            var count = toy.Count;
            if (stop == "exit") haptics.Mixer.SetLayer(HapticLayer.AudioSync, 1.0);   // refused from here on
            await Task.Delay(700);
            Assert.Equal(count, toy.Count);
            if (stop != "rule off") await toy.WaitForAsync(() => toy.Stops >= 1, "the stop never reached the provider");
            else Assert.True(toy.Holds > 0);
        }
    }

    // The old preview parked the toy on its way out, a full-length move behind the stop.
    [Fact]
    public async Task A_panic_during_the_toys_own_test_is_not_followed_by_a_move()
    {
        var (haptics, toy) = await ConnectAsync();
        using (haptics)
        {
            var test = haptics.TestDeviceAsync(Toy, durationMs: 4000);
            await toy.WaitForAsync(() => toy.Count >= 2, "the test never moved the toy");
            var count = toy.Count;
            haptics.PanicStop();
            Assert.Same(test, await Task.WhenAny(test, Task.Delay(3000)));
            await haptics.Mixer.SetPositionAsync(Toy, 1.0);   // refused inside the panic's mute window
            await Task.Delay(300);
            Assert.Equal(count, toy.Count);
        }
    }

    // Cancelled without a panic (the page starts another preview), the Test leaves the toy where it is too.
    [Fact]
    public async Task A_cancelled_test_does_not_park_the_toy()
    {
        var (haptics, toy) = await ConnectAsync();
        using (haptics)
        {
            using var cancel = new CancellationTokenSource();
            var test = haptics.TestDeviceAsync(Toy, durationMs: 4000, token: cancel.Token);
            await toy.WaitForAsync(() => toy.Count >= 2, "the test never moved the toy");
            var count = toy.Count;
            cancel.Cancel();
            Assert.Same(test, await Task.WhenAny(test, Task.Delay(3000)));
            await Task.Delay(200);
            Assert.Equal(count, toy.Count);
        }
    }

    [Fact]
    public async Task Cancelling_a_preview_halts_an_unacknowledged_move_before_returning()
    {
        var (haptics, toy) = await ConnectAsync();
        using (haptics)
        {
            using var cancel = new CancellationTokenSource();
            var wire = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            toy.Acknowledgement = wire.Task;
            try
            {
                var test = haptics.TestDeviceAsync(Toy, durationMs: 4000, token: cancel.Token);
                await toy.WaitForAsync(() => toy.Count > 0, "the move never started");
                cancel.Cancel();
                Assert.False(await test.WaitAsync(TimeSpan.FromSeconds(2)));
                Assert.True(toy.Holds > 0);
                var before = toy.Count;
                wire.SetResult();
                await Task.Delay(350);
                Assert.Equal(before, toy.Count);
            }
            finally { wire.TrySetResult(); }
        }
    }

    // The automatic strokes resume from the script's last position.
    [Fact]
    public async Task A_toy_that_something_else_placed_is_left_alone_and_resumes_from_there()
    {
        var (haptics, toy) = await ConnectAsync();
        using (haptics)
        {
            haptics.Mixer.SetLayer(HapticLayer.AudioSync, 1.0);
            await toy.WaitForAsync(() => toy.Count >= 3, "the toy never stroked");

            await haptics.Mixer.SetPositionAsync(Toy, 0.8);
            await Task.Delay(250);   // a move already on its way may still land
            toy.Clear();
            await Task.Delay(250);
            Assert.Equal(0, toy.Count);

            await toy.WaitForAsync(() => toy.Count > 0, "the strokes never came back");
            Assert.InRange(Math.Abs(toy.Positions[0] - 0.8), 0, FirstMove + Step);
            haptics.PanicStop();
        }
    }

    [Theory]
    [InlineData("flat")]
    [InlineData("seek")]
    [InlineData("stop")]
    public async Task A_script_interrupts_a_blocked_preview_and_retries_only_the_current_position(string next)
    {
        var dir = Directory.CreateTempSubdirectory("ccp-blocked-script-").FullName;
        var wire = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            var video = Path.Combine(dir, "clip.mp4");
            File.WriteAllText(Path.ChangeExtension(video, ".funscript"),
                "{\"actions\":[{\"at\":0,\"pos\":50},{\"at\":15000,\"pos\":50},{\"at\":30000,\"pos\":75},{\"at\":60000,\"pos\":75}]}");
            var (haptics, toy) = await ConnectAsync(funScript: true);
            using (haptics)
            using (var cancel = new CancellationTokenSource())
            {
                var other = new Recorder(new[] { ActuatorType.Position }, true) { Key = "second" };
                haptics.DeviceManager.Register(other);
                Assert.True(await other.ConnectAsync(CancellationToken.None));
                haptics.DeviceManager.Rebuild();
                toy.Acknowledgement = wire.Task;
                var test = haptics.TestDeviceAsync(Toy, durationMs: 8000, token: cancel.Token);
                await toy.WaitForAsync(() => toy.Count > 0, "the preview never moved");
                haptics.FunScript.OnVideoStarted(video);
                await toy.WaitForAsync(() => haptics.FunScript.IsActive, "the script never loaded");
                haptics.FunScript.OnPlaybackTimeMs(2000);
                await toy.WaitForAsync(() => toy.Holds > 0, "the script did not interrupt the preview");
                Assert.Single(toy.Positions);
                if (next == "stop") haptics.FunScript.OnVideoStopped();
                if (next == "seek") haptics.FunScript.OnPlaybackTimeMs(40000);
                cancel.Cancel();
                await test.WaitAsync(TimeSpan.FromSeconds(2));
                wire.SetResult();
                if (next != "stop")
                    await toy.WaitForAsync(() => toy.Count >= 2, "the current script frame never reached the device");
                await Task.Delay(250);
                if (next == "stop") Assert.Single(toy.Positions);
                else Assert.Equal(next == "seek" ? .75 : .50, Assert.Single(toy.Positions.Skip(1)));
                Assert.Equal(next == "seek" ? new[] { .50, .75 } : new[] { .50 }, other.Positions);
            }
        }
        finally
        {
            wire.TrySetResult();
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    [Theory]
    [InlineData("pause")]
    [InlineData("past end")]
    [InlineData("lost axis")]
    public async Task Resuming_a_flat_script_reclaims_the_device_after_a_gap(string gap)
    {
        var dir = Directory.CreateTempSubdirectory("ccp-resume-script-").FullName;
        try
        {
            var video = Path.Combine(dir, "clip.mp4");
            File.WriteAllText(Path.ChangeExtension(video, ".funscript"),
                "{\"actions\":[{\"at\":0,\"pos\":50},{\"at\":30000,\"pos\":50},{\"at\":60000,\"pos\":50}]}");
            var (haptics, toy) = await ConnectAsync(funScript: true);
            using (haptics)
            using (var cancel = new CancellationTokenSource())
            {
                var player = haptics.FunScript;
                player.OnVideoStarted(video);
                await toy.WaitForAsync(() => player.IsActive, "the script never loaded");
                player.OnPlaybackTimeMs(2000);
                await toy.WaitForAsync(() => toy.Count > 0, "the first placement never arrived");
                Assert.Equal(new[] { .5 }, toy.Positions);
                Task<bool>? preview = null;
                if (gap == "pause")
                {
                    await Task.Delay(FunScriptService.StaleMs + StrokeDrive.YieldMs + 300);
                    preview = haptics.TestDeviceAsync(Toy, durationMs: 8000, token: cancel.Token);
                    await toy.WaitForAsync(() => toy.Paces.Length > 0, "the preview never took over");
                }
                else
                {
                    if (gap == "lost axis") haptics.DeviceManager.SetEnabled(Toy, false);
                    player.OnPlaybackTimeMs(gap == "past end" ? 65000 : 2000);
                    await Task.Delay(250);
                    if (gap == "lost axis") haptics.DeviceManager.SetEnabled(Toy, true);
                }
                toy.Clear();
                var holds = toy.Holds;
                player.OnPlaybackTimeMs(2000);
                await toy.WaitForAsync(() => toy.Positions.Length > toy.Paces.Length,
                                       "the resumed flat position was skipped");
                Assert.Equal(.5, toy.Positions.Last());
                if (preview != null)
                {
                    Assert.True(toy.Holds > holds, "the resumed script did not halt the preview");
                    cancel.Cancel();
                    await preview.WaitAsync(TimeSpan.FromSeconds(2));
                }
            }
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }

    [Fact]
    public async Task A_disabled_toy_still_gets_its_hold_while_a_script_claims_the_other_toy()
    {
        var (haptics, toy) = await ConnectAsync();
        using (haptics)
        using (var cancel = new CancellationTokenSource())
        {
            var other = new Recorder(new[] { ActuatorType.Position }, true) { Key = "second" };
            haptics.DeviceManager.Register(other);
            Assert.True(await other.ConnectAsync(CancellationToken.None));
            haptics.DeviceManager.Rebuild();
            var wire = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            toy.Acknowledgement = wire.Task;
            try
            {
                var test = haptics.TestDeviceAsync(Toy, durationMs: 8000, token: cancel.Token);
                await toy.WaitForAsync(() => toy.Count > 0, "the preview never started");
                haptics.DeviceManager.SetEnabled(Toy, false);
                haptics.Mixer.YieldStrokes(5000);
                await haptics.SetPositionAsync(.5);
                Assert.Equal(new[] { .5 }, other.Positions);
                await toy.WaitForAsync(() => toy.Holds > 0, "the disabled toy never got a hold")
                         .WaitAsync(TimeSpan.FromSeconds(2));
                Assert.Single(toy.Positions);
                Assert.Equal(0, other.Holds);
                cancel.Cancel();
                await test.WaitAsync(TimeSpan.FromSeconds(2));
            }
            finally { wire.TrySetResult(); }
        }
    }

    // A script writes a position only when it changes, so a flat passage is silence from it. Only its claim, renewed
    // on every render tick, keeps the level from stroking the toy meanwhile.
    [Fact]
    public async Task A_playing_video_script_keeps_the_strokes_off_through_a_flat_passage()
    {
        var dir = Directory.CreateTempSubdirectory("ccp-funscript-1971-").FullName;
        try
        {
            var video = Path.Combine(dir, "clip.mp4");
            File.WriteAllText(Path.ChangeExtension(video, ".funscript"),
                "{\"actions\":[{\"at\":0,\"pos\":50},{\"at\":30000,\"pos\":50},{\"at\":60000,\"pos\":50}]}");
            var (haptics, toy) = await ConnectAsync(funScript: true);
            using (haptics)
            {
                var watch = System.Diagnostics.Stopwatch.StartNew();
                async Task PlayAsync(Func<bool> until, int forMs)
                {
                    var end = watch.ElapsedMilliseconds + forMs;
                    while (watch.ElapsedMilliseconds < end && !until())
                    {
                        haptics.FunScript.OnPlaybackTimeMs(2000 + watch.ElapsedMilliseconds);
                        await Task.Delay(40);
                    }
                }

                haptics.FunScript.OnVideoStarted(video);
                await PlayAsync(() => toy.Count > 0, 5000);
                Assert.Equal(new[] { 0.5 }, toy.Positions);   // the script placed the toy, once

                haptics.Mixer.SetLayer(HapticLayer.AudioSync, 1.0);
                await PlayAsync(() => false, 1800);   // well past the wait after a single placement
                Assert.Equal(new[] { 0.5 }, toy.Positions);

                haptics.FunScript.OnVideoStopped();
                await toy.WaitForAsync(() => toy.Count > 1, "the strokes never came back after the video stopped");
                Assert.InRange(Math.Abs(toy.Positions[1] - 0.5), 0, FirstMove + Step);
                haptics.PanicStop();
            }
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }

    // A toy that has a level keeps it, and its position stays the video script's alone. A position the provider
    // cannot pace is not stroked either.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_toy_with_a_level_or_an_unpaced_position_is_not_stroked(bool withLevel)
    {
        var (haptics, toy) = withLevel
            ? await ConnectAsync(1.0, false, true, 1.0, ActuatorType.Thrust, ActuatorType.Position)
            : await ConnectAsync(timed: false);
        using (haptics)
        {
            haptics.Mixer.SetLayer(HapticLayer.AudioSync, 1.0);
            if (withLevel) await toy.WaitForAsync(() => toy.PeakLevel > 0.5, "the toy never got its level");
            await Task.Delay(600);
            Assert.Equal(0, toy.Count);
            haptics.PanicStop();
        }
    }

    // A trim so low that an ordinary vibration would stay silent holds this toy too.
    [Fact]
    public async Task A_level_too_faint_for_a_vibration_holds_it()
    {
        var (haptics, toy) = await ConnectAsync(trim: 0.04);
        using (haptics)
        {
            haptics.Mixer.SetLayer(HapticLayer.AudioSync, 1.0);
            await Task.Delay(600);
            Assert.Equal(0, toy.Count);
            haptics.PanicStop();
        }
    }

    // ------------------------------------------------------------------ helpers

    /// <summary>How many times a run of positions changed direction.</summary>
    private static int Turns(IReadOnlyList<double> positions)
    {
        int turns = 0, heading = 0;
        for (var i = 1; i < positions.Count; i++)
        {
            var d = Math.Sign(positions[i] - positions[i - 1]);
            if (d == 0) continue;
            if (heading != 0 && d != heading) turns++;
            heading = d;
        }
        return turns;
    }

    /// <summary>Every move is within the level's speed, and once inside the level's stroke the toy stays inside it.
    /// The run starts from the bottom of the travel, where a fresh drive believes the toy stands.</summary>
    private static void AssertWithin(IReadOnlyList<double> positions, double level, double rounding)
    {
        var farthest = StrokeDrive.SpeedFor(level) * 0.1 + rounding;
        var last = 0.0;
        foreach (var p in positions)
        {
            Assert.InRange(Math.Abs(p - last), 0, farthest);
            Assert.InRange(p, 0, level + rounding);
            last = p;
        }
    }

    private static async Task<(HapticService, Recorder)> ConnectAsync(double cap = 1.0, bool funScript = false, bool timed = true,
                                                                      double trim = 1.0, params ActuatorType[] actuators)
    {
        var settings = new HapticSettings { Enabled = true, FunScriptEnabled = funScript, FunScriptToVibeConversion = funScript };
        settings.EnsureV2Migrated();
        foreach (var key in new[] { "lovense", "buttplug", "mock" }) settings.V2.Provider(key).Enabled = false;
        settings.V2.Provider("rec").Enabled = true;
        settings.V2.SoftRampMs = 1;
        settings.V2.Rule(HapticLayer.AudioSync).Enabled = true;
        settings.V2.Rule(HapticLayer.AudioSync).Intensity = 1.0;
        settings.V2.MasterCap = cap;
        settings.V2.Device(Toy).IntensityTrim = trim;
        settings.GlobalIntensity = 1.0;
        var haptics = new HapticService(settings);
        var provider = new Recorder(actuators.Length == 0 ? new[] { ActuatorType.Position } : actuators, timed);
        haptics.DeviceManager.Register(provider);
        Assert.True(await haptics.DeviceManager.ConnectAsync());
        return (haptics, provider);
    }

    /// <summary>A stand-in toy that keeps every position it was sent, in order, with the pace each one named.</summary>
    private sealed class Recorder : IHapticProviderV2
    {
        private readonly object _gate = new();
        private readonly List<double> _positions = new();
        private readonly List<double> _paces = new();
        private readonly ButtplugProviderV2.SendState _dispatch = new();
        private readonly ActuatorType[] _types;
        private readonly bool _timed;
        private bool _connected;
        private double _peak;
        private int _stops;
        private int _holds;

        public Recorder(ActuatorType[] types, bool timed) => (_types, _timed) = (types, timed);

        public string Key { get; init; } = "rec";
        public string DisplayName => "Recorder";
        public bool IsConnected => _connected;
        public double[] Positions { get { lock (_gate) return _positions.ToArray(); } }
        /// <summary>The pace of every position the mixer's strokes sent (a direct placement names none).</summary>
        public double[] Paces { get { lock (_gate) return _paces.ToArray(); } }
        public int Count { get { lock (_gate) return _positions.Count; } }
        public double PeakLevel { get { lock (_gate) return _peak; } }
        public int Stops => Volatile.Read(ref _stops);
        public int Holds => Volatile.Read(ref _holds);
        public Task Acknowledgement { get; set; } = Task.CompletedTask;
        public void Clear() { lock (_gate) { _positions.Clear(); _paces.Clear(); } }

        public IReadOnlyList<HapticDevice> Devices => !_connected ? Array.Empty<HapticDevice>() : new[]
        {
            new HapticDevice
            {
                Id = "Toy", ProviderKey = Key, Name = "Toy " + Key, IsConnected = true,
                Actuators = _types.Select(t => new HapticActuator
                {
                    Type = t, Index = 0, Steps = t == ActuatorType.Position ? 100 : 20,
                    TimedMoves = t == ActuatorType.Position && _timed
                }).ToList()
            }
        };

#pragma warning disable CS0067
        public event EventHandler? DevicesChanged;
        public event EventHandler<HapticToyEvent>? ToyEvent;
        public event EventHandler<string>? Error;
#pragma warning restore CS0067

        public Task<bool> ConnectAsync(CancellationToken ct) { _connected = true; return Task.FromResult(true); }
        public Task DisconnectAsync() { _connected = false; return Task.CompletedTask; }

        public async Task SetOutputsAsync(string deviceId, IReadOnlyList<ActuatorOutput> outputs, CancellationToken ct)
        {
            Task HaltAsync() => _dispatch.HaltAsync(_gate, () => _connected, _ =>
            {
                Interlocked.Increment(ref _holds);
                return Task.CompletedTask;
            });
            if (outputs[0].Hold)
            {
                await HaltAsync();
                return;
            }
            lock (_gate)
            {
                if (!_dispatch.TryBegin(outputs, HaltAsync)) return;
                foreach (var o in outputs)
                {
                    if (o.Type != ActuatorType.Position) { _peak = Math.Max(_peak, o.Intensity); continue; }
                    _positions.Add(o.Intensity);
                    if (o.Pace > 0) _paces.Add(o.Pace);
                }
            }
            try { if (outputs[0].Type == ActuatorType.Position) await Acknowledgement; }
            finally { lock (_gate) _dispatch.InFlight = false; }
        }

        public Task StopAllAsync() { Interlocked.Increment(ref _stops); return Task.CompletedTask; }
        public Task<bool> PingAsync() => Task.FromResult(_connected);

        public async Task WaitForAsync(Func<bool> done, string what)
        {
            for (var i = 0; i < 160 && !done(); i++) await Task.Delay(50);
            Assert.True(done(), what);
        }

        public void Dispose() { }
    }
}
