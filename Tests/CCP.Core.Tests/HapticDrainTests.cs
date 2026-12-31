using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ConditioningControlPanel;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Models.CommandData;
using ConditioningControlPanel.Services.Commands;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Haptics.Core;
using Xunit;

namespace CCP.Core.Tests;

/// <summary>
/// Review Y2 (row B26): closing the app spent its one exit stop first, then the mixer loop and the timers kept
/// running through teardown, and a looping remote pattern, a keyword pulse or audio sync could set a level again.
/// After the exit stop every drive call is a no-op and only zeros go out. A recording stand-in provider, no toy.
/// </summary>
[Collection(SessionStatics.Name)]
public sealed class HapticDrainTests
{
    [Fact]
    public async Task After_the_exit_stop_a_drive_call_sends_nothing_but_zero()
    {
        var (haptics, provider) = await ConnectAsync();
        using (haptics)
        {
            // Control: before the exit stop a layer drives the toy.
            haptics.Mixer.SetLayer(HapticLayer.AudioSync, 1.0);
            await provider.WaitForAsync(() => provider.Last > 0.5, "the toy never got its level before the stop");

            haptics.ShutdownStop();
            await provider.WaitForAsync(() => provider.Last == 0, "the exit stop never sent a zero");
            provider.ResetPeak();

            // Every drive path, after the exit stop.
            var mixer = haptics.Mixer;
            mixer.SetLayer(HapticLayer.AudioSync, 1.0);
            mixer.SetLayerPerActuator(HapticLayer.AudioSync, new[] { 1.0, 1.0 });
            mixer.SetLayerByToy(HapticLayer.AudioSync, 1.0, null,
                new Dictionary<string, ToyLayerValue> { ["rec:Toy"] = new ToyLayerValue(1.0, null) });
            mixer.PlayLayerEnvelope(HapticLayer.AudioSync, new[] { 1.0, 1.0, 1.0 }, 2000);
            var seq = mixer.Post(new HapticPulse(1.0, 0, 800, 0));
            Assert.True(seq.Completion.IsCompleted);
            await mixer.SetPositionAsync("rec:Toy", 1.0);
            mixer.SetLayer(HapticLayer.AudioSync, 0);   // a zero is still accepted

            await Task.Delay(600);   // several ticks of the output loop
            Assert.Equal(0, provider.Peak);
            Assert.Equal(0, provider.Positions);
            Assert.Equal(0, mixer.GetLayer(HapticLayer.AudioSync));
        }
    }

    // Row C2: a drive call that passed the cheap draining check and then waited on the mixer's lock while the exit
    // stop cleared everything must not write its level afterwards. The test holds the mixer's lock (reflection, the
    // lock is private) so the call is parked on it, runs the real exit stop on the same thread (the lock is
    // re-entrant), then lets the call go.
    [Theory]
    [InlineData("SetLayer")]
    [InlineData("SetLayerByToy")]
    [InlineData("SetLayerPerActuator")]
    [InlineData("PlayLayerEnvelope")]
    [InlineData("Play")]
    public async Task A_drive_call_parked_on_the_lock_through_the_exit_stop_sends_nothing(string call)
    {
        var (haptics, provider) = await ConnectAsync();
        using (haptics)
        {
            var mixer = haptics.Mixer;
            var gate = typeof(HapticMixer).GetField("_gate", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
                .GetValue(mixer)!;
            HapticSequence? seq = null;
            var driver = new Thread(() =>
            {
                switch (call)
                {
                    case "SetLayer": mixer.SetLayer(HapticLayer.AudioSync, 1.0); break;
                    case "SetLayerByToy": mixer.SetLayerByToy(HapticLayer.AudioSync, 1.0, null,
                        new Dictionary<string, ToyLayerValue> { ["rec:Toy"] = new ToyLayerValue(1.0, null) }); break;
                    case "SetLayerPerActuator": mixer.SetLayerPerActuator(HapticLayer.AudioSync, new[] { 1.0, 1.0 }); break;
                    case "PlayLayerEnvelope": mixer.PlayLayerEnvelope(HapticLayer.AudioSync, new[] { 1.0, 1.0, 1.0 }, 2000); break;
                    case "Play": seq = mixer.Post(new HapticPulse(1.0, 0, 800, 0)); break;
                }
            }) { IsBackground = true };

            Monitor.Enter(gate);
            try
            {
                driver.Start();
                var waited = System.Diagnostics.Stopwatch.StartNew();
                while ((driver.ThreadState & ThreadState.WaitSleepJoin) == 0 && waited.ElapsedMilliseconds < 5000) Thread.Sleep(1);
                Assert.True((driver.ThreadState & ThreadState.WaitSleepJoin) != 0, "the drive call never reached the mixer's lock");
                mixer.ShutdownStopBlocking(TimeSpan.FromMilliseconds(50));   // the exit stop: flag up, everything cleared
            }
            finally { Monitor.Exit(gate); }
            Assert.True(driver.Join(5000));

            await Task.Delay(600);   // several ticks of the output loop
            Assert.Equal(0, provider.Peak);
            Assert.Equal(0, mixer.GetLayer(HapticLayer.AudioSync));
            if (call == "Play") Assert.True(seq!.Completion.IsCompleted);
        }
    }

    // Row C5: a per-toy Test drives the provider around the mixer, so the mixer's exit stop alone cannot end it;
    // the exit stop cancels it as the panic stop does, and the test's own finally zeroes the toy.
    [Fact]
    public async Task The_exit_stop_ends_a_per_toy_test_that_is_playing()
    {
        var (haptics, provider) = await ConnectAsync();
        using (haptics)
        {
            var test = haptics.TestDeviceAsync("rec:Toy", durationMs: 8000);
            await provider.WaitForAsync(() => provider.Last > 0, "the per-toy test never drove the toy");

            haptics.ShutdownStop();
            Assert.Same(test, await Task.WhenAny(test, Task.Delay(2000)));   // ended, not played out its 8 s
            await provider.WaitForAsync(() => provider.Last == 0, "the per-toy test left the toy running");
            provider.ResetPeak();
            await Task.Delay(400);
            Assert.Equal(0, provider.Peak);
        }
    }

    // Row B91: a per-toy Test started after the exit stop is refused at once and sends nothing.
    [Fact]
    public async Task A_per_toy_test_started_after_the_exit_stop_sends_nothing()
    {
        var (haptics, provider) = await ConnectAsync();
        using (haptics)
        {
            haptics.ShutdownStop();
            provider.ResetPeak();
            var waited = System.Diagnostics.Stopwatch.StartNew();
            Assert.False(await haptics.TestDeviceAsync("rec:Toy", durationMs: 2000));
            Assert.True(waited.ElapsedMilliseconds < 500, "the refused test still played");
            Assert.Equal(0, provider.Peak);
        }
    }

    // Row B91: a Test that is playing when the mixer's drain begins sends no further level, even before its token
    // is cancelled (the mixer's own exit stop here, which does not cancel it).
    [Fact]
    public async Task A_playing_per_toy_test_sends_no_level_once_the_drain_began()
    {
        var (haptics, provider) = await ConnectAsync();
        using (haptics)
        {
            var test = haptics.TestDeviceAsync("rec:Toy", durationMs: 8000);
            await provider.WaitForAsync(() => provider.Last > 0, "the per-toy test never drove the toy");
            haptics.Mixer.ShutdownStopBlocking(TimeSpan.FromMilliseconds(50));
            Assert.Same(test, await Task.WhenAny(test, Task.Delay(1000)));
            await provider.WaitForAsync(() => provider.Last == 0, "the per-toy test left the toy running");
            provider.ResetPeak();
            await Task.Delay(400);
            Assert.Equal(0, provider.Peak);
        }
    }

    // Row B91: the Haptics page's Test waits on a slow ping; a panic that comes meanwhile wins and the three pulses
    // never play.
    [Fact]
    public async Task A_panic_during_the_test_ping_keeps_the_pulses_from_playing()
    {
        var (haptics, provider) = await ConnectAsync();
        using (haptics)
        {
            var ping = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            provider.PingHook = () => ping.Task;
            var test = haptics.TestAsync();
            await provider.WaitForAsync(() => provider.PingCalled, "the test never pinged");
            haptics.PanicStop();
            provider.ResetPeak();
            ping.SetResult(true);
            Assert.Same(test, await Task.WhenAny(test, Task.Delay(800)));   // returned, did not play its 2.2 s pattern
            await Task.Delay(300);
            Assert.Equal(0, provider.Peak);
        }
    }

    // Row C40: a per-toy Test's level is in flight when the exit stop begins. Lovense drops a command sent while an
    // earlier one is in flight, and the app ends right after the exit's stop, so the stop waits for the Test: its
    // level lands, then its own zero, then the mixer's stop. The toy ends at zero.
    [Fact]
    public async Task The_exit_stop_waits_for_a_tests_level_in_flight_so_the_toy_ends_at_zero()
    {
        var (haptics, provider) = await ConnectAsync();
        using (haptics)
        {
            var test = haptics.TestDeviceAsync("rec:Toy", durationMs: 8000);
            await provider.WaitForAsync(() => provider.Last > 0, "the per-toy test never drove the toy");
            provider.HoldLevels = true;
            await provider.WaitForAsync(() => provider.LevelInFlight, "no level went in flight");

            var exit = Task.Run(haptics.ShutdownStop);
            await provider.WaitForAsync(() => haptics.Mixer.IsDraining, "the exit stop never began");
            provider.Release();   // the level on the wire lands
            Assert.Same(exit, await Task.WhenAny(exit, Task.Delay(5000)));
            await Task.WhenAny(test, Task.Delay(1000));
            Assert.Equal(0, provider.Last);
        }
    }

    // Row C54: with a Test running, the exit stop waited up to 1 s for the Test before it sent any all-stop, but the
    // crash handler's and the dead-man switch's last stop gives up after 500 ms (ToyLastStop.LimitMs) and the process
    // ends, so no stop reached the toy at all. The Test's level is held on the wire here for the whole check, so the
    // Test cannot end; the provider must still see an all-stop inside that same 500 ms bound.
    [Fact]
    public async Task With_a_test_held_the_exit_stop_reaches_the_toy_inside_the_last_stops_bound()
    {
        var (haptics, provider) = await ConnectAsync();
        using (haptics)
        {
            var test = haptics.TestDeviceAsync("rec:Toy", durationMs: 8000);
            await provider.WaitForAsync(() => provider.Last > 0, "the per-toy test never drove the toy");
            provider.HoldLevels = true;
            await provider.WaitForAsync(() => provider.LevelInFlight, "no level went in flight");
            var stopsBefore = provider.Stops;
            provider.StopSeen.Reset();

            var exit = new Thread(haptics.ShutdownStop) { IsBackground = true };
            exit.Start();
            try
            {
                Assert.True(provider.StopSeen.Wait(500), "no all-stop reached the provider inside the last stop's 500 ms");
                Assert.True(provider.LevelInFlight);   // the Test is still held: the stop did not wait for it
                Assert.False(test.IsCompleted);
                Assert.True(provider.Stops > stopsBefore);
            }
            finally { provider.Release(); }
            Assert.True(exit.Join(5000));
            await Task.WhenAny(test, Task.Delay(1000));
            Assert.Equal(0, provider.Last);
        }
    }

    [Theory]
    [InlineData(0, 1, 100, 0)]
    [InlineData(0.01, 1, 100, 0.06)]
    [InlineData(0.01, 0.05, 100, 0.05)]
    [InlineData(1, 0.5, 3, 1.0 / 3)]
    [InlineData(1, 0.2, 3, 0)]
    [InlineData(1, 0.5, 20, 0.5)]
    public async Task MasterAndCapApplyToLayersPulsesAndTheDeviceTest(double master, double cap, int steps, double expected)
    {
        var (haptics, provider) = await ConnectAsync(steps);
        using (haptics)
        {
            haptics.Settings.GlobalIntensity = master;
            haptics.Settings.V2.MasterCap = cap;
            haptics.Settings.V2.Rule(HapticLayer.AudioSync).Intensity = 1;
            var mixer = haptics.Mixer;
            async Task CheckPeak()
            {
                if (expected > 0) await provider.WaitForAsync(() => provider.Peak > 0, "missing output");
                else await Task.Delay(350);
                Assert.Equal(expected, provider.Peak, 8);
            }
            mixer.SetLayer(HapticLayer.AudioSync, 1);
            await CheckPeak();
            mixer.SetLayer(HapticLayer.AudioSync, 0);
            await provider.WaitForAsync(() => provider.Last == 0, "layer did not stop");
            provider.ResetPeak();
            var pulse = mixer.Post(new HapticPulse(1, 0, 2000, 0));
            await CheckPeak();
            pulse.Cancel();
            await provider.WaitForAsync(() => provider.Last == 0, "pulse did not stop");
            provider.ResetPeak();
            Assert.True(await haptics.TestDeviceAsync("rec:Toy", intensity: 1, durationMs: 400));
            Assert.Equal(expected, provider.Peak, 8);
        }
    }

    [Fact]
    public async Task ThreeCompanionCommandsDoNotAddAndCancelAllStopsTheLastPulse()
    {
        var (haptics, provider) = await ConnectAsync();
        using (haptics)
        {
            var saved = (CoreSettings.ServiceProvider, CoreAccount.HasLabAccessProvider, CoreHaptics.Service, AiCommandService.LiveActionSink);
            var service = new SettingsService();
            var lines = new System.Collections.Concurrent.ConcurrentQueue<string>();
            try
            {
                CoreSettings.ServiceProvider = () => service;
                CoreAccount.HasLabAccessProvider = () => true;
                CoreHaptics.Service = haptics;
                AiCommandService.LiveActionSink = lines.Enqueue;
                var prompt = service.Current.CompanionPrompt;
                prompt.AllowAiToControlEffects = prompt.AllowAiHaptic = true;
                prompt.MaxAiHapticIntensity = 0.3;
                var commands = new AiCommandService();
                commands.BeginBatch();
                for (var i = 0; i < 3; i++)
                    commands.ExecuteCommand(new AiCommandData { Command = AICommandType.haptic, Data = new HapticCommandData(1, 8) });
                await provider.WaitForAsync(() => provider.Last > 0, "companion did not start");
                Assert.Equal(3, lines.Count(line => line.Contains("30%")));
                Assert.InRange(provider.Peak, 0.01, 0.3);
                AiCommandService.CancelAll();
                await provider.WaitForAsync(() => provider.Last == 0, "companion did not stop");
                provider.ResetPeak();
                await Task.Delay(500);
                Assert.Equal(0, provider.Peak);
            }
            finally
            {
                AiCommandService.CancelAll();
                (CoreSettings.ServiceProvider, CoreAccount.HasLabAccessProvider, CoreHaptics.Service, AiCommandService.LiveActionSink) = saved;
            }
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task MasterOffOrPanicCancelsTheTestWithoutAParkingMove(bool turnOff)
    {
        var (haptics, provider) = await ConnectAsync(positionOnly: true);
        using (haptics)
        {
            var test = haptics.TestDeviceAsync("rec:Toy", durationMs: 8000);
            await provider.WaitForAsync(() => provider.Positions > 0, "test never started");
            var beforeStop = provider.Positions;
            if (turnOff) haptics.Settings.Enabled = false;
            else haptics.PanicStop();
            await haptics.Mixer.SetPositionAsync("rec:Toy", .5);
            Assert.Same(test, await Task.WhenAny(test, Task.Delay(1500)));
            await test;
            await Task.Delay(650);
            Assert.Equal(!turnOff, haptics.Mixer.IsGateOpen);
            Assert.Equal(beforeStop, provider.Positions);
        }
    }

    [Fact]
    public async Task PositionScriptsCannotBorrowATestWhileMasterIsOff()
    {
        var (haptics, provider) = await ConnectAsync();
        using (haptics)
        {
            haptics.Settings.Enabled = false;
            await Task.Delay(650);
            haptics.Mixer.AllowTestWindow(2000);
            Assert.True(haptics.Mixer.IsGateOpen);
            provider.ResetPeak();
            await haptics.SetPositionAsync(.5);
            Assert.Equal(0, provider.Positions);
        }
    }

    private static async Task<(HapticService, RecordingProvider)> ConnectAsync(int steps = 20, bool positionOnly = false)
    {
        var settings = new HapticSettings { Enabled = true };
        settings.EnsureV2Migrated();
        foreach (var key in new[] { "lovense", "buttplug", "mock" }) settings.V2.Provider(key).Enabled = false;
        settings.V2.Provider("rec").Enabled = true;
        settings.V2.SoftRampMs = 1;
        settings.V2.Rule(HapticLayer.AudioSync).Enabled = true;
        settings.V2.MasterCap = 1.0;
        settings.GlobalIntensity = 1.0;
        var haptics = new HapticService(settings);
        var provider = new RecordingProvider { Steps = steps, PositionOnly = positionOnly };
        haptics.DeviceManager.Register(provider);
        Assert.True(await haptics.DeviceManager.ConnectAsync());
        return (haptics, provider);
    }

    private sealed class RecordingProvider : IHapticProviderV2
    {
        private readonly object _gate = new();
        private bool _connected;
        private double _last, _peak;
        private int _positions;

        public int Steps { get; init; }
        public bool PositionOnly { get; init; }
        public string Key => "rec";
        public string DisplayName => "Recorder";
        public bool IsConnected => _connected;
        public double Last { get { lock (_gate) return _last; } }
        public double Peak { get { lock (_gate) return _peak; } }
        public int Positions { get { lock (_gate) return _positions; } }
        public void ResetPeak() { lock (_gate) (_peak, _positions) = (0, 0); }

        public IReadOnlyList<HapticDevice> Devices => !_connected ? Array.Empty<HapticDevice>() : new[]
        {
            new HapticDevice
            {
                Id = "Toy", ProviderKey = Key, Name = "Toy", IsConnected = true, Actuators = PositionOnly
                    ? new List<HapticActuator> { new() { Type = ActuatorType.Position, Index = 0, Steps = 100, TimedMoves = true } }
                    : new List<HapticActuator>
                {
                    new() { Type = ActuatorType.Vibrate, Index = 0, Steps = this.Steps },
                    new() { Type = ActuatorType.Vibrate, Index = 1, Steps = this.Steps },
                    new() { Type = ActuatorType.Position, Index = 0, Steps = 100 },
                }
            }
        };

#pragma warning disable CS0067
        public event EventHandler? DevicesChanged;
        public event EventHandler<HapticToyEvent>? ToyEvent;
        public event EventHandler<string>? Error;
#pragma warning restore CS0067

        public Task<bool> ConnectAsync(CancellationToken ct) { _connected = true; return Task.FromResult(true); }
        public Task DisconnectAsync() { _connected = false; return Task.CompletedTask; }

        public Task SetOutputsAsync(string deviceId, IReadOnlyList<ActuatorOutput> outputs, CancellationToken ct)
        {
            lock (_gate)
            {
                if (_gone) return Task.CompletedTask;
                if (outputs.Any(o => o.Type == ActuatorType.Position && !o.Hold)) _positions++;
                var levels = outputs.Where(o => o.Type != ActuatorType.Position).ToList();
                if (levels.Count == 0) return Task.CompletedTask;
                if (_inFlight != null) return Task.CompletedTask;   // Lovense drops a command while one is in flight
                var level = levels.Max(o => o.Intensity);
                _peak = Math.Max(_peak, level);
                if (HoldLevels && level > 0)
                {
                    // On the wire: it reaches the toy only when Release says so, whatever its token does.
                    (_inFlight, _held) = (new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously), level);
                    return _inFlight.Task;
                }
                _last = level;
            }
            return Task.CompletedTask;
        }

        public Task StopAllAsync()
        {
            Interlocked.Increment(ref _stops);   // row C54
            StopSeen.Set();
            // Row C40, only in the holding mode: the exit's stop is dropped behind a level in flight, and the app ends
            // with it, so nothing sent after it reaches the toy.
            if (HoldLevels) lock (_gate) { if (_inFlight == null) _last = 0; _gone = true; }
            return Task.CompletedTask;
        }

        /// <summary>Row C54: how many all-stops reached the provider, and a gate set by the first.</summary>
        public int Stops => Volatile.Read(ref _stops);
        private int _stops;
        public readonly ManualResetEventSlim StopSeen = new(false);

        /// <summary>Row C40: a level above zero stays in flight until <see cref="Release"/> (a slow Lovense POST).</summary>
        public volatile bool HoldLevels;
        private TaskCompletionSource? _inFlight;
        private double _held;
        private bool _gone;
        public bool LevelInFlight { get { lock (_gate) return _inFlight != null; } }

        /// <summary>The level in flight lands on the toy.</summary>
        public void Release()
        {
            TaskCompletionSource? landed;
            lock (_gate) { landed = _inFlight; _inFlight = null; if (landed != null) _last = _held; }
            landed?.TrySetResult();
        }
        public Task<bool> PingAsync() { PingCalled = true; return PingHook?.Invoke() ?? Task.FromResult(_connected); }

        /// <summary>Row B91: a ping that answers when the test says (a slow network).</summary>
        public Func<Task<bool>>? PingHook { get; set; }
        public volatile bool PingCalled;

        public async Task WaitForAsync(Func<bool> done, string what)
        {
            for (var i = 0; i < 50 && !done(); i++) await Task.Delay(50);
            Assert.True(done(), what);
        }

        public void Dispose() { }
    }
}
