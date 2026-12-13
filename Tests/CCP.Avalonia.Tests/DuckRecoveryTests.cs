using System;
using System.Collections.Generic;
using System.IO;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Services.Audio;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>Ducking crash recovery on the Avalonia head (WPF AudioService RecoverFromCrash + DuckRecoveryRule):
/// the pactl journal on Linux, and a WPF build's leftover journal on Windows. pactl and WASAPI are stubbed.</summary>
public sealed class DuckRecoveryTests : IDisposable
{
    // Fake app identities must never equal the testhost: production correctly skips its own audio.
    private static int SpotifyPid => Environment.ProcessId == 4242 ? 4243 : 4242;
    private static int RestartedSpotifyPid => Environment.ProcessId == 5555 ? 5556 : 5555;

    private readonly string _dir = Directory.CreateTempSubdirectory("ccp-duck").FullName;
    private string Journal => Path.Combine(_dir, DuckRecovery.PulseFileName);

    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    private static string Stream(int index, int pid, string binary, int vol = 65536) =>
        $"{{\"index\":{index},\"volume\":{{\"front-left\":{{\"value\":{vol}}},\"front-right\":{{\"value\":{vol}}}}}," +
        $"\"properties\":{{\"application.process.id\":\"{pid}\",\"application.process.binary\":\"{binary}\"}}}}";

    [Fact]
    public void MutedPlaybackDoesNotDuckOrJournalOtherApps()
    {
        ConditioningControlPanel.CoreSettings.Current.MasterVolume = 0;
        var calls = new List<string>();
        var audio = new LibVlcAudio(args => Record(calls, args), Journal);
        audio.Duck(80);
        audio.Drain();
        Assert.False(audio.IsDucked);
        Assert.Empty(calls);
        Assert.False(File.Exists(Journal));
    }

    [Fact]
    public void ADuckIsJournalledUntilItsUnduckHandsItBack()
    {
        var sets = new List<string>();
        var audio = new LibVlcAudio(args => args.StartsWith("-f json") ? "[" + Stream(7, SpotifyPid, "spotify") + "]" : Record(sets, args), Journal);
        ConditioningControlPanel.CoreSettings.Current.MasterVolume = 100; // recovery requires audible playback
        audio.Duck(80);
        audio.Drain();
        var owed = DuckRecovery.LoadPulse(Journal);
        Assert.Equal((SpotifyPid, "spotify"), (owed[7].Pid, owed[7].Name));
        Assert.Equal(new[] { "65536", "65536" }, owed[7].Volumes);

        audio.Unduck(-1);
        audio.Drain();
        Assert.False(File.Exists(Journal));   // nothing owed = no file
    }

    [Fact]
    public void OwnProcessIsExcludedWhileAnotherStreamWithTheSameNameIsJournalled()
    {
        var sets = new List<string>();
        var audio = new LibVlcAudio(args => args.StartsWith("-f json")
            ? "[" + Stream(7, Environment.ProcessId, "spotify") + "," + Stream(8, SpotifyPid, "spotify") + "]"
            : Record(sets, args), Journal);
        try
        {
            audio.Duck(80);
            audio.Drain();
            var owed = Assert.Single(DuckRecovery.LoadPulse(Journal));
            Assert.Equal(8, owed.Key);
            Assert.Equal(SpotifyPid, owed.Value.Pid);
            Assert.Equal(new[] { "65536", "65536" }, owed.Value.Volumes);
            Assert.Equal(new[] { "set-sink-input-volume 8 13107 13107" }, sets);
            audio.Unduck(-1);
            audio.Drain();
            Assert.Equal(new[] { "set-sink-input-volume 8 13107 13107", "set-sink-input-volume 8 65536 65536" }, sets);
            Assert.False(File.Exists(Journal));
        }
        finally { audio.Shutdown(); }
    }

    [Fact]
    public void ARestoreThatCannotLandStaysJournalled()
    {
        var gone = false;
        var audio = new LibVlcAudio(args =>
        {
            if (args.StartsWith("-f json")) return "[" + Stream(7, SpotifyPid, "spotify") + "]";
            if (gone) throw new InvalidOperationException("No such entity");
            return "";
        }, Journal);
        ConditioningControlPanel.CoreSettings.Current.MasterVolume = 100; // recovery requires audible playback
        audio.Duck(80);
        audio.Drain();
        gone = true;                           // the app closed while ducked
        audio.Unduck(-1);
        audio.Drain();
        Assert.True(DuckRecovery.LoadPulse(Journal).ContainsKey(7));
    }

    [Fact]
    public void AParkedRestoreIsRetriedWhileTheRunGoesOn()
    {
        var gone = false;
        var listing = "[" + Stream(7, SpotifyPid, "spotify") + "]";
        var sets = new List<string>();
        var audio = new LibVlcAudio(args =>
        {
            if (args.StartsWith("-f json")) return listing;
            if (gone) throw new InvalidOperationException("No such entity");
            return Record(sets, args);
        }, Journal);
        ConditioningControlPanel.CoreSettings.Current.MasterVolume = 100; // recovery requires audible playback
        audio.Duck(80);
        audio.Drain();
        gone = true;                           // the app's stream ended while ducked
        audio.Unduck(-1);
        audio.Drain();
        Assert.True(audio.RetryArmed);         // WPF RestoreRetryTick: every 5 s for 3 min
        gone = false;
        listing = "[" + Stream(9, SpotifyPid, "spotify", 13107) + "]";   // it plays again on a new stream
        sets.Clear();
        audio.RetryParked();
        Assert.Equal(new[] { "set-sink-input-volume 9 65536 65536" }, sets);
        Assert.False(File.Exists(Journal));
        Assert.False(audio.RetryArmed);
    }

    [Theory]
    [InlineData(80, 13107)]
    [InlineData(50, 32768)]
    public void ADuckOfAParkedStreamKeepsItsTrueOriginal(int strength, int expectedVolume)
    {
        var failOnce = false;
        var listing = "[" + Stream(7, SpotifyPid, "spotify") + "]";
        var sets = new List<string>();
        var audio = new LibVlcAudio(args =>
        {
            if (args.StartsWith("-f json")) return listing;
            if (failOnce) { failOnce = false; throw new InvalidOperationException("busy"); }
            return Record(sets, args);
        }, Journal);
        ConditioningControlPanel.CoreSettings.Current.MasterVolume = 100; // recovery requires audible playback
        audio.Duck(80);
        audio.Drain();
        failOnce = true;                       // the hand-back misses: 65536 is parked
        audio.Unduck(-1);
        audio.Drain();
        listing = "[" + Stream(7, SpotifyPid, "spotify", 13107) + "]";   // still at the ducked level
        sets.Clear();
        audio.Duck(strength);
        audio.Drain();
        Assert.Equal($"set-sink-input-volume 7 {expectedVolume} {expectedVolume}", Assert.Single(sets));
        Assert.Equal(new[] { "65536", "65536" }, DuckRecovery.LoadPulse(Journal)[7].Volumes);
        sets.Clear();
        audio.Unduck(-1);
        audio.Drain();
        Assert.Equal(new[] { "set-sink-input-volume 7 65536 65536" }, sets);
    }

    // Audit c18 #3, WPF AudioService.cs:1071, :1586 (DuckRecoveryRule.ClaimOriginal): an app that restarted (a new
    // stream index and PID) while its restore was parked claims the parked original by name, and a rescan takes it
    // even while it is silent, because a 0 there is most likely our own old duck.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ARestartedAppClaimsItsParkedOriginalByName(bool silentOnRescan)
    {
        var gone = false;
        var listing = "[" + Stream(7, SpotifyPid, "spotify") + "]";
        var sets = new List<string>();
        var audio = new LibVlcAudio(args =>
        {
            if (args.StartsWith("-f json")) return listing;
            if (gone) throw new InvalidOperationException("No such entity");
            return Record(sets, args);
        }, Journal);
        ConditioningControlPanel.CoreSettings.Current.MasterVolume = 100;
        try
        {
            audio.Duck(80);
            audio.Drain();
            gone = true;                           // Spotify quits while ducked: 65536 is parked
            audio.Unduck(-1);
            audio.Drain();
            gone = false;
            listing = "[]";
            sets.Clear();
            audio.Duck(80);
            audio.Drain();
            Assert.Empty(sets);
            // It comes back as a new process on a new stream, still at the level we left it at.
            listing = "[" + Stream(9, RestartedSpotifyPid, "spotify", silentOnRescan ? 0 : 13107) + "]";
            if (silentOnRescan) audio.RescanForTests();
            else { audio.Unduck(-1); audio.Drain(); audio.Duck(80); }
            audio.Drain();
            Assert.Equal("set-sink-input-volume 9 13107 13107", Assert.Single(sets));
            var owed = Assert.Single(DuckRecovery.LoadPulse(Journal));
            Assert.Equal(9, owed.Key);                                        // the parked 7 was claimed
            Assert.Equal((RestartedSpotifyPid, "spotify"), (owed.Value.Pid, owed.Value.Name));
            Assert.Equal(new[] { "65536", "65536" }, owed.Value.Volumes);    // the TRUE original
            sets.Clear();
            audio.Unduck(-1);
            audio.Drain();
            Assert.Equal(new[] { "set-sink-input-volume 9 65536 65536" }, sets);
            Assert.False(File.Exists(Journal));
        }
        finally { audio.Shutdown(); }
    }

    [Fact]
    public void ARescanStillSkipsASilentStreamWhenNothingIsParked()
    {
        var listing = "[" + Stream(7, SpotifyPid, "spotify") + "]";
        var sets = new List<string>();
        var audio = new LibVlcAudio(args => args.StartsWith("-f json") ? listing : Record(sets, args), Journal);
        ConditioningControlPanel.CoreSettings.Current.MasterVolume = 100;
        try
        {
            audio.Duck(80);
            audio.Drain();
            listing = "[" + Stream(7, SpotifyPid, "spotify", 13107) + "," + Stream(9, RestartedSpotifyPid, "discord", 0) + "]";
            sets.Clear();
            audio.RescanForTests();
            audio.Drain();
            Assert.Empty(sets);
            Assert.Equal(new[] { 7 }, DuckRecovery.LoadPulse(Journal).Keys);
        }
        finally { audio.Shutdown(); }
    }

    [Fact]
    public void LaunchRestoresARestartedAppByNameAndRetainsUnlandedEntries()
    {
        DuckRecovery.SavePulse(Journal, new Dictionary<int, DuckRecovery.PulseStream>
        {
            [7] = new(SpotifyPid, "spotify", new[] { "60000", "60000" }),
            [8] = new(4343, "gone-app", new[] { "50000", "50000" }),
        });
        var sets = new List<string>();
        var own = Environment.ProcessId;
        var audio = new LibVlcAudio(args => args.StartsWith("-f json")
            ? "[" + Stream(12, RestartedSpotifyPid, "spotify", 13107) + "," + Stream(13, own, "spotify", 13107) + "]"
            : Record(sets, args), Journal);
        audio.RecoverDucks();
        audio.Drain();
        Assert.Equal(new[] { "set-sink-input-volume 12 60000 60000" }, sets);   // never our own stream
        var remaining = DuckRecovery.LoadPulse(Journal);
        var gone = Assert.Single(remaining);
        Assert.Equal(8, gone.Key);
        Assert.Equal((4343, "gone-app"), (gone.Value.Pid, gone.Value.Name));
        Assert.Equal(new[] { "50000", "50000" }, gone.Value.Volumes);
    }

    [Fact]
    public void LaunchRecoveryRetainsUnlandedEntriesAcrossLaunchesUntilAppReturnsAndDeletesFile()
    {
        var gonePid = Environment.ProcessId == 4343 ? 4344 : 4343;
        var goneRestartedPid = Environment.ProcessId == 6666 ? 6667 : 6666;
        DuckRecovery.SavePulse(Journal, new Dictionary<int, DuckRecovery.PulseStream>
        {
            [7] = new(SpotifyPid, "spotify", new[] { "60000", "60000" }),
            [8] = new(gonePid, "gone-app", new[] { "50000", "50000" }),
        });
        var listing = "[]";
        var sets = new List<string>();
        var audio = new LibVlcAudio(args => args.StartsWith("-f json") ? listing : Record(sets, args), Journal);

        // Launch 1: neither app is playing -> both entries remain on disk
        audio.RecoverDucks();
        audio.Drain();
        Assert.Empty(sets);
        Assert.Equal(2, DuckRecovery.LoadPulse(Journal).Count);

        // Launch 2: spotify starts playing -> spotify lands and is removed, gone-app stays
        listing = "[" + Stream(12, RestartedSpotifyPid, "spotify", 13107) + "]";
        audio.RecoverDucks();
        audio.Drain();
        Assert.Equal(new[] { "set-sink-input-volume 12 60000 60000" }, sets);
        var afterSecond = DuckRecovery.LoadPulse(Journal);
        Assert.Equal("gone-app", Assert.Single(afterSecond).Value.Name);

        // Launch 3: gone-app returns -> restored and journal deleted
        sets.Clear();
        listing = "[" + Stream(20, goneRestartedPid, "gone-app", 10000) + "]";
        audio.RecoverDucks();
        audio.Drain();
        Assert.Equal(new[] { "set-sink-input-volume 20 50000 50000" }, sets);
        Assert.False(File.Exists(Journal));
    }

    [Fact]
    public void RecoverPulsePreservesAllEntriesWhenPactlFails()
    {
        DuckRecovery.SavePulse(Journal, new Dictionary<int, DuckRecovery.PulseStream>
        {
            [7] = new(SpotifyPid, "spotify", new[] { "60000", "60000" }),
        });
        int restored = DuckRecovery.RecoverPulse(Journal, _ => throw new InvalidOperationException("pulse unavailable"), Environment.ProcessId);
        Assert.Equal(0, restored);
        Assert.Equal("spotify", Assert.Single(DuckRecovery.LoadPulse(Journal)).Value.Name);
    }

    [Fact]
    public void CarriedOverUnlandedEntryDoesNotCollideWhenSameSinkInputIndexIsReusedByAnotherApp()
    {
        var firefoxPid = Environment.ProcessId == 7777 ? 7778 : 7777;
        DuckRecovery.SavePulse(Journal, new Dictionary<int, DuckRecovery.PulseStream>
        {
            [7] = new(SpotifyPid, "spotify", new[] { "60000", "60000" }),
        });
        var listing = "[" + Stream(7, firefoxPid, "firefox", 65536) + "]";
        var sets = new List<string>();
        var audio = new LibVlcAudio(args => args.StartsWith("-f json") ? listing : Record(sets, args), Journal);
        ConditioningControlPanel.CoreSettings.Current.MasterVolume = 100;

        try
        {
            audio.RecoverDucks();
            audio.Drain();
            Assert.Empty(sets);

            // PulseAudio reused sink-input index 7 for firefox; ducking firefox must NOT overwrite spotify's recovery entry.
            audio.Duck(80);
            audio.Drain();
            var duringDuck = DuckRecovery.LoadPulse(Journal);
            Assert.Equal(2, duringDuck.Count);
            Assert.Equal("firefox", duringDuck[7].Name);
            var carried = Assert.Single(duringDuck, kv => kv.Key < 0 && kv.Value.Name == "spotify");
            Assert.Equal(new[] { "60000", "60000" }, carried.Value.Volumes);

            // Unducking restores firefox on index 7 while preserving spotify's carried entry.
            sets.Clear();
            audio.Unduck(-1);
            audio.Drain();
            Assert.Equal(new[] { "set-sink-input-volume 7 65536 65536" }, sets);
            var afterUnduck = DuckRecovery.LoadPulse(Journal);
            var stillOwed = Assert.Single(afterUnduck);
            Assert.Equal("spotify", stillOwed.Value.Name);
            Assert.Equal(new[] { "60000", "60000" }, stillOwed.Value.Volumes);
        }
        finally { audio.Shutdown(); }
    }

    [Fact]
    public void ToPersistUnique_KeepsLiveKeysAndRelocatesCollidingParkedEntries()
    {
        var live = new Dictionary<int, string> { [7] = "firefox" };
        var parked = new Dictionary<int, string> { [7] = "spotify", [-1] = "vlc" };
        var merged = DuckRecoveryRule.ToPersistUnique(live, parked);
        Assert.Equal(3, merged.Count);
        Assert.Equal("firefox", merged[7]);
        Assert.Equal("vlc", merged[-1]);
        Assert.Equal("spotify", merged[-2]);
    }

    [Fact]
    public void RestoreDucksForBackstop_RestoresLiveAndJournalledStreamsWithinBudget()
    {
        var listing = "[" + Stream(7, SpotifyPid, "spotify", 65536) + "]";
        var sets = new List<string>();
        var audio = new LibVlcAudio(args => args.StartsWith("-f json") ? listing : Record(sets, args), Journal);
        ConditioningControlPanel.CoreSettings.Current.MasterVolume = 100;
        try
        {
            audio.Duck(80);
            audio.Drain();
            sets.Clear();
            audio.RestoreDucksForBackstop(1500);
            Assert.Equal(new[] { "set-sink-input-volume 7 65536 65536" }, sets);
            Assert.False(File.Exists(Journal));
        }
        finally { audio.Shutdown(); }
    }

    // Preview bug 6 ("especially when there's multiple things ducking"): several owners share one duck. Other
    // apps stay down until the LAST owner lets go, are handed back once at their true level, and a duck taken
    // again before that restore has landed never reads a ducked level as an original.
    [Fact]
    public void SeveralOwnersHoldOneDuckAndTheLastReleaseHandsTheTrueLevelBack()
    {
        var level = 65536;
        var sets = new List<string>();
        var audio = new LibVlcAudio(args =>
        {
            if (args.StartsWith("-f json")) return "[" + Stream(7, SpotifyPid, "spotify", level) + "]";
            lock (sets) sets.Add(args);
            level = int.Parse(args.Split(' ')[2]);   // pactl really moves the stream
            return "";
        }, Journal);
        ConditioningControlPanel.CoreSettings.Current.MasterVolume = 100;
        try
        {
            audio.Duck(80);                       // a mandatory video (it releases with -1)
            const long whisper = 0;               // a fresh ducker's generation, as the whisper reads it
            audio.Duck(70);                       // a whisper
            audio.Duck(60);                       // a flash voice
            audio.Drain();
            Assert.Equal(new[] { "set-sink-input-volume 7 13107 13107" }, sets);   // one sweep, the first owner's strength

            audio.Unduck(whisper);
            audio.Unduck(whisper);
            audio.Drain();
            Assert.True(audio.IsDucked);
            Assert.Single(sets);                  // two of three released: still down

            audio.Unduck(-1);                     // the last owner: handed back
            audio.Duck(80);                       // and a new owner before that restore has run
            audio.Drain();
            Assert.Equal(new[]
            {
                "set-sink-input-volume 7 13107 13107",
                "set-sink-input-volume 7 65536 65536",
                "set-sink-input-volume 7 13107 13107",
            }, sets);
            audio.Unduck(-1);
            audio.Drain();
            Assert.Equal(65536, level);
            Assert.False(File.Exists(Journal));
        }
        finally { audio.Shutdown(); }
    }

    // Preview bug 6: PulseAudio stream-restore / PipeWire restore-stream start an app's next stream at the last
    // volume set for that app, which during a duck is our ducked level. The rescan took that as the new stream's
    // original, so the unduck handed the ducked level back and the app kept it for every later stream.
    [Fact]
    public void AStreamBornAtItsSiblingsDuckedLevelIsHandedTheTrueLevelBack()
    {
        var firefox = Environment.ProcessId == 7777 ? 7778 : 7777;
        var listing = "[" + Stream(7, firefox, "firefox", 65536) + "]";
        var sets = new List<string>();
        var audio = new LibVlcAudio(args => args.StartsWith("-f json") ? listing : Record(sets, args), Journal);
        ConditioningControlPanel.CoreSettings.Current.MasterVolume = 100;
        try
        {
            audio.Duck(80);
            audio.Drain();
            Assert.Equal(new[] { "set-sink-input-volume 7 13107 13107" }, sets);

            // The next video opens a new stream, born at the remembered (ducked) level.
            listing = "[" + Stream(7, firefox, "firefox", 13107) + "," + Stream(9, firefox, "firefox", 13107) + "]";
            sets.Clear();
            audio.RescanForTests();
            audio.Drain();
            Assert.DoesNotContain("set-sink-input-volume 9 2621 2621", sets);   // never ducked twice over
            Assert.Equal(new[] { "65536", "65536" }, DuckRecovery.LoadPulse(Journal)[9].Volumes);

            sets.Clear();
            audio.Unduck(-1);
            audio.Drain();
            Assert.Contains("set-sink-input-volume 7 65536 65536", sets);
            Assert.Contains("set-sink-input-volume 9 65536 65536", sets);
        }
        finally { audio.Shutdown(); }
    }

    [Fact]
    public void AStreamOfAnotherAppOrAtItsOwnLevelKeepsItsOwnOriginal()
    {
        var ducked = new[] { new DuckRecovery.PulseStream(1, "firefox", new[] { "65536", "65536" }) };
        Assert.Equal(new[] { "65536", "65536" }, DuckRecovery.EchoOfOwnDuck(new DuckRecovery.SinkInput(9, 1, "firefox", new[] { 13107, 13107 }), ducked, 0.2));
        Assert.Null(DuckRecovery.EchoOfOwnDuck(new DuckRecovery.SinkInput(9, 2, "spotify", new[] { 13107, 13107 }), ducked, 0.2));
        Assert.Null(DuckRecovery.EchoOfOwnDuck(new DuckRecovery.SinkInput(9, 1, "firefox", new[] { 40000, 40000 }), ducked, 0.2));
        Assert.Null(DuckRecovery.EchoOfOwnDuck(new DuckRecovery.SinkInput(9, 1, "firefox", new[] { 13107 }), ducked, 0.2));
        Assert.Null(DuckRecovery.EchoOfOwnDuck(new DuckRecovery.SinkInput(9, 1, "firefox", new[] { 65536, 65536 }), ducked, 1.0));
    }

    // Preview bug 6: after a kill, an app that was not playing at the next launch got its level back only at
    // the next duck; the launch now retries for the same window as an unduck that could not land.
    [Fact]
    public void LaunchRecoveryKeepsRetryingAnAppThatWasNotPlaying()
    {
        DuckRecovery.SavePulse(Journal, new Dictionary<int, DuckRecovery.PulseStream>
            { [7] = new(SpotifyPid, "spotify", new[] { "60000", "60000" }) });
        var audio = new LibVlcAudio(args => args.StartsWith("-f json") ? "[]" : "", Journal);
        try
        {
            audio.RecoverDucks();
            audio.Drain();
            Assert.True(audio.RetryArmed);
        }
        finally { audio.Shutdown(); }
    }

    [Fact]
    public void LaunchRecoveryRunsBeforeANewDuckJournals()
    {
        DuckRecovery.SavePulse(Journal, new Dictionary<int, DuckRecovery.PulseStream> { [7] = new(SpotifyPid, "spotify", new[] { "60000", "60000" }) });
        var sets = new List<string>();
        var audio = new LibVlcAudio(args => args.StartsWith("-f json") ? "[" + Stream(7, SpotifyPid, "spotify", 12000) + "]" : Record(sets, args), Journal);
        audio.RecoverDucks();
        ConditioningControlPanel.CoreSettings.Current.MasterVolume = 100; // recovery requires audible playback
        audio.Duck(50);
        audio.Drain();
        Assert.Equal("set-sink-input-volume 7 60000 60000", sets[0]);
        Assert.Equal(new[] { "12000", "12000" }, DuckRecovery.LoadPulse(Journal)[7].Volumes);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DrainWaitsForLaunchRecoveryEvenPastTheShutdownBudget(bool windows)
    {
        var release = new System.Threading.Tasks.TaskCompletionSource();
        var sets = new List<string>();
        Action drain;
        if (windows)
        {
            var audio = new WindowsDucker(_ => 0, _ => "", null, () => false, 999, release.Task);
            drain = () => audio.Drain();
        }
        else
        {
            DuckRecovery.SavePulse(Journal, new Dictionary<int, DuckRecovery.PulseStream>
                { [7] = new(SpotifyPid, "spotify", new[] { "60000", "60000" }) });
            var audio = new LibVlcAudio(args =>
            {
                if (!args.StartsWith("-f json")) return Record(sets, args);
                release.Task.GetAwaiter().GetResult();
                return "[" + Stream(7, SpotifyPid, "spotify", 12000) + "]";
            }, Journal);
            audio.RecoverDucks();
            drain = () => audio.Drain();
        }
        using var started = new System.Threading.ManualResetEventSlim();
        var drained = System.Threading.Tasks.Task.Factory.StartNew(() => { started.Set(); drain(); },
            System.Threading.CancellationToken.None, System.Threading.Tasks.TaskCreationOptions.LongRunning,
            System.Threading.Tasks.TaskScheduler.Default);
        try
        {
            Assert.True(started.Wait(TimeSpan.FromSeconds(10)));
            // The launch work is still held beyond the old 2 s timeout. Drain must not claim it finished.
            Assert.False(drained.Wait(TimeSpan.FromSeconds(3)));
        }
        finally
        {
            release.TrySetResult();
            drained.GetAwaiter().GetResult();
            drain();
        }
        if (!windows)
        {
            Assert.Equal(new[] { "set-sink-input-volume 7 60000 60000" }, sets);
            Assert.False(File.Exists(Journal));
        }
    }

    [Fact]
    public void ADifferentChannelLayoutGetsOneVolume()
    {
        Assert.Equal("60000 60000", DuckRecovery.VolumeArgs(new[] { "60000", "60000" }, 2));
        Assert.Equal("60000", DuckRecovery.VolumeArgs(new[] { "60000" }, 6));
        Assert.Equal("60000", DuckRecovery.VolumeArgs(new[] { "50000", "60000" }, 1));
    }

    [Fact]
    public void AWpfJournalIsRestoredBySameAppThenDeleted()
    {
        File.WriteAllText(Path.Combine(_dir, DuckRecovery.WpfFileName), "{\"100\":0.8,\"200\":0.5,\"300\":0.9}");
        File.WriteAllText(Path.Combine(_dir, DuckRecovery.WpfNamesFileName), "{\"100\":\"Spotify\",\"200\":\"chrome\",\"300\":\"vlc\"}");
        var set = new Dictionary<int, float>();
        var own = 999;
        var sessions = new List<(int, Action<float>)>
        {
            (100, v => set[100] = v),   // same PID, same app
            (201, v => set[201] = v),   // chrome restarted
            (300, v => set[300] = v),   // PID 300 recycled by another app
            (own, v => set[own] = v),
        };
        var names = new Dictionary<int, string> { [100] = "Spotify", [201] = "chrome", [300] = "notepad", [own] = "chrome" };
        var n = DuckRecovery.RecoverWpfJournal(_dir, () => sessions, pid => names[pid], own);
        Assert.Equal(2, n);
        Assert.Equal(new Dictionary<int, float> { [100] = 0.8f, [201] = 0.5f }, set);
        Assert.False(File.Exists(Path.Combine(_dir, DuckRecovery.WpfFileName)));
        Assert.False(File.Exists(Path.Combine(_dir, DuckRecovery.WpfNamesFileName)));
    }

    [Fact]
    public void WasapiSessionsEnumerateWithoutTouchingAnything()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var scope = WasapiSessions.Collect();   // read-only: PIDs only, no volume is set
        Assert.All(scope.Sessions, s => Assert.True(s.Pid >= 0));
    }

    [Fact]
    public void StartUpWiresBothRecoveries()
    {
        var src = File.ReadAllText(Path.Combine(RepoRoot(), "CCP.Avalonia", "App.axaml.cs"));
        Assert.Contains("Platform.DuckRecovery.RecoverWpfJournalAtLaunch(CorePaths.UserData)", src);
        Assert.Contains("vlc.StartDuckJournal(Path.Combine(CorePaths.UserData, Platform.DuckRecovery.PulseFileName))", src);
    }

    private static string Record(List<string> sets, string args) { lock (sets) sets.Add(args); return ""; }

    private static string RepoRoot([System.Runtime.CompilerServices.CallerFilePath] string here = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", ".."));
}
