using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Models;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>
/// Overlapping multi-source audio ducking across both Linux (LibVlcAudio, stubbed pactl) and
/// Windows (WindowsDucker, stubbed WASAPI): max-strength escalation and step-back without volume
/// compounding, LayeredAudio updates, double-release safety, MasterVolume == 0 isolation,
/// panic ForceUnduck stale-lease immunity, rescan at current max strength, and per-lease watchdog pruning.
/// </summary>
[Collection(RunsAloneCollection.Name)]
public sealed class MultiAudioDuckingTests : IDisposable
{
    private const int OwnPid = 9999;
    private readonly string _dir = Directory.CreateTempSubdirectory("ccp-multiduck").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { }
    }

    private static string PulseStreams(params (int Index, int Volume, int Pid, string Name)[] streams) =>
        JsonSerializer.Serialize(streams.Select(s => new
        {
            index = s.Index,
            volume = new { left = new { value = s.Volume }, right = new { value = s.Volume } },
            properties = new Dictionary<string, string>
            {
                ["application.process.id"] = s.Pid.ToString(),
                ["application.process.binary"] = s.Name,
            },
        }));

    private sealed class FakeLayerPlayer : LayeredAudio.ILayerPlayer
    {
        public readonly List<int> Published = new();
        public int Volume { set { } }
        public void Publish(int volume) => Published.Add(volume);
        public void Dispose() { }
    }

    private (LayeredAudio Layers, FakeLayerPlayer Player, string TrackFile, List<AudioLayerTrack>? OldLayers, bool OldEnabled, int OldLayerMaster, int OldMaster, LayeredAudio? OldInstance) SetupLayeredAudio()
    {
        var trackFile = Path.Combine(_dir, "layer.wav");
        File.WriteAllBytes(trackFile, new byte[] { 0 });
        var s = CoreSettings.Current;
        var saved = (s.AudioLayers, s.AudioLayersEnabled, s.AudioLayersMasterVolume, s.MasterVolume, LayeredAudio.Instance);
        s.MasterVolume = 100;
        s.AudioLayersMasterVolume = 100;
        s.AudioLayersEnabled = true;
        s.AudioLayers = new List<AudioLayerTrack> { new() { Path = trackFile, Volume = 100, Enabled = true } };
        FakeLayerPlayer? created = null;
        var layers = new LayeredAudio((_, initial) =>
        {
            created = new FakeLayerPlayer();
            created.Published.Add(initial);
            return created;
        });
        layers.Start();
        LayeredAudio.Instance = layers;
        return (layers, created!, trackFile, saved.AudioLayers, saved.AudioLayersEnabled, saved.AudioLayersMasterVolume, saved.MasterVolume, saved.Instance);
    }

    [Fact]
    public void Linux_OverlappingDucksEscalateStepBackAndRestoreWithoutCompounding()
    {
        var layered = SetupLayeredAudio();
        var journal = Path.Combine(_dir, DuckRecovery.PulseFileName);
        var currentVol = 65536;
        var sets = new List<string>();
        var audio = new LibVlcAudio(args =>
        {
            if (args.StartsWith("-f json")) return PulseStreams((7, currentVol, 123, "spotify"));
            sets.Add(args);
            var parts = args.Split(' ');
            if (parts.Length >= 3 && int.TryParse(parts[2], out var v)) currentVol = v;
            return "";
        }, journal);
        try
        {
            // 1. Gentle 30% duck: 65536 * 0.70 = 45875.
            var gentle = audio.AcquireDuck(30);
            audio.Drain();
            Assert.Equal(30, audio.EffectiveDuckStrength);
            Assert.Equal(45875, currentVol);
            Assert.Equal(new[] { "65536", "65536" }, DuckRecovery.LoadPulse(journal)[7].Volumes);
            Assert.Equal(LibVlcAudio.VlcVolume(0.70f), layered.Player.Published.Last());

            // 2. Overlapping 80% Mandatory Video: computed from original 65536 (13107), NOT 45875 * 0.20 (9175).
            var video = audio.AcquireDuck(80);
            audio.Drain();
            Assert.Equal(80, audio.EffectiveDuckStrength);
            Assert.Equal(13107, currentVol);
            Assert.Equal(new[] { "65536", "65536" }, DuckRecovery.LoadPulse(journal)[7].Volumes);
            Assert.Equal(LibVlcAudio.VlcVolume(0.20f), layered.Player.Published.Last());

            // 3. Releasing 80% video steps back cleanly to 30% (45875), not stuck at 80%.
            video.Dispose();
            audio.Drain();
            Assert.True(audio.IsDucked);
            Assert.Equal(30, audio.EffectiveDuckStrength);
            Assert.Equal(45875, currentVol);
            Assert.Equal(new[] { "65536", "65536" }, DuckRecovery.LoadPulse(journal)[7].Volumes);
            Assert.Equal(LibVlcAudio.VlcVolume(0.70f), layered.Player.Published.Last());

            // 4. Double-disposing video lease is a no-op and never releases gentle.
            video.Dispose();
            audio.Drain();
            Assert.True(audio.IsDucked);
            Assert.Equal(30, audio.EffectiveDuckStrength);
            Assert.Equal(45875, currentVol);

            // 5. Releasing gentle restores original 65536 and clears journal + LayeredAudio duck.
            gentle.Dispose();
            audio.Drain();
            Assert.False(audio.IsDucked);
            Assert.Equal(0, audio.EffectiveDuckStrength);
            Assert.Equal(65536, currentVol);
            Assert.False(File.Exists(journal));
            Assert.Equal(100, layered.Player.Published.Last());

            Assert.Equal(new[]
            {
                "set-sink-input-volume 7 45875 45875",
                "set-sink-input-volume 7 13107 13107",
                "set-sink-input-volume 7 45875 45875",
                "set-sink-input-volume 7 65536 65536",
            }, sets);
        }
        finally
        {
            audio.Shutdown();
            layered.Layers.Dispose();
            LayeredAudio.Instance = layered.OldInstance;
            var s = CoreSettings.Current;
            (s.AudioLayers, s.AudioLayersEnabled, s.AudioLayersMasterVolume, s.MasterVolume) =
                (layered.OldLayers, layered.OldEnabled, layered.OldLayerMaster, layered.OldMaster);
        }
    }

    [Fact]
    public void Windows_OverlappingDucksEscalateStepBackAndRestoreWithoutCompounding()
    {
        var layered = SetupLayeredAudio();
        var vol = new Dictionary<int, float> { [10] = 0.8f };
        var names = new Dictionary<int, string> { [10] = "Spotify" };
        var journalFile = Path.Combine(_dir, DuckRecovery.WpfFileName);
        var ducker = new WindowsDucker(
            body => body(vol.Keys.Select(pid => new DuckSession(pid, () => vol[pid], v => vol[pid] = v)).ToList()),
            pid => names.TryGetValue(pid, out var n) ? n : "",
            _dir,
            () => true,
            OwnPid);
        try
        {
            // 1. Gentle 30% duck: 0.8 * 0.7 = 0.56.
            var gentle = ducker.AcquireDuck(30);
            ducker.Drain();
            Assert.Equal(30, ducker.EffectiveStrength);
            Assert.Equal(0.56f, vol[10], 3);
            Assert.Equal(0.8f, JsonSerializer.Deserialize<Dictionary<int, float>>(File.ReadAllText(journalFile))![10], 3);
            Assert.Equal(LibVlcAudio.VlcVolume(0.70f), layered.Player.Published.Last());

            // 2. Overlapping 80% duck: 0.8 * 0.2 = 0.16 (NOT 0.56 * 0.2 = 0.112).
            var video = ducker.AcquireDuck(80);
            ducker.Drain();
            Assert.Equal(80, ducker.EffectiveStrength);
            Assert.Equal(0.16f, vol[10], 3);
            Assert.Equal(0.8f, JsonSerializer.Deserialize<Dictionary<int, float>>(File.ReadAllText(journalFile))![10], 3);
            Assert.Equal(LibVlcAudio.VlcVolume(0.20f), layered.Player.Published.Last());

            // 3. Release 80% -> steps back to 30% (0.56).
            video.Dispose();
            ducker.Drain();
            Assert.True(ducker.IsDucked);
            Assert.Equal(30, ducker.EffectiveStrength);
            Assert.Equal(0.56f, vol[10], 3);
            Assert.Equal(0.8f, JsonSerializer.Deserialize<Dictionary<int, float>>(File.ReadAllText(journalFile))![10], 3);
            Assert.Equal(LibVlcAudio.VlcVolume(0.70f), layered.Player.Published.Last());

            // 4. Double-dispose is a no-op.
            video.Dispose();
            ducker.Drain();
            Assert.True(ducker.IsDucked);
            Assert.Equal(0.56f, vol[10], 3);

            // 5. Release 30% -> restores 0.8 and clears journal + LayeredAudio.
            gentle.Dispose();
            ducker.Drain();
            Assert.False(ducker.IsDucked);
            Assert.Equal(0, ducker.EffectiveStrength);
            Assert.Equal(0.8f, vol[10], 3);
            Assert.False(File.Exists(journalFile));
            Assert.Equal(100, layered.Player.Published.Last());
        }
        finally
        {
            ducker.Shutdown();
            layered.Layers.Dispose();
            LayeredAudio.Instance = layered.OldInstance;
            var s = CoreSettings.Current;
            (s.AudioLayers, s.AudioLayersEnabled, s.AudioLayersMasterVolume, s.MasterVolume) =
                (layered.OldLayers, layered.OldEnabled, layered.OldLayerMaster, layered.OldMaster);
        }
    }

    [Fact]
    public void LinuxAndWindows_MasterVolumeZeroLeaseCannotUnduckActiveDucker()
    {
        var oldMaster = CoreSettings.Current.MasterVolume;
        var pulseVol = 65536;
        var audio = new LibVlcAudio(args =>
        {
            if (args.StartsWith("-f json")) return PulseStreams((7, pulseVol, 123, "spotify"));
            var parts = args.Split(' ');
            if (parts.Length >= 3 && int.TryParse(parts[2], out var v)) pulseVol = v;
            return "";
        });
        var winVol = new Dictionary<int, float> { [10] = 1.0f };
        var ducker = new WindowsDucker(
            body => body(winVol.Keys.Select(pid => new DuckSession(pid, () => winVol[pid], v => winVol[pid] = v)).ToList()),
            _ => "Spotify",
            null,
            () => true,
            OwnPid);
        try
        {
            CoreSettings.Current.MasterVolume = 100;
            var activeLinux = audio.AcquireDuck(80);
            var activeWin = ducker.AcquireDuck(80);
            audio.Drain();
            ducker.Drain();
            Assert.Equal(13107, pulseVol);
            Assert.Equal(0.2f, winVol[10], 3);

            // User mutes master volume; another subsystem acquires and later disposes a no-op lease.
            CoreSettings.Current.MasterVolume = 0;
            var mutedLinux = audio.AcquireDuck(50);
            var mutedWin = ducker.AcquireDuck(50);
            mutedLinux.Dispose();
            mutedWin.Dispose();
            audio.Drain();
            ducker.Drain();

            // Active leases must remain untouched.
            Assert.True(audio.IsDucked);
            Assert.Equal(80, audio.EffectiveDuckStrength);
            Assert.Equal(13107, pulseVol);
            Assert.True(ducker.IsDucked);
            Assert.Equal(80, ducker.EffectiveStrength);
            Assert.Equal(0.2f, winVol[10], 3);

            activeLinux.Dispose();
            activeWin.Dispose();
            audio.Drain();
            ducker.Drain();
            Assert.False(audio.IsDucked);
            Assert.Equal(65536, pulseVol);
            Assert.False(ducker.IsDucked);
            Assert.Equal(1.0f, winVol[10], 3);
        }
        finally
        {
            audio.Shutdown();
            ducker.Shutdown();
            CoreSettings.Current.MasterVolume = oldMaster;
        }
    }

    [Fact]
    public void LinuxAndWindows_ForceUnduckMakesStaleLeasesNoopsForPostPanicDucks()
    {
        var oldMaster = CoreSettings.Current.MasterVolume;
        var pulseVol = 65536;
        var audio = new LibVlcAudio(args =>
        {
            if (args.StartsWith("-f json")) return PulseStreams((7, pulseVol, 123, "spotify"));
            var parts = args.Split(' ');
            if (parts.Length >= 3 && int.TryParse(parts[2], out var v)) pulseVol = v;
            return "";
        });
        var winVol = new Dictionary<int, float> { [10] = 1.0f };
        var ducker = new WindowsDucker(
            body => body(winVol.Keys.Select(pid => new DuckSession(pid, () => winVol[pid], v => winVol[pid] = v)).ToList()),
            _ => "Spotify",
            null,
            () => true,
            OwnPid);
        try
        {
            CoreSettings.Current.MasterVolume = 100;
            var prePanicLinux = audio.AcquireDuck(80);
            var prePanicWin = ducker.AcquireDuck(80);
            audio.Drain();
            ducker.Drain();

            audio.ForceUnduck();
            ducker.ForceUnduck();
            audio.Drain();
            ducker.Drain();
            Assert.False(audio.IsDucked);
            Assert.Equal(65536, pulseVol);
            Assert.False(ducker.IsDucked);
            Assert.Equal(1.0f, winVol[10], 3);

            // New post-panic duck starts.
            var postPanicLinux = audio.AcquireDuck(60);
            var postPanicWin = ducker.AcquireDuck(60);
            audio.Drain();
            ducker.Drain();
            Assert.Equal(26214, pulseVol);
            Assert.Equal(0.4f, winVol[10], 3);

            // Pre-panic callbacks finally dispose: must be no-ops.
            prePanicLinux.Dispose();
            prePanicWin.Dispose();
            audio.Drain();
            ducker.Drain();
            Assert.True(audio.IsDucked);
            Assert.Equal(60, audio.EffectiveDuckStrength);
            Assert.Equal(26214, pulseVol);
            Assert.True(ducker.IsDucked);
            Assert.Equal(60, ducker.EffectiveStrength);
            Assert.Equal(0.4f, winVol[10], 3);

            postPanicLinux.Dispose();
            postPanicWin.Dispose();
            audio.Drain();
            ducker.Drain();
            Assert.False(audio.IsDucked);
            Assert.Equal(65536, pulseVol);
            Assert.False(ducker.IsDucked);
            Assert.Equal(1.0f, winVol[10], 3);
        }
        finally
        {
            audio.Shutdown();
            ducker.Shutdown();
            CoreSettings.Current.MasterVolume = oldMaster;
        }
    }

    [Fact]
    public void LinuxAndWindows_RescanNewStreamPicksUpCurrentMaxStrengthAndStepsBack()
    {
        var oldMaster = CoreSettings.Current.MasterVolume;
        var pulseVols = new Dictionary<int, int> { [7] = 65536 };
        var audio = new LibVlcAudio(args =>
        {
            if (args.StartsWith("-f json"))
                return PulseStreams(pulseVols.Select(kv => (kv.Key, kv.Value, kv.Key + 100, "app" + kv.Key)).ToArray());
            var parts = args.Split(' ');
            if (parts.Length >= 3 && int.TryParse(parts[1], out var idx) && int.TryParse(parts[2], out var v))
                pulseVols[idx] = v;
            return "";
        });
        var winVols = new Dictionary<int, float> { [10] = 1.0f };
        var ducker = new WindowsDucker(
            body => body(winVols.Keys.Select(pid => new DuckSession(pid, () => winVols[pid], v => winVols[pid] = v)).ToList()),
            pid => "App" + pid,
            null,
            () => true,
            OwnPid);
        try
        {
            CoreSettings.Current.MasterVolume = 100;
            var gentleLinux = audio.AcquireDuck(30);
            var gentleWin = ducker.AcquireDuck(30);
            audio.Drain();
            ducker.Drain();

            var strongLinux = audio.AcquireDuck(80);
            var strongWin = ducker.AcquireDuck(80);
            audio.Drain();
            ducker.Drain();

            // A new stream starts while 80% is the effective max.
            pulseVols[8] = 50000;
            winVols[11] = 0.5f;
            audio.RescanForTests();
            ducker.Rescan();
            audio.Drain();
            ducker.Drain();

            Assert.Equal(13107, pulseVols[7]);
            Assert.Equal((int)(50000 * (1.0 - 80 / 100.0)), pulseVols[8]); // 50000 * 0.20 (truncated int)
            Assert.Equal(0.2f, winVols[10], 3);
            Assert.Equal(0.1f, winVols[11], 3); // 0.5 * 0.20

            // Releasing the 80% lease steps BOTH original and rescanned streams back to 30%.
            strongLinux.Dispose();
            strongWin.Dispose();
            audio.Drain();
            ducker.Drain();

            Assert.Equal(45875, pulseVols[7]);
            Assert.Equal(35000, pulseVols[8]); // 50000 * 0.70
            Assert.Equal(0.7f, winVols[10], 3);
            Assert.Equal(0.35f, winVols[11], 3); // 0.5 * 0.70

            // Final release restores both to their true originals.
            gentleLinux.Dispose();
            gentleWin.Dispose();
            audio.Drain();
            ducker.Drain();

            Assert.Equal(65536, pulseVols[7]);
            Assert.Equal(50000, pulseVols[8]);
            Assert.Equal(1.0f, winVols[10], 3);
            Assert.Equal(0.5f, winVols[11], 3);
        }
        finally
        {
            audio.Shutdown();
            ducker.Shutdown();
            CoreSettings.Current.MasterVolume = oldMaster;
        }
    }

    [Fact]
    public void LinuxAndWindows_WatchdogPrunesLeakedLeaseWithoutKillingLiveConcurrentOwner()
    {
        var oldMaster = CoreSettings.Current.MasterVolume;
        var pulseVol = 65536;
        var audio = new LibVlcAudio(args =>
        {
            if (args.StartsWith("-f json")) return PulseStreams((7, pulseVol, 123, "spotify"));
            var parts = args.Split(' ');
            if (parts.Length >= 3 && int.TryParse(parts[2], out var v)) pulseVol = v;
            return "";
        }) { DuckOwnerAlive = () => false };
        var winVol = new Dictionary<int, float> { [10] = 1.0f };
        var ducker = new WindowsDucker(
            body => body(winVol.Keys.Select(pid => new DuckSession(pid, () => winVol[pid], v => winVol[pid] = v)).ToList()),
            _ => "Spotify",
            null,
            () => true,
            OwnPid) { DuckOwnerAlive = () => false };
        try
        {
            CoreSettings.Current.MasterVolume = 100;
            var videoAlive = true;
            var leakedAlive = false;

            _ = audio.AcquireDuck(50, isAlive: () => videoAlive);
            _ = audio.AcquireDuck(90, isAlive: () => leakedAlive);
            _ = ducker.AcquireDuck(50, isAlive: () => videoAlive);
            _ = ducker.AcquireDuck(90, isAlive: () => leakedAlive);
            audio.Drain();
            ducker.Drain();

            Assert.Equal(6553, pulseVol);
            Assert.Equal(0.1f, winVol[10], 3);

            // Watchdog prunes dead 90% lease and steps back to live 50% lease.
            audio.WatchdogTick();
            ducker.WatchdogTick();
            audio.Drain();
            ducker.Drain();

            Assert.True(audio.IsDucked);
            Assert.Equal(50, audio.EffectiveDuckStrength);
            Assert.Equal(32768, pulseVol);
            Assert.True(ducker.IsDucked);
            Assert.Equal(50, ducker.EffectiveStrength);
            Assert.Equal(0.5f, winVol[10], 3);

            // Once the live owner stops, watchdog force-restores to 100%.
            videoAlive = false;
            audio.WatchdogTick();
            ducker.WatchdogTick();
            audio.Drain();
            ducker.Drain();

            Assert.False(audio.IsDucked);
            Assert.Equal(65536, pulseVol);
            Assert.False(ducker.IsDucked);
            Assert.Equal(1.0f, winVol[10], 3);
        }
        finally
        {
            audio.Shutdown();
            ducker.Shutdown();
            CoreSettings.Current.MasterVolume = oldMaster;
        }
    }

    private sealed class FakeDuckWatcher(string journalPath, List<string> events) : LibVlcAudio.IDuckWatcher
    {
        public bool IsAlive { get; private set; } = true;
        public bool JournalExistedAtStop { get; private set; }

        public void StopCleanly()
        {
            if (!IsAlive) return;
            IsAlive = false;
            JournalExistedAtStop = File.Exists(journalPath);
            lock (events) events.Add("watcher:clean");
        }

        public void Dispose() => StopCleanly();
    }

    [Fact]
    public void Linux_RunDuckWatcher_CleanMarkerExitsSilentlyWithoutTouchingPactlOrJournal()
    {
        var journal = Path.Combine(_dir, DuckRecovery.PulseFileName);
        DuckRecovery.SavePulse(journal, new Dictionary<int, DuckRecovery.PulseStream>
        {
            [7] = new(123, "spotify", new[] { "65536", "65536" }),
        });
        int pactlCalls = 0;

        int exitCode = LibVlcAudio.RunDuckWatcher(new StringReader("clean\n"), journal, _ =>
        {
            pactlCalls++;
            return "";
        }, OwnPid);

        Assert.Equal(0, exitCode);
        Assert.Equal(0, pactlCalls);
        Assert.True(File.Exists(journal));
    }

    [Fact]
    public void Linux_RunDuckWatcher_AbruptEofRestoresVolumesAndDeletesJournal()
    {
        var journal = Path.Combine(_dir, DuckRecovery.PulseFileName);
        DuckRecovery.SavePulse(journal, new Dictionary<int, DuckRecovery.PulseStream>
        {
            [7] = new(123, "spotify", new[] { "65536", "65536" }),
            [9] = new(456, "vlc", new[] { "40000", "40000" }),
        });
        var currentVols = new Dictionary<int, int> { [7] = 13107, [9] = 8000 };
        var sets = new List<string>();

        int exitCode = LibVlcAudio.RunDuckWatcher(new StringReader(""), journal, args =>
        {
            if (args.StartsWith("-f json"))
                return PulseStreams((7, currentVols[7], 123, "spotify"), (9, currentVols[9], 456, "vlc"));
            sets.Add(args);
            var parts = args.Split(' ');
            if (parts.Length >= 3 && int.TryParse(parts[1], out var idx) && int.TryParse(parts[2], out var v))
                currentVols[idx] = v;
            return "";
        }, OwnPid);

        Assert.Equal(0, exitCode);
        Assert.Equal(65536, currentVols[7]);
        Assert.Equal(40000, currentVols[9]);
        Assert.False(File.Exists(journal));
        Assert.Equal(2, sets.Count);
    }

    [Fact]
    public void Linux_DuckWatcher_StartsOnAcquireAndStopsOnlyAfterRestoreClearsJournal()
    {
        var oldMaster = CoreSettings.Current.MasterVolume;
        CoreSettings.Current.MasterVolume = 100;
        var journal = Path.Combine(_dir, DuckRecovery.PulseFileName);
        var currentVol = 65536;
        var events = new List<string>();
        var watchers = new List<FakeDuckWatcher>();
        var audio = new LibVlcAudio(args =>
        {
            if (args.StartsWith("-f json")) return PulseStreams((7, currentVol, 123, "spotify"));
            lock (events) events.Add("pactl:" + args);
            var parts = args.Split(' ');
            if (parts.Length >= 3 && int.TryParse(parts[2], out var v)) currentVol = v;
            return "";
        }, journal)
        {
            WatcherFactory = (path, _) =>
            {
                lock (events) events.Add("watcher:start");
                var w = new FakeDuckWatcher(path, events);
                watchers.Add(w);
                return w;
            },
        };
        try
        {
            // 1. Acquire starts watcher; Dispose unducks and stops watcher ONLY after restore and journal delete.
            var lease1 = audio.AcquireDuck(80);
            audio.Drain();
            Assert.Single(watchers);
            Assert.True(watchers[0].IsAlive);

            lease1.Dispose();
            audio.Drain();
            Assert.False(watchers[0].IsAlive);
            Assert.False(watchers[0].JournalExistedAtStop);
            Assert.Equal(new[]
            {
                "watcher:start",
                "pactl:set-sink-input-volume 7 13107 13107",
                "pactl:set-sink-input-volume 7 65536 65536",
                "watcher:clean",
            }, events);

            // 2. Re-ducking starts a fresh watcher; ForceUnduck stops it cleanly after restore.
            events.Clear();
            _ = audio.AcquireDuck(50);
            audio.Drain();
            Assert.Equal(2, watchers.Count);
            Assert.True(watchers[1].IsAlive);

            audio.ForceUnduck();
            audio.Drain();
            Assert.False(watchers[1].IsAlive);
            Assert.False(watchers[1].JournalExistedAtStop);
            Assert.Equal(new[]
            {
                "watcher:start",
                "pactl:set-sink-input-volume 7 32768 32768",
                "pactl:set-sink-input-volume 7 65536 65536",
                "watcher:clean",
            }, events);

            // 3. Backstop / Shutdown also stop watcher cleanly after restoring.
            events.Clear();
            _ = audio.AcquireDuck(60);
            audio.Drain();
            Assert.Equal(3, watchers.Count);
            Assert.True(watchers[2].IsAlive);

            audio.RestoreDucksForBackstop(1500);
            Assert.False(watchers[2].IsAlive);
            Assert.False(watchers[2].JournalExistedAtStop);
            Assert.Equal(65536, currentVol);
            Assert.False(File.Exists(journal));
        }
        finally
        {
            audio.Shutdown();
            CoreSettings.Current.MasterVolume = oldMaster;
        }
    }

    [Fact]
    public void Linux_StubbedPactlInTests_NeverResolvesRealWatcherProcess()
    {
        var journal = Path.Combine(_dir, DuckRecovery.PulseFileName);
        Assert.Null(LibVlcAudio.ResolveDuckWatcherCommand(journal, OwnPid));
    }
}
