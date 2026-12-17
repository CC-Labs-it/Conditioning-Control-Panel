using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using Avalonia;
using Avalonia.Headless;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Services.Commands;
using ConditioningControlPanel.Services.Safety;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>Fix wave 2 #3: the post-panic quiet (Core PanicAftermath, WPF ccp-bugs #1464) on this head. Every
/// panic route arms it, the AI command gate reads it (seeded at start-up, WPF App.AiEffects.cs:19-20), and
/// only the user's own Start or Resume ends it early.</summary>
public sealed class PanicAftermathHeadTests
{
    private static void WithShell(Action<MainShellWindow, List<string>> body) => AvaloniaTestDispatcher.Run(() =>
    {
        if (Application.Current is null)
            AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>()
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
        var s = CoreSettings.Current;
        var old = (s.PanicKeyEnabled, s.PanicKey);
        var oldAll = PanicSurfaces.All;
        var stops = new List<string>();
        PanicSurfaces.All = new[] { new PanicSurfaces.Surface("probe", _ => stops.Add("stop")) };
        var shell = new MainShellWindow();
        shell.Show();
        PanicAftermath.EndQuiet();
        try { body(shell, stops); }
        finally
        {
            PanicAftermath.EndQuiet();
            PanicSurfaces.All = oldAll;
            if (LockCardWindow.IsAnyOpen()) LockCardWindow.ForceCloseAll();
            shell.Close();
            (s.PanicKeyEnabled, s.PanicKey) = old;
        }
    });

    [Fact]
    public void APressSpentOnALockCard_StillArmsTheQuiet() => WithShell((shell, stops) =>
    {
        var s = CoreSettings.Current;
        (s.PanicKeyEnabled, s.PanicKey) = (true, "F8");
        LockCardWindow.ShowOnAllMonitors("good girl", 1, strictMode: true);
        Assert.True(LockCardWindow.IsAnyOpen());
        var before = PanicAftermath.PanicCount;

        shell.HandlePanicKeyPress(new DateTime(2026, 1, 1));

        Assert.Empty(stops);                                // the lock-card rung returns before the stop pass
        Assert.True(PanicAftermath.TriggersSilenced());     // WPF arms it right after the rung is decided
        Assert.True(PanicAftermath.PanicCount > before);
    });

    /// <summary>Row C58: the achievement count throws on the full-stop path (no lock card open); the throw no longer
    /// ends the press, so the stop pass runs. (Row C70 removed this test's restore count with the restore.)</summary>
    [Fact]
    public void APressWhoseCountThrows_StillRunsTheStopPass() => WithShell((shell, stops) =>
    {
        var s = CoreSettings.Current;
        (s.PanicKeyEnabled, s.PanicKey) = (true, "F8");
        Assert.False(LockCardWindow.IsAnyOpen());
        var oldAchievements = global::ConditioningControlPanel.Avalonia.App.Achievements;
        var running = typeof(CoreEngine).GetField("_running", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
        // An achievement engine whose count throws: its progress is gone. The store's file is never created.
        var broken = new ConditioningControlPanel.Services.AchievementEngine(
            new ConditioningControlPanel.Services.AchievementStore(Path.Combine(Path.GetTempPath(), "ccp-c48-" + Guid.NewGuid().ToString("N"), "achievements.json")));
        typeof(ConditioningControlPanel.Services.AchievementEngine).GetProperty("Progress")!.SetValue(broken, null);
        try
        {
            global::ConditioningControlPanel.Avalonia.App.Achievements = broken;
            running.SetValue(null, true);   // the count only runs for a running engine
            shell.HandlePanicKeyPress(new DateTime(2026, 1, 1));
            Assert.Single(stops);      // row C58: the count's throw is caught, the stop pass runs
        }
        finally
        {
            running.SetValue(null, false);
            global::ConditioningControlPanel.Avalonia.App.Achievements = oldAchievements;
        }
    });

    /// <summary>Row B216: a game hand-off that throws is "not handed off": the stop of everything runs, and the press
    /// does not count toward the two-press exit. Ladder mode, so the hand-off rungs are asked.</summary>
    [Fact]
    public void AHandOffThatThrows_StopsEverythingAndIsNoExitRung() => WithShell((shell, stops) =>
    {
        var s = CoreSettings.Current;
        (s.PanicKeyEnabled, s.PanicKey) = (true, "F8");
        var oldOverride = s.PanicOverridesAll;
        var oldProbe = MainShellWindow.ForYouHandOff;
        var asked = 0;
        try
        {
            s.PanicOverridesAll = false;
            MainShellWindow.ForYouHandOff = () => { asked++; throw new InvalidOperationException("stand-in hand-off"); };
            shell.HandlePanicKeyPress(new DateTime(2026, 1, 1));
            Assert.Equal(1, asked);
            Assert.Single(stops);                             // the stop of everything ran
            Assert.Equal(0, shell.PanicPressCountForTest);    // and the press is no exit rung
        }
        finally
        {
            MainShellWindow.ForYouHandOff = oldProbe;
            s.PanicOverridesAll = oldOverride;
        }
    });

    /// <summary>Row C63: the Back Room's hand-off throws and a LATER probe (For You) answers yes: the press is not
    /// handed off, the stop of everything runs once, and the press is still no exit rung.</summary>
    [Fact]
    public void AProbeThatThrows_KeepsALaterProbeFromTakingThePress() => WithShell((shell, stops) =>
    {
        var s = CoreSettings.Current;
        (s.PanicKeyEnabled, s.PanicKey) = (true, "F8");
        var oldOverride = s.PanicOverridesAll;
        var (oldBackRoom, oldForYou) = (MainShellWindow.BackRoomHandOff, MainShellWindow.ForYouHandOff);
        var forYouAsked = 0;
        try
        {
            s.PanicOverridesAll = false;
            MainShellWindow.BackRoomHandOff = () => throw new InvalidOperationException("stand-in hand-off");
            MainShellWindow.ForYouHandOff = () => { forYouAsked++; return true; };
            shell.HandlePanicKeyPress(new DateTime(2026, 1, 1));
            Assert.Equal(1, forYouAsked);
            Assert.Single(stops);                             // the stop of everything ran
            Assert.Equal(0, shell.PanicPressCountForTest);    // and the press is still no exit rung
        }
        finally
        {
            (MainShellWindow.BackRoomHandOff, MainShellWindow.ForYouHandOff) = (oldBackRoom, oldForYou);
            s.PanicOverridesAll = oldOverride;
        }
    });

    /// <summary>Row C70 (design B): the panic fallback's radio mute and video mute always land, and nothing in the
    /// watchdog or the panic handler ever raises a level again. These go through the real queue, the real watchdog
    /// (its 2 s) and the real teardown, with the window's thread held busy by a bounded wait on the fallback's end.</summary>
    private sealed class StandInRadio : ConditioningControlPanel.Avalonia.Platform.RadioService.IRadioPlayer
    {
        private int _mutes, _raises;
        public int Mutes => Volatile.Read(ref _mutes);
        public int Raises => Volatile.Read(ref _raises);   // a gain above 0 set after a mute
        public bool IsPlaying => true;
        public bool IsPaused => false;
        public float Gain { set { if (value > 0f && Mutes > 0) Interlocked.Increment(ref _raises); } }
        public bool Open(string path, float gain) => true;
        public void Pause() { }
        public void Resume() { }
        public void Mute() => Interlocked.Increment(ref _mutes);
        public void Stop(bool releaseNow = false) { }
        public event Action? Ended { add { } remove { } }
        public event Action? Failed { add { } remove { } }
        public void Dispose() { }
    }

    private sealed record FallbackProbe(StandInRadio Radio, Func<int> VideoZeros, Func<int> Teardowns)
    {
        /// <summary>Holds the calling (window's) thread until <paramref name="count"/> fallback teardowns have ended.</summary>
        public bool WaitTeardowns(int count)
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            while (Teardowns() < count && clock.Elapsed < TimeSpan.FromSeconds(15)) Thread.Sleep(20);
            return Teardowns() >= count;
        }
    }

    private static void WithFallback(Action<MainShellWindow, List<string>, FallbackProbe> body) => WithShell((shell, stops) =>
    {
        var s = CoreSettings.Current;
        (s.PanicKeyEnabled, s.PanicKey) = (true, "F8");
        var root = Path.Combine(Path.GetTempPath(), "ccp-c70-" + Guid.NewGuid().ToString("N"));
        var radio = new StandInRadio();
        var service = new ConditioningControlPanel.Avalonia.Platform.RadioService(radio, () => null, () => { }, () => false,
            () => root, root, _ => System.Threading.Tasks.Task.FromResult<string?>(null),
            (_, _) => System.Threading.Tasks.Task.FromResult(false), postUi: a => a(), randomNext: _ => 0, useTimer: false);
        int zeros = 0, teardowns = 0;
        var pump = new ConditioningControlPanel.Avalonia.Views.Overlays.VlcVolumePump();
        var video = pump.Add(level => { if (level == 0) Interlocked.Increment(ref zeros); }, 60);
        // Row C77 a: counted from the watchdog's own finally, after its running mark is cleared. Counted inside the
        // teardown, the count ticked first, and a second fallback started in that gap returned early and was lost.
        var realEnded = ConditioningControlPanel.Avalonia.Platform.PanicWatchdog.FallbackEndedForTest;
        ConditioningControlPanel.Avalonia.Platform.PanicWatchdog.FallbackEndedForTest = () => Interlocked.Increment(ref teardowns);
        var aftermath = PanicAftermath.SnapshotForTest();
        try
        {
            using (ConditioningControlPanel.Avalonia.Platform.RadioService.UseInstanceForTests(service))
                body(shell, stops, new FallbackProbe(radio, () => Volatile.Read(ref zeros), () => Volatile.Read(ref teardowns)));
        }
        finally
        {
            ConditioningControlPanel.Avalonia.Platform.PanicWatchdog.FallbackEndedForTest = realEnded;
            PanicAftermath.RestoreForTest(aftermath);
            video.CloseAsync().Wait(TimeSpan.FromSeconds(5));
            service.Shutdown();
            try { Directory.Delete(root, recursive: true); } catch { }
            GC.KeepAlive(pump);
        }
    });

    /// <summary>A press whose handler stops nothing: the panic key is off while it runs.</summary>
    private static Action StopsNothing(MainShellWindow shell, DateTime at) => () =>
    {
        var s = CoreSettings.Current;
        s.PanicKeyEnabled = false;
        try { shell.HandlePanicKeyPress(at); }
        finally { s.PanicKeyEnabled = true; }
    };

    /// <summary>Row C70 fault (1): two presses in one stall; the first stops nothing, the second stops everything.
    /// At 8cf0adca4b the first press's settle put the radio back at once.</summary>
    [Fact]
    public void TwoPressesInOneStall_NoLevelIsEverRaised() => WithFallback((shell, stops, probe) =>
    {
        ConditioningControlPanel.Avalonia.Platform.PanicWatchdog.QueueWatched(StopsNothing(shell, new DateTime(2026, 1, 1, 12, 0, 0)));
        Assert.True(probe.WaitTeardowns(1), "the fallback never ran");
        ConditioningControlPanel.Avalonia.Platform.PanicWatchdog.QueueWatched(() => shell.HandlePanicKeyPress(new DateTime(2026, 1, 1, 12, 0, 1)));
        global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.Single(stops);                     // the second press stopped everything
        Assert.True(probe.Radio.Mutes >= 1);
        Assert.True(SpinUntil(() => probe.VideoZeros() >= 1));
        Assert.Equal(0, probe.Radio.Raises);
    });

    /// <summary>Row C70 fault (3): a press that stopped everything, then a later stalled press that stops nothing.
    /// At 8cf0adca4b the later press put the radio back.</summary>
    [Fact]
    public void ALaterStalledPressThatStopsNothing_RaisesNoLevel() => WithFallback((shell, stops, probe) =>
    {
        ConditioningControlPanel.Avalonia.Platform.PanicWatchdog.QueueWatched(() => shell.HandlePanicKeyPress(new DateTime(2026, 1, 1, 12, 0, 0)));
        Assert.True(probe.WaitTeardowns(1), "the first fallback never ran");
        global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.Single(stops);
        ConditioningControlPanel.Avalonia.Platform.PanicWatchdog.QueueWatched(StopsNothing(shell, new DateTime(2026, 1, 1, 12, 1, 0)));
        Assert.True(probe.WaitTeardowns(2), "the second fallback never ran");
        global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.Single(stops);
        Assert.True(probe.Radio.Mutes >= 2);
        Assert.Equal(0, probe.Radio.Raises);
    });

    /// <summary>Row C70: the press settles with nothing stopped and then keeps the window busy, so its fallback's mute
    /// steps come after the settle. At 8cf0adca4b both mutes were skipped; now both land.</summary>
    [Fact]
    public void APressSettledBeforeItsMuteStep_BothMutesStillLand() => WithFallback((shell, stops, probe) =>
    {
        var stopsNothing = StopsNothing(shell, new DateTime(2026, 1, 1, 12, 0, 0));
        ConditioningControlPanel.Avalonia.Platform.PanicWatchdog.QueueWatched(() => { stopsNothing(); probe.WaitTeardowns(1); });
        global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.Equal(1, probe.Teardowns());
        Assert.Empty(stops);
        Assert.True(probe.Radio.Mutes >= 1, "the radio mute was skipped");
        Assert.True(SpinUntil(() => probe.VideoZeros() >= 1), "the video mute was skipped");
        Assert.Equal(0, probe.Radio.Raises);
    });

    /// <summary>Row C70: the Lockdown fail-safe's own teardown lands both mutes, and no press that stops nothing raises
    /// a level afterwards (at 8cf0adca4b the press whose fallback had muted first put the radio back).</summary>
    [Fact]
    public void TheFailSafesOwnTeardown_LandsBothMutesAndNothingRaisesThem() => WithFallback((shell, stops, probe) =>
    {
        ConditioningControlPanel.Avalonia.Platform.PanicWatchdog.QueueWatched(StopsNothing(shell, new DateTime(2026, 1, 1, 12, 0, 0)));
        Assert.True(probe.WaitTeardowns(1), "the fallback never ran");
        var (mutes, zeros) = (probe.Radio.Mutes, probe.VideoZeros());
        System.Threading.Tasks.Task.Run(() => ConditioningControlPanel.Avalonia.Platform.PanicWatchdog.RunFallback("row C70 test")).Wait(TimeSpan.FromSeconds(15));
        Assert.Equal(2, probe.Teardowns());
        Assert.True(probe.Radio.Mutes > mutes, "the fail-safe's radio mute did not land");
        Assert.True(SpinUntil(() => probe.VideoZeros() > zeros), "the fail-safe's video mute did not land");
        global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.Empty(stops);
        Assert.Equal(0, probe.Radio.Raises);
    });

    /// <summary>Row C77 a: the count the fallback tests wait on ticks only once the next fallback can run. A second
    /// fallback asked for from the count's own callback runs its teardown, so a test's second count of two is reached.</summary>
    [Fact]
    public void TheFallbackCountTicksOnlyOnceTheNextFallbackCanRun()
    {
        var (realTeardown, realEnded, realRecovery) = (ConditioningControlPanel.Avalonia.Platform.PanicWatchdog.Teardown,
            ConditioningControlPanel.Avalonia.Platform.PanicWatchdog.FallbackEndedForTest,
            ConditioningControlPanel.Avalonia.Platform.PanicWatchdog.PostRecovery);
        int ran = 0, ended = 0;
        ConditioningControlPanel.Avalonia.Platform.PanicWatchdog.Teardown = () => Interlocked.Increment(ref ran);
        ConditioningControlPanel.Avalonia.Platform.PanicWatchdog.PostRecovery = a => a();
        ConditioningControlPanel.Avalonia.Platform.PanicWatchdog.FallbackEndedForTest = () =>
        {
            if (Interlocked.Increment(ref ended) == 1)
                ConditioningControlPanel.Avalonia.Platform.PanicWatchdog.RunFallback("row C77 a, the second fallback");
        };
        try
        {
            ConditioningControlPanel.Avalonia.Platform.PanicWatchdog.RunFallback("row C77 a, the first fallback");
            Assert.Equal(2, ran);
            Assert.Equal(2, ended);
        }
        finally
        {
            ConditioningControlPanel.Avalonia.Platform.PanicWatchdog.Teardown = realTeardown;
            ConditioningControlPanel.Avalonia.Platform.PanicWatchdog.FallbackEndedForTest = realEnded;
            ConditioningControlPanel.Avalonia.Platform.PanicWatchdog.PostRecovery = realRecovery;
        }
    }

    private static bool SpinUntil(Func<bool> done)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (!done() && clock.Elapsed < TimeSpan.FromSeconds(10)) Thread.Sleep(10);
        return done();
    }

    [Fact]
    public void ThePanicKeyThatCannotRun_ArmsNothing() => WithShell((shell, _) =>
    {
        var s = CoreSettings.Current;
        (s.PanicKeyEnabled, s.PanicKey) = (false, "F8");
        shell.HandlePanicKeyPress(new DateTime(2026, 1, 1));
        Assert.False(PanicAftermath.TriggersSilenced());
    });

    [Fact]
    public void TheStopPass_ArmsTheQuiet_ForTrayVoiceAndTheLeashGate()
    {
        // Tray Stop everything, the spoken safe word and the leash gate's Panic all run PanicSurfaces.StopAll.
        var saved = PanicSurfaces.All;
        var quietAtStop = new List<bool>();
        PanicAftermath.EndQuiet();
        try
        {
            // Quiet is a preamble, not a surface. Check it at every production stop position,
            // retaining a production quiet action if one is accidentally reintroduced.
            PanicSurfaces.All = saved.Select(s => s.Id == "panic-quiet"
                ? s : s with { Stop = _ => quietAtStop.Add(PanicAftermath.TriggersSilenced()) }).ToArray();
            PanicSurfaces.StopAll("tray/voice/leash");
            Assert.NotEmpty(quietAtStop);
            Assert.All(quietAtStop, quiet => Assert.True(quiet));
        }
        finally { PanicSurfaces.All = saved; PanicAftermath.EndQuiet(); }
    }

    [Fact]
    public void TheAiGate_ReadsTheQuietAndTheCount_OnceSeeded()
    {
        var (oldQuiet, oldCount) = (AiCommandService.PanicQuietProvider, AiCommandService.PanicCountProvider);
        try
        {
            AiCommandService.PanicQuietProvider = null;
            AiCommandService.PanicCountProvider = null;
            MainShellWindow.SeedPanicAftermath();
            PanicAftermath.EndQuiet();
            Assert.False(AiCommandService.PanicQuietProvider!());
            PanicAftermath.ArmQuiet();
            Assert.True(AiCommandService.PanicQuietProvider!());
            Assert.Equal(PanicAftermath.PanicCount, AiCommandService.PanicCountProvider!());
        }
        finally
        {
            PanicAftermath.EndQuiet();
            (AiCommandService.PanicQuietProvider, AiCommandService.PanicCountProvider) = (oldQuiet, oldCount);
        }
    }

    [Fact]
    public void TheUsersOwnStart_EndsTheQuiet() => WithShell((shell, _) =>
    {
        PanicAftermath.ArmQuiet();
        try
        {
            shell.RandomizeAndStart(new Random(1));   // "Jump right in", the user's own Start
            Assert.False(PanicAftermath.TriggersSilenced());
        }
        finally { MainShellWindow.StopEngine(); }
    });

    /// <summary>Routes that need a live desktop or a controller: a source scan, like PanicCancelsAiScanTests.</summary>
    [Theory]
    [InlineData("CCP.Avalonia/Views/Windows/MainShellWindow.PanicKey.cs", "internal bool StartPanicKey()", "SeedPanicAftermath();")]
    [InlineData("CCP.Avalonia/Platform/PanicWatchdog.cs", "private static void RunEmergencyTeardown()", "PanicAftermath.ArmQuiet()")]
    [InlineData("CCP.Core/Services/RemoteControl/RemoteCommands.cs", "public static void StopEffects(bool force", "if (force) Safety.PanicAftermath.ArmQuiet();")]
    [InlineData("CCP.Avalonia/Views/Windows/MainShellWindow.SessionRun.cs", "private async void BtnPauseSession_Click(", "PanicAftermath.EndQuiet();")]
    public void EveryRouteArmsOrEndsTheQuiet(string file, string signature, string call)
    {
        var src = File.ReadAllText(Path.Combine(RepoRoot(), file)).ReplaceLineEndings("\n");
        var start = src.IndexOf(signature, StringComparison.Ordinal);
        Assert.True(start >= 0, $"{signature} not found in {file}");
        var end = src.IndexOf("\n        }\n", start, StringComparison.Ordinal);
        if (end < 0) end = src.IndexOf("\n    }\n", start, StringComparison.Ordinal);
        Assert.Contains(call, src.Substring(start, end - start));
    }

    private static string RepoRoot([CallerFilePath] string here = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", ".."));
}
