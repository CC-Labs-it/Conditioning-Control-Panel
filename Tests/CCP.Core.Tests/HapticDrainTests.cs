using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Haptics.Core;
using Xunit;

namespace CCP.Core.Tests;

/// <summary>
/// Review Y2 (row B26): closing the app spent its one exit stop first, then the mixer loop and the timers kept
/// running through teardown, and a looping remote pattern, a keyword pulse or audio sync could set a level again.
/// After the exit stop every drive call is a no-op and only zeros go out. A recording stand-in provider, no toy.
/// </summary>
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

    private static async Task<(HapticService, RecordingProvider)> ConnectAsync()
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
        var provider = new RecordingProvider();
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
                Id = "Toy", ProviderKey = Key, Name = "Toy", IsConnected = true, Actuators = new List<HapticActuator>
                {
                    new() { Type = ActuatorType.Vibrate, Index = 0, Steps = 20 },
                    new() { Type = ActuatorType.Vibrate, Index = 1, Steps = 20 },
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
                if (outputs.Any(o => o.Type == ActuatorType.Position)) _positions++;
                var levels = outputs.Where(o => o.Type != ActuatorType.Position).ToList();
                if (levels.Count == 0) return Task.CompletedTask;
                _last = levels.Max(o => o.Intensity);
                _peak = Math.Max(_peak, _last);
            }
            return Task.CompletedTask;
        }

        public Task StopAllAsync() => Task.CompletedTask;
        public Task<bool> PingAsync() => Task.FromResult(_connected);

        public async Task WaitForAsync(Func<bool> done, string what)
        {
            for (var i = 0; i < 50 && !done(); i++) await Task.Delay(50);
            Assert.True(done(), what);
        }

        public void Dispose() { }
    }
}
