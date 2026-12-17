using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Haptics;
using ConditioningControlPanel.Services.Haptics.Core;
using Xunit;

namespace CCP.Core.Tests;

/// <summary>
/// Row B90 (review LO4): a funscript tick in flight when the video stops read the script, let go of the lock, and set
/// the vibration layer after the stop had zeroed it; nothing cleared it again. Each tick's set now clears itself after
/// a second, renewed by the next tick. A recording stand-in provider, no toy, no video.
/// </summary>
public sealed class FunScriptAutoZeroTests
{
    // Constant full speed: 0 and 100 every 100 ms is 1,000 units a second.
    private static string Script()
    {
        var actions = Enumerable.Range(0, 200).Select(i => $"{{\"at\":{i * 100},\"pos\":{(i % 2 == 0 ? 0 : 100)}}}");
        return "{\"actions\":[" + string.Join(",", actions) + "]}";
    }

    [Fact]
    public async Task A_set_from_a_tick_that_lands_after_the_stop_falls_to_zero()
    {
        var (haptics, fun, dir) = await StartAsync();
        try
        {
            using (haptics)
            {
                var flags = BindingFlags.NonPublic | BindingFlags.Instance;
                var scriptField = typeof(FunScriptService).GetField("_script", flags)!;
                var script = scriptField.GetValue(fun);
                Assert.NotNull(script);

                fun.OnVideoStopped();   // the stop zeroes the layer and drops the script
                Assert.Equal(0, haptics.Mixer.GetLayer(HapticLayer.Pattern));

                // The tick that read the script before the stop runs its set now.
                scriptField.SetValue(fun, script);
                typeof(FunScriptService).GetField("_lastReportMs", flags)!.SetValue(fun, 2000L);
                typeof(FunScriptService).GetField("_lastReportAt", flags)!.SetValue(fun, Environment.TickCount64);
                typeof(FunScriptService).GetMethod("RenderTick", flags)!.Invoke(fun, null);
                scriptField.SetValue(fun, null);
                Assert.True(haptics.Mixer.GetLayer(HapticLayer.Pattern) > 0, "the late set never landed");

                for (var i = 0; i < 40 && haptics.Mixer.GetLayer(HapticLayer.Pattern) > 0; i++) await Task.Delay(50);
                Assert.Equal(0, haptics.Mixer.GetLayer(HapticLayer.Pattern));
            }
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }

    // A clip that plays on (ticks every 50 ms, playhead reports every 50 ms) never dips to zero through the auto-zero.
    [Fact]
    public async Task A_playing_clip_never_dips_to_zero_between_ticks()
    {
        var (haptics, fun, dir) = await StartAsync();
        try
        {
            using (haptics)
            {
                var playhead = 2000L;
                var dips = 0;
                var watch = System.Diagnostics.Stopwatch.StartNew();
                var next = 0L;
                while (watch.ElapsedMilliseconds < 2500)
                {
                    if (watch.ElapsedMilliseconds >= next) { fun.OnPlaybackTimeMs(playhead + watch.ElapsedMilliseconds); next += 50; }
                    if (haptics.Mixer.GetLayer(HapticLayer.Pattern) <= 0) dips++;
                    await Task.Delay(10);
                }
                Assert.Equal(0, dips);
                fun.OnVideoStopped();
            }
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }

    /// <summary>A script loaded and driving the layer at full speed.</summary>
    private static async Task<(HapticService, FunScriptService, string)> StartAsync()
    {
        var dir = Directory.CreateTempSubdirectory("ccp-funscript-b90-").FullName;
        var video = Path.Combine(dir, "clip.mp4");
        File.WriteAllText(Path.ChangeExtension(video, ".funscript"), Script());
        var settings = new HapticSettings { Enabled = true, FunScriptEnabled = true, FunScriptToVibeConversion = true };
        settings.EnsureV2Migrated();
        foreach (var key in new[] { "lovense", "buttplug", "mock" }) settings.V2.Provider(key).Enabled = false;
        settings.V2.Provider("rec").Enabled = true;
        settings.V2.Rule(HapticLayer.Pattern).Enabled = true;
        var haptics = new HapticService(settings);
        haptics.DeviceManager.Register(new Recorder());
        Assert.True(await haptics.DeviceManager.ConnectAsync());
        var fun = haptics.FunScript;
        fun.OnVideoStarted(video);
        for (var i = 0; i < 100 && haptics.Mixer.GetLayer(HapticLayer.Pattern) <= 0; i++)
        {
            fun.OnPlaybackTimeMs(2000);
            await Task.Delay(20);
        }
        Assert.True(haptics.Mixer.GetLayer(HapticLayer.Pattern) > 0, "the script never drove the layer");
        return (haptics, fun, dir);
    }

    private sealed class Recorder : IHapticProviderV2
    {
        private bool _connected;
        public string Key => "rec";
        public string DisplayName => "Recorder";
        public bool IsConnected => _connected;
        public IReadOnlyList<HapticDevice> Devices => !_connected ? Array.Empty<HapticDevice>() : new[]
        {
            new HapticDevice
            {
                Id = "Toy", ProviderKey = Key, Name = "Toy", IsConnected = true,
                Actuators = new List<HapticActuator> { new() { Type = ActuatorType.Vibrate, Index = 0, Steps = 20 } }
            }
        };
#pragma warning disable CS0067
        public event EventHandler? DevicesChanged;
        public event EventHandler<HapticToyEvent>? ToyEvent;
        public event EventHandler<string>? Error;
#pragma warning restore CS0067
        public Task<bool> ConnectAsync(CancellationToken ct) { _connected = true; return Task.FromResult(true); }
        public Task DisconnectAsync() { _connected = false; return Task.CompletedTask; }
        public Task SetOutputsAsync(string deviceId, IReadOnlyList<ActuatorOutput> outputs, CancellationToken ct) => Task.CompletedTask;
        public Task StopAllAsync() => Task.CompletedTask;
        public Task<bool> PingAsync() => Task.FromResult(_connected);
        public void Dispose() { }
    }
}
