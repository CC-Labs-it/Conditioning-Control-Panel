using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Haptics;
using ConditioningControlPanel.Services.Haptics.Core;
using Newtonsoft.Json;
using Xunit;

namespace CCP.Core.Tests;

/// <summary>
/// Preview bug 42 (SOD, 12 Dec): an Edge on Intiface ran seconds behind a Domi on the same
/// HypnoTube video. The per-toy Timing setting lets one toy's audio sync go out EARLIER (or later)
/// than the others by reading the haptic track further ahead for that toy alone, and it must never
/// hold back a stop.
/// </summary>
public sealed class ToyTimingTests
{
    private const string Domi = "rec:Domi";
    private const string Edge = "rec:Edge";

    [Fact]
    public async Task TheTimingKeepsTenthsOfASecondAndOutlivesAReconnect()
    {
        var (settings, haptics, provider) = await ConnectAsync();
        using (haptics)
        {
            var manager = haptics.DeviceManager;
            Assert.Equal(0, manager.Find(Edge)!.LeadMs);

            manager.SetLeadMs(Edge, 5430);
            Assert.Equal(5400, manager.Find(Edge)!.LeadMs);
            Assert.Equal(0, manager.Find(Domi)!.LeadMs);

            manager.SetLeadMs(Domi, -99_999);
            Assert.Equal(HapticDeviceConfig.MinLeadMs, manager.Find(Domi)!.LeadMs);
            manager.SetLeadMs(Domi, 99_999);
            Assert.Equal(HapticDeviceConfig.MaxLeadMs, manager.Find(Domi)!.LeadMs);

            // The toy drops off the air and comes back: the setting rides on its identity.
            await haptics.DeviceManager.DisconnectAsync();
            Assert.Null(manager.Find(Edge));
            await haptics.DeviceManager.ConnectAsync();
            Assert.Equal(5400, manager.Find(Edge)!.LeadMs);

            // And it is part of what the settings file keeps.
            var json = JsonConvert.SerializeObject(settings);
            var back = JsonConvert.DeserializeObject<HapticSettings>(json)!;
            Assert.Equal(5400, back.V2.Device(Edge).LeadMs);
            Assert.Contains("\"lead_ms\"", json);
        }
        GC.KeepAlive(provider);
    }

    [Theory]
    // The Edge is set 3 s early: at a look-ahead of 3 s it already reads the loud part at 6 s.
    [InlineData(false, 3000, 3.0, true, false)]
    [InlineData(true, 3000, 3.0, true, false)]
    // Later works the same way round: a toy set 2 s late reads 4 s while the other reads 6 s.
    [InlineData(false, -2000, 6.0, false, true)]
    [InlineData(true, -2000, 6.0, false, true)]
    public async Task AToyWithItsOwnTimingReadsTheTrackAtItsOwnTime(
        bool bands, int edgeLeadMs, double lookAheadSeconds, bool edgeLoud, bool domiLoud)
    {
        var (settings, haptics, provider) = await ConnectAsync();
        using (haptics)
        {
            settings.AudioSync.BandSplit = bands;
            haptics.DeviceManager.SetLeadMs(Edge, edgeLeadMs);
            using var sync = new BrowserAudioSyncService(haptics, settings.AudioSync, (_, _, _, _) => Array.Empty<float>());

            var track = QuietThenLoud();
            sync.SendAt(track, track, track, TimeSpan.FromSeconds(lookAheadSeconds));

            Assert.Equal(edgeLoud, haptics.Mixer.GetLayerFor(HapticLayer.AudioSync, Edge) > 0.5);
            Assert.Equal(domiLoud, haptics.Mixer.GetLayerFor(HapticLayer.AudioSync, Domi) > 0.5);

            // What leaves for the wire follows the same split: only the loud toy is sent a level.
            var loud = edgeLoud ? "Edge" : "Domi";
            var quiet = edgeLoud ? "Domi" : "Edge";
            await provider.WaitForAsync(() => provider.Peak(loud) > 0.5, "the early toy never got its level");
            await Task.Delay(300);
            Assert.Equal(0, provider.Peak(quiet));
        }
    }

    // ccp-bugs #2052: a silent moment was lifted to the minimum, so the toy never rested.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SilenceAndNoLivePowerRestTheToyWhateverTheMinimum(bool ownTiming)
    {
        var (settings, haptics, _) = await ConnectAsync();
        using (haptics)
        {
            settings.AudioSync.MinIntensity = 0.3;
            if (ownTiming) haptics.DeviceManager.SetLeadMs(Edge, 1000);
            using var sync = new BrowserAudioSyncService(haptics, settings.AudioSync, (_, _, _, _) => Array.Empty<float>());
            var (track, loud) = (QuietThenLoud(), Loud());

            sync.SendAt(track, track, track, TimeSpan.FromSeconds(1));
            Assert.Equal(0, haptics.Mixer.GetLayerFor(HapticLayer.AudioSync, Domi));
            Assert.Equal(0, haptics.Mixer.GetLayerFor(HapticLayer.AudioSync, Edge));

            sync.SendAt(loud, loud, loud, TimeSpan.FromSeconds(6));
            Assert.True(haptics.Mixer.GetLayerFor(HapticLayer.AudioSync, Domi) >= 0.3);

            settings.AudioSync.LiveIntensity = 0;
            sync.SendAt(loud, loud, loud, TimeSpan.FromSeconds(6));
            Assert.Equal(0, haptics.Mixer.GetLayerFor(HapticLayer.AudioSync, Domi));
            Assert.Equal(0, haptics.Mixer.GetLayerFor(HapticLayer.AudioSync, Edge));

            // A faint level is still a level: the minimum applies to it.
            await haptics.SetSyncIntensityAsync(0.02);
            Assert.Equal(0.3, haptics.Mixer.GetLayerFor(HapticLayer.AudioSync, Domi), 3);
        }
    }

    // ccp-bugs #1971: a stroking toy with its own Timing had its beats cut off at the shared window.
    [Theory]
    [InlineData(-1000)]
    [InlineData(0)]
    [InlineData(1000)]
    public async Task AToysOwnTimingKeepsItsBeats(int leadMs)
    {
        var (settings, haptics, provider) = await ConnectAsync();
        using (haptics)
        {
            provider.Stroker = true;
            haptics.DeviceManager.SetLeadMs("rec:Stroker", leadMs);
            using var sync = new BrowserAudioSyncService(haptics, settings.AudioSync, (_, _, _, _) => Array.Empty<float>());
            var track = Loud();
            track.SetBeats(0, Enumerable.Range(1, 119).Select(i => i * 0.5f).ToArray());
            sync.SendBeats(track, TimeSpan.FromSeconds(10));
            var coming = haptics.Mixer.StrokeBeatsFor(leadMs, Environment.TickCount64);
            Assert.InRange(coming.Count, 6, 10);   // at least three seconds of beats, the first within half a second
            Assert.InRange(coming[0], 0, 500);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AStopReachesEveryToyAtOnceWhateverItsTiming(bool panic)
    {
        var (settings, haptics, provider) = await ConnectAsync();
        using (haptics)
        {
            haptics.DeviceManager.SetLeadMs(Edge, HapticDeviceConfig.MaxLeadMs);
            haptics.DeviceManager.SetLeadMs(Domi, HapticDeviceConfig.MinLeadMs);
            using var sync = new BrowserAudioSyncService(haptics, settings.AudioSync, (_, _, _, _) => Array.Empty<float>());

            var track = Loud();
            sync.SendAt(track, track, track, TimeSpan.FromSeconds(20));
            await provider.WaitForAsync(() => provider.Last("Edge") > 0.5 && provider.Last("Domi") > 0.5,
                "both toys should be running before the stop");

            var clock = Stopwatch.StartNew();
            if (panic) haptics.Mixer.PanicStop();
            else await haptics.StopAsync();

            // Nothing waits out the 10 s or the -2 s timing: the next tick zeroes both toys.
            await provider.WaitForAsync(() => provider.Last("Edge") == 0 && provider.Last("Domi") == 0,
                "a toy kept running after the stop");
            Assert.True(clock.ElapsedMilliseconds < 1000, $"the stop took {clock.ElapsedMilliseconds} ms");
            if (panic) Assert.True(provider.StopAlls > 0);
            Assert.Equal(0, haptics.Mixer.GetLayerFor(HapticLayer.AudioSync, Edge));
            Assert.Equal(0, haptics.Mixer.GetLayerFor(HapticLayer.AudioSync, Domi));
        }
    }

    // ccp-bugs #1900: a page that stops reporting with no pause or end message (a hidden page stops its animation
    // frames) left the toy running at its last audio-sync level. The level now holds only for a while without a
    // fresh update, on every one of the four audio-sync paths.
    [Theory]
    [InlineData("level")]
    [InlineData("bands")]
    [InlineData("level by toy")]
    [InlineData("bands by toy")]
    public async Task AnAudioSyncLevelFallsToZeroWhenTheUpdatesStop(string path)
    {
        var (_, haptics, provider) = await ConnectAsync();
        using (haptics)
        {
            haptics.AudioSyncHoldMs = 400;
            await SendLoud(haptics, path);
            await provider.WaitForAsync(() => provider.Last("Edge") > 0.5 && provider.Last("Domi") > 0.5,
                "both toys should be running while the page reports");

            // No further update: within the hold and a tick or two, both toys are sent a zero.
            await provider.WaitForAsync(() => provider.Last("Edge") == 0 && provider.Last("Domi") == 0,
                "a toy kept running after the page stopped reporting");
            Assert.Equal(0, haptics.Mixer.GetLayerFor(HapticLayer.AudioSync, Edge));
            Assert.Equal(0, haptics.Mixer.GetLayerFor(HapticLayer.AudioSync, Domi));
        }
    }

    [Theory]
    [InlineData("level")]
    [InlineData("bands by toy")]
    public async Task ALongHoldAtOneLevelKeepsRunningWhileThePageReports(string path)
    {
        var (_, haptics, provider) = await ConnectAsync();
        using (haptics)
        {
            // Row C27: a hold of 1000 ms against a resend every 100 ms, so one stall of a few hundred ms on a loaded
            // machine is no drop; a resent level that is not taken still drops the toy within the loop.
            haptics.AudioSyncHoldMs = 1000;
            await SendLoud(haptics, path);
            await provider.WaitForAsync(() => provider.Last("Edge") > 0.5 && provider.Last("Domi") > 0.5,
                "both toys should be running while the page reports");
            // The same level, resent at a slow but normal pace, for three times the hold.
            var clock = Stopwatch.StartNew();
            while (clock.ElapsedMilliseconds < 3000)
            {
                await Task.Delay(100);
                await SendLoud(haptics, path);
                Assert.True(provider.Last("Edge") > 0.5 && provider.Last("Domi") > 0.5, $"a toy dropped at {clock.ElapsedMilliseconds} ms");
            }
        }
        Assert.InRange(HapticService.DefaultAudioSyncHoldMs, 1500, 5000);   // far above the page's 33 ms reports
    }

    private static Task SendLoud(HapticService haptics, string path)
    {
        haptics.DeviceManager.SetLeadMs(Edge, path.EndsWith("by toy", StringComparison.Ordinal) ? 1000 : 0);
        return path switch
        {
            "level" => haptics.SetSyncIntensityAsync(1.0),
            "bands" => haptics.SetSyncIntensityAsync(1.0, 1.0),
            "level by toy" => haptics.SetSyncIntensityByToyAsync(1.0, new Dictionary<string, double> { [Edge] = 1.0 }),
            _ => haptics.SetSyncIntensityByToyAsync(1.0, 1.0, new Dictionary<string, (double, double)> { [Edge] = (1.0, 1.0) }),
        };
    }

    // ------------------------------------------------------------------ fixtures

    /// <summary>Ten samples a second, silent for the first 5 s and full from there to a minute.</summary>
    private static HapticTrack QuietThenLoud()
    {
        var track = new HapticTrack(10, 60);
        track.SetChunk(0, Enumerable.Range(0, 600).Select(i => i < 50 ? 0f : 1f).ToArray());
        return track;
    }

    private static HapticTrack Loud()
    {
        var track = new HapticTrack(10, 60);
        track.SetChunk(0, Enumerable.Repeat(1f, 600).ToArray());
        return track;
    }

    private static async Task<(HapticSettings, HapticService, RecordingProvider)> ConnectAsync()
    {
        var settings = new HapticSettings { Enabled = true };
        settings.EnsureV2Migrated();
        foreach (var key in new[] { "lovense", "buttplug", "mock" }) settings.V2.Provider(key).Enabled = false;
        settings.V2.Provider("rec").Enabled = true;
        settings.V2.SoftRampMs = 1;
        settings.AudioSync.Enabled = true;
        settings.V2.Rule(HapticLayer.AudioSync).Enabled = true;   // seeded off by the migration above
        settings.AudioSync.MinIntensity = 0;
        settings.V2.MasterCap = 1.0;
        settings.GlobalIntensity = 1.0;
        var haptics = new HapticService(settings);
        var provider = new RecordingProvider();
        haptics.DeviceManager.Register(provider);
        Assert.True(await haptics.DeviceManager.ConnectAsync());
        return (settings, haptics, provider);
    }

    private sealed class RecordingProvider : IHapticProviderV2
    {
        private readonly object _gate = new();
        private readonly Dictionary<string, double> _last = new();
        private readonly Dictionary<string, double> _peak = new();
        private bool _connected;

        public string Key => "rec";
        public string DisplayName => "Recorder";
        public bool IsConnected => _connected;
        public int StopAlls;
        public bool Stroker;

        public IReadOnlyList<HapticDevice> Devices => !_connected ? Array.Empty<HapticDevice>() : new[]
        {
            Toy("Domi", new HapticActuator { Type = ActuatorType.Vibrate, Index = 0, Steps = 20 }),
            Toy("Edge", new HapticActuator { Type = ActuatorType.Vibrate, Index = 0, Steps = 20 },
                        new HapticActuator { Type = ActuatorType.Vibrate, Index = 1, Steps = 20 }),
        }.Concat(Stroker ? new[] { Toy("Stroker", new HapticActuator { Type = ActuatorType.Position, Steps = 100, TimedMoves = true }) }
            : Array.Empty<HapticDevice>()).ToArray();

        private HapticDevice Toy(string id, params HapticActuator[] actuators) => new()
        {
            Id = id, ProviderKey = Key, Name = id, IsConnected = true, Actuators = actuators.ToList()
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
            var level = outputs.Count == 0 ? 0 : outputs.Max(o => o.Intensity);
            lock (_gate)
            {
                _last[deviceId] = level;
                _peak[deviceId] = Math.Max(level, _peak.GetValueOrDefault(deviceId));
            }
            return Task.CompletedTask;
        }

        public Task StopAllAsync()
        {
            // Counted only: the zero each toy is SENT afterwards is what the stop test waits for.
            Interlocked.Increment(ref StopAlls);
            return Task.CompletedTask;
        }

        public Task<bool> PingAsync() => Task.FromResult(_connected);
        public void Dispose() { }

        public double Last(string id) { lock (_gate) return _last.GetValueOrDefault(id, -1); }
        public double Peak(string id) { lock (_gate) return _peak.GetValueOrDefault(id); }

        public async Task WaitForAsync(Func<bool> condition, string message)
        {
            var clock = Stopwatch.StartNew();
            while (!condition())
            {
                if (clock.ElapsedMilliseconds > 5000) Assert.Fail(message);
                await Task.Delay(20);
            }
        }
    }
}
