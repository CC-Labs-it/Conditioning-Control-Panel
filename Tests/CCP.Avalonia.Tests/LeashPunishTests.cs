using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using ConditioningControlPanel.Avalonia.Views.Deeper;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Models.Deeper;
using ConditioningControlPanel.Services.Deeper;
using Avalonia.Threading;
using Avalonia.Controls;
using Avalonia.LogicalTree;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Controls.Leash;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Leash;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>leash-punish (WPF MainWindow.Leash.cs StartLeashTask / OnLeashCompleted / LeashOnPanicPress,
/// AppLeashTaskHost, LeashPunishWindow): from a launcher tile, the gate's main button starts the task on the Core
/// LeashTaskRunner; finishing it completes the punishment and the gate stays down; a panic parks the task and closes
/// the caged video window. The real Core LeashService on a no-network wire; the features behind the runner are faked.</summary>
[Collection(RunsAloneCollection.Name)]
public sealed class LeashPunishTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LockedHint_ExplainsHowToCut(bool wayland) => Run((shell, launcher, svc, host, runner) =>
    {
        var (display, session, key) = (Environment.GetEnvironmentVariable("WAYLAND_DISPLAY"), Environment.GetEnvironmentVariable("XDG_SESSION_TYPE"), CoreSettings.Current.PanicKey);
        try
        {
            Environment.SetEnvironmentVariable("WAYLAND_DISPLAY", wayland ? "wayland-test" : null);
            Environment.SetEnvironmentVariable("XDG_SESSION_TYPE", wayland ? "wayland" : "x11");
            CoreSettings.Current.PanicKey = "F10";
            Assert.True(LeashPunishWindow.OpenUrl("https://example.com", "holder", true));
            var hint = LeashPunishWindow.Current!.GetLogicalDescendants().OfType<TextBlock>().Single(t => (string?)t.Tag == "leash-punish-hint");
            Assert.Equal(LeashHead.WaylandSession ? Loc.Get("leash_self_cut_wayland") : Loc.GetF("leash_punish_hold", LeashHoldToCut.KeyLabel("F10")), hint.Text);
        }
        finally
        {
            LeashPunishWindow.CloseNow();
            Environment.SetEnvironmentVariable("WAYLAND_DISPLAY", display);
            Environment.SetEnvironmentVariable("XDG_SESSION_TYPE", session);
            CoreSettings.Current.PanicKey = key;
        }
    });

    /// <summary>Row B48 (review finding BR3): on Linux an iframe on a site's leash page could post 'leash-ended' and end
    /// the punishment early, so a site's page trusts the top frame only; our own local video page has no frame.</summary>
    [Fact]
    public void ASitesLeashPageTrustsTheTopFrameOnly() => Run((shell, launcher, svc, host, runner) =>
    {
        LeashPunishWindow.CreateWeb = true;   // Run puts the old value back
        Assert.True(LeashPunishWindow.OpenUrl("https://example.com/video", "holder", true));
        Assert.True(LeashPunishWindow.Current!.View!.TrustTopFrameOnly);
        LeashPunishWindow.CloseNow();
        var file = Path.GetTempFileName();
        try
        {
            Assert.True(LeashPunishWindow.OpenFile(file, "holder", true));
            Assert.False(LeashPunishWindow.Current!.View!.TrustTopFrameOnly);
        }
        finally { LeashPunishWindow.CloseNow(); File.Delete(file); }
    });

    /// <summary>WPF LeashPunishWindow.cs:109-127: both head pills are FriendsLook.Pill with a plain string, so the
    /// words alone in Display 13, never focusable.</summary>
    [Fact]
    public void HeadButtonsAreWordsOnly() => Run((shell, launcher, svc, host, runner) =>
    {
        try
        {
            Assert.True(LeashPunishWindow.OpenUrl("https://example.com", "holder", true));
            foreach (var tag in new[] { "leash-punish-cut", "leash-punish-fullscreen" })
            {
                var b = LeashPunishWindow.Current!.GetLogicalDescendants().OfType<Button>().Single(x => (string?)x.Tag == tag);
                var words = Assert.IsType<TextBlock>(b.Content);
                Assert.Equal(13, words.FontSize);
                Assert.Contains("Fredoka", words.FontFamily.ToString());
                Assert.False(b.Focusable);
            }
            LeashAskTests.SaveStill(LeashPunishWindow.Current!, "leash-punish-head.png");
        }
        finally { LeashPunishWindow.CloseNow(); }
    });

    [Fact]
    public void RefusedClose_PlaysDenied() => Run((shell, launcher, svc, host, runner) =>
    {
        var (play, stoppable, art, muted, rules, volume) = (CoreAudio.PlayOneShotProvider, CoreAudio.PlayStoppableProvider, CoreModArt.AudioOverridePathProvider, CoreAudio.IsOutputSuppressedProvider, LeashSound.Rules, CoreSettings.Current.MasterVolume);
        var file = Path.GetTempFileName();
        string? cue = null; var oneShots = 0;
        try
        {
            CoreSettings.Current.MasterVolume = 50;
            // Restack r2-b016: one cue per refusal, the stoppable one, so close and panic can cut it.
            CoreAudio.PlayOneShotProvider = (_, _, _, _, _) => oneShots++;
            CoreAudio.PlayStoppableProvider = (_, _, tag, _, _) => { cue = tag; return () => { }; };
            CoreModArt.AudioOverridePathProvider = _ => file;
            CoreAudio.IsOutputSuppressedProvider = () => false;
            LeashSound.Rules = new LeashSfxRules();
            Assert.True(LeashPunishWindow.OpenUrl("https://example.com", "holder", true));
            LeashPunishWindow.Current!.Refuse();
            Assert.Equal("leash-denied", cue);
            Assert.Equal(0, oneShots);
        }
        finally
        {
            LeashPunishWindow.CloseNow();
            (CoreAudio.PlayOneShotProvider, CoreAudio.PlayStoppableProvider, CoreModArt.AudioOverridePathProvider, CoreAudio.IsOutputSuppressedProvider, LeashSound.Rules, CoreSettings.Current.MasterVolume) = (play, stoppable, art, muted, rules, volume);
            File.Delete(file);
        }
    });

    private sealed class FakeHost : ILeashTaskHost
    {
        public int Cards, Shows;
        public int LockCardsCompleted => Cards;
        public bool ShowLockCard() { Shows++; return true; }
        public bool LockCardOpen => false; public bool SessionRunning => false; public bool BubblesRunning => false;
        public bool WatchOpen => false; public bool WatchCaged => false;
        public bool StartSession(PunishKind kind, int minutes) => false;
        public bool StartBubbles() => false;
        public bool OpenWatch(LeashWatch watch) => false;
        public LeashWatchSample? SampleWatch(LeashWatch watch) => null;
        public void StopSession() { } public void StopBubbles() { }
        public event Action? BubblePopped { add { } remove { } }
        public event Action<LeashWatch>? WatchFinished { add { } remove { } }
        public event Action<LeashWatch>? WatchFailed { add { } remove { } }
        public void EndWatch() { }
    }
    private static DateTimeOffset Now = DateTimeOffset.UtcNow;   // stepped by hand (P08)
    private static void Run(Action<MainShellWindow, LauncherWindow, LeashService, FakeHost, LeashTaskRunner> body) =>
        LeashGateCardTests.Run(punished: true, (shell, launcher, svc) =>
        {
            var (oldRunner, oldTimer, oldWeb) = (LeashTaskHost.Runner, LeashTaskRunner.TimerFactory, LeashPunishWindow.CreateWeb);
            var host = new FakeHost();
            LeashTaskRunner.TimerFactory = () => null;   // P08: the test ticks the runner by hand
            var runner = new LeashTaskRunner(host, () => Now);
            LeashTaskHost.Runner = runner;
            LeashPunishWindow.CreateWeb = false;
            try { body(shell, launcher, svc, host, runner); }
            finally
            {
                LeashPunishWindow.CloseNow();
                (LeashTaskHost.Runner, LeashTaskRunner.TimerFactory, LeashPunishWindow.CreateWeb) = (oldRunner, oldTimer, oldWeb);
            }
        });

    [Fact]
    public void RefusedClosePlaysDeniedAndPanicStopsIt() => LeashGateCardTests.Run(punished: false, (shell, _, svc) =>
    {
        var block = LeashHeadTests.BlockWithPunishment();
        var pun = (Newtonsoft.Json.Linq.JObject)block["me"]!["pending"]![0]!;
        (pun["kind"], pun["watch"]) = ("video", new Newtonsoft.Json.Linq.JObject { ["kind"] = "ht", ["id"] = "123" });
        svc.ApplyBlock(block);
        var oldWeb = LeashPunishWindow.CreateWeb;
        var oldPlay = CoreAudio.PlayStoppableProvider;
        var oldArt = CoreModArt.AudioOverridePathProvider;
        var oldMuted = CoreAudio.IsOutputSuppressedProvider;
        var oldRules = LeashSound.Rules;
        var oldVolume = CoreSettings.Current.MasterVolume;
        var file = Path.GetTempFileName();
        var host = new LeashTaskHost();
        int played = 0, stopped = 0;
        try
        {
            LeashPunishWindow.CreateWeb = false;
            CoreSettings.Current.MasterVolume = 50;
            CoreAudio.IsOutputSuppressedProvider = () => false;
            CoreModArt.AudioOverridePathProvider = _ => file;
            CoreAudio.PlayStoppableProvider = (_, _, tag, _, _) => { Assert.Equal("leash-denied", tag); played++; return () => stopped++; };
            LeashSound.Rules = new LeashSfxRules();
            Assert.True(host.OpenWatch(new LeashWatch("ht", "123", null)));
            LeashPunishWindow.Current!.Close();
            Assert.Equal(1, played);
            // The gate is shared with UTC cues: a refusal on local time would let one through inside the gap.
            Assert.False(LeashSound.Rules.TryPlay(LeashCue.Denied, DateTime.UtcNow, true, false));
            Assert.NotNull(LeashPunishWindow.Current);
            PanicSurfaces.All.Single(x => x.Id == "leash-task").Stop(shell);
            Assert.Equal(1, stopped);
            Assert.Null(LeashPunishWindow.Current);
        }
        finally
        {
            LeashPunishWindow.CloseNow(); host.Dispose(); LeashSound.StopRefusal();
            (LeashPunishWindow.CreateWeb, CoreAudio.PlayStoppableProvider, CoreModArt.AudioOverridePathProvider, CoreAudio.IsOutputSuppressedProvider, LeashSound.Rules, CoreSettings.Current.MasterVolume) =
                (oldWeb, oldPlay, oldArt, oldMuted, oldRules, oldVolume);
            File.Delete(file);
        }
    });

    private static void StartFromTheGate(MainShellWindow shell, LauncherWindow launcher, FakeHost host, LeashTaskRunner runner)
    {
        LeashGateCardTests.PressTile(launcher);
        Assert.True(shell.LeashGate!.IsUp);
        LeashGateCardTests.Click(LeashGateCardTests.Find(shell, "leash-gate-go"));
        Assert.Equal(1, host.Shows);                    // Lines: the first card opened
        Assert.True(runner.IsRunning);
        Assert.Equal("p1", runner.RunningPid);
        Assert.False(shell.LeashGate.IsUp);             // WPF: the gate stands down while its task runs
    }
    [Fact]
    public void GateButton_StartsTheTask_AndFinishingItClearsTheGate() => Run((shell, launcher, svc, host, runner) =>
    {
        StartFromTheGate(shell, launcher, host, runner);
        host.Cards = 3;                                 // three cards typed (Lines x3)
        runner.Tick();
        var sw = Stopwatch.StartNew();                  // P56/P73: await the async completion, bounded by time
        while (svc.GateDue != null && sw.Elapsed < TimeSpan.FromSeconds(10)) Dispatcher.UIThread.RunJobs();
        Assert.Null(svc.GateDue);
        Assert.False(runner.IsRunning);
        Assert.False(MainShellWindow.LeashBlocksGames);
        shell.CheckLeashGate();
        Assert.False(shell.LeashGate!.IsUp);
    });
    /// <summary>WPF MainWindow.xaml.cs:1567: LeashOnPanicPress runs before the lock-card rung, so the panic key parks a
    /// Lines task and its card does not come back after LockCardRetry.</summary>
    [Fact]
    public void PanicKey_ParksTheTask_NoCardReturns_AndTheGateStandsBack() => Run((shell, launcher, svc, host, runner) =>
    {
        var oldSurfaces = PanicSurfaces.All;
        var s = CoreSettings.Current;
        var oldKey = s.PanicKeyEnabled;
        try
        {
            StartFromTheGate(shell, launcher, host, runner);
            LockCardWindow.ShowOnAllMonitors("obey", 1, strictMode: false, isTest: true);   // the press dismisses a real card
            (PanicSurfaces.All, s.PanicKeyEnabled) = (Array.Empty<PanicSurfaces.Surface>(), true);   // the key route's own call only
            shell.HandlePanicKeyPress(DateTime.Now);
            Now += LeashTaskRunner.LockCardRetry + TimeSpan.FromSeconds(1);
            runner.Tick();
            Assert.False(runner.IsRunning);
            Assert.Equal(1, host.Shows);                // no card reopened
            Assert.NotNull(svc.GateDue);                // still owed
            shell.CheckLeashGate();
            Assert.False(shell.LeashGate!.IsUp);        // standing back ten minutes
        }
        finally { LockCardWindow.ForceCloseAll(); (PanicSurfaces.All, s.PanicKeyEnabled) = (oldSurfaces, oldKey); }
    });

    /// <summary>WPF MainWindow.xaml.cs:932-937: Lockdown and its leash panic come before the capture branches (:951,
    /// :971), so a panic-key capture left waiting under Lockdown still lets the leash-only panic park the task.</summary>
    [Fact]
    public void PanicKey_UnderLockdown_WithCapturePending_StillRunsTheLeashPanic() => Run((shell, launcher, svc, host, runner) =>
    {
        var (oldSurfaces, oldLockdown, oldCapture) = (PanicSurfaces.All, LockdownService.Current, MainShellWindow.CapturingPanicKey);
        var lockdown = new LockdownService();
        try
        {
            StartFromTheGate(shell, launcher, host, runner);
            PanicSurfaces.All = Array.Empty<PanicSurfaces.Surface>();
            LockdownService.Current = lockdown;
            lockdown.Activate(TimeSpan.FromMinutes(30));
            MainShellWindow.CapturingPanicKey = true;
            shell.HandlePanicKeyPress(DateTime.Now);
            Assert.False(runner.IsRunning);             // PanicKeyLeashOnly parked the task
            Assert.NotNull(svc.GateDue);                // still owed
        }
        finally
        {
            LockCardWindow.ForceCloseAll();
            lockdown.Deactivate(); lockdown.Dispose();
            (PanicSurfaces.All, LockdownService.Current, MainShellWindow.CapturingPanicKey) = (oldSurfaces, oldLockdown, oldCapture);
        }
    });

    [Fact]
    public void BlinkStopParksLinesBeforeClosingCards() => Run((shell, launcher, svc, host, runner) =>
    {
        var previous = PanicSurfaces.All;
        try
        {
            StartFromTheGate(shell, launcher, host, runner);
            LockCardWindow.ShowOnAllMonitors("obey", 1, strictMode: false, isTest: true);
            PanicSurfaces.All = previous.Where(x => x.Id is "leash-task" or "lock-cards").ToArray();
            MainShellWindow.StopAllForRecalibration(shell);
            Now += LeashTaskRunner.LockCardRetry + TimeSpan.FromSeconds(1);
            runner.Tick();
            Assert.False(runner.IsRunning);
            Assert.Equal(1, host.Shows);
            Assert.NotNull(svc.GateDue);
            shell.CheckLeashGate();
            Assert.False(shell.LeashGate!.IsUp);
        }
        finally { LockCardWindow.ForceCloseAll(); PanicSurfaces.All = previous; }
    });

    /// <summary>The real LeashTaskHost: a pending video punishment opens LOCKED (refuses a close), a task watch does not;
    /// the page's 'leash-ended' / 'leash-error' reach the runner; the clock sample and local media lookups.</summary>
    [Fact]
    public void RealHost_CagesTheWatch_AndReportsEndAndFailure() => LeashGateCardTests.Run(punished: false, (shell, _, svc) =>
    {
        var block = LeashHeadTests.BlockWithPunishment();
        var pun = (Newtonsoft.Json.Linq.JObject)block["me"]!["pending"]![0]!;
        (pun["kind"], pun["watch"]) = ("video", new Newtonsoft.Json.Linq.JObject { ["kind"] = "ht", ["id"] = "123" });
        svc.ApplyBlock(block);
        var (oldWeb, motion, oldCut, oldKey) = (LeashPunishWindow.CreateWeb, CoreSettings.Current.MotionLevel, LeashPunishWindow.CutLeash, CoreSettings.Current.PanicKey);
        var host = new LeashTaskHost();
        var dir = Directory.CreateTempSubdirectory("leash-punish-").FullName;
        try
        {
            (LeashPunishWindow.CreateWeb, CoreSettings.Current.MotionLevel) = (false, ConditioningControlPanel.Models.MotionLevel.Off);
            int finished = 0, failed = 0;
            host.WatchFinished += _ => finished++;
            host.WatchFailed += _ => failed++;
            Assert.True(host.OpenWatch(new LeashWatch("ht", "123", null)));
            var w = LeashPunishWindow.Current!;
            Assert.True(w.Locked && host.WatchOpen && host.WatchCaged);
            w.Close();
            Dispatcher.UIThread.RunJobs();
            Assert.Same(w, LeashPunishWindow.Current);  // a punishment refuses a close
            w.OnMessage("\"leash-ended\"");
            w.OnMessage("leash-error");
            Dispatcher.UIThread.RunJobs();
            Assert.Equal((1, 1), (finished, failed));
            // Panic and Cut close a LOCKED window; a palette-closing Escape KEY does not (WPF MainWindow.Leash.cs:382).
            int cuts = 0;
            (LeashPunishWindow.CutLeash, CoreSettings.Current.PanicKey) = (() => cuts++, "Escape");
            SettingsPaletteWindow.Toggle(w);
            LeashTaskHost.OnPanicPress(shell, fromKey: true);
            Assert.True(SettingsPaletteWindow.IsOpen && ReferenceEquals(w, LeashPunishWindow.Current));
            SettingsPaletteWindow.CloseIfOpen(); Dispatcher.UIThread.RunJobs();
            LeashTaskHost.OnPanicPress(shell, fromKey: true);
            Assert.Null(LeashPunishWindow.Current);
            // Fix wave 2 #5: the voice panic (and the tray, the leash gate, a remote) is no Escape, so the palette
            // never holds it back, with the panic running or not (Lockdown's "red" is panicRuns: false).
            foreach (var panicRuns in new[] { true, false })
            {
                Assert.True(host.OpenWatch(new LeashWatch("ht", "123", null)) && LeashPunishWindow.Current!.Locked);
                SettingsPaletteWindow.Toggle(LeashPunishWindow.Current);
                Assert.True(SettingsPaletteWindow.IsOpen);
                LeashTaskHost.OnPanicPress(shell, panicRuns);
                Assert.Null(LeashPunishWindow.Current);
                SettingsPaletteWindow.CloseIfOpen(); Dispatcher.UIThread.RunJobs();
            }
            Assert.True(host.OpenWatch(new LeashWatch("ht", "123", null)) && LeashPunishWindow.Current!.Locked);
            LeashPunishWindow.Current.CutFromWindow();
            Assert.True(LeashPunishWindow.Current == null && cuts == 1);
            Assert.True(host.OpenWatch(new LeashWatch("ht", "456", null)));
            Assert.False(LeashPunishWindow.Current!.Locked);   // a task watch closes normally
            host.EndWatch();
            Assert.Null(LeashPunishWindow.Current);
            Assert.Equal(new LeashWatchSample(12.5, 300, true), LeashTaskHost.ParseSample("\"12.5,300\"", true));
            Assert.Null(LeashTaskHost.ParseSample("", true));
            File.WriteAllText(Path.Combine(dir, "a.json"), "{\"mediaSource\":\"v.mp4\"}");
            File.WriteAllText(Path.Combine(dir, "v.mp4"), "");
            File.WriteAllText(Path.Combine(dir, "b.json"), "{}");
            File.WriteAllText(Path.Combine(dir, "b.webm"), "");
            Assert.Equal(Path.Combine(dir, "v.mp4"), LeashTaskHost.LocalMediaFor(Path.Combine(dir, "a.json")));
            Assert.Equal(Path.Combine(dir, "b.webm"), LeashTaskHost.LocalMediaFor(Path.Combine(dir, "b.json")));
        }
        finally
        {
            host.Dispose();
            SettingsPaletteWindow.CloseIfOpen();
            (LeashPunishWindow.CreateWeb, CoreSettings.Current.MotionLevel, LeashPunishWindow.CutLeash, CoreSettings.Current.PanicKey) = (oldWeb, motion, oldCut, oldKey);
            Directory.Delete(dir, true);
        }
    });
    [Fact]
    public void CatalogueDeeperCompletionMatchesOnlyTheOpenWatch() => LeashGateCardTests.Run(false, (shell, _, svc) =>
    {
        var dir = Directory.CreateTempSubdirectory("leash-deeper-").FullName;
        var path = Path.Combine(dir, "watch.ccpenh.json");
        var other = Path.Combine(dir, "other.ccpenh.json");
        var enh = new Enhancement { MediaType = MediaTypes.Video, MediaSource = "https://www.tiktok.com/@a/video/1" };
        enh.Metadata.Name = "Watch";
        File.WriteAllText(path, EnhancementSerializer.Save(enh));
        File.WriteAllText(other, EnhancementSerializer.Save(enh));
        CoreSettings.Current.DeeperSubmissions[path] = new DeeperSubmissionRecord { CatalogueId = "watch-id" };
        var oldTimer = LeashTaskRunner.TimerFactory;
        LeashTaskRunner.TimerFactory = () => null;
        using var host = new LeashTaskHost();
        var runner = new LeashTaskRunner(host);
        var completed = 0;
        runner.Completed += _ => completed++;
        var now = DateTimeOffset.UtcNow;
        var watch = new LeashWatch("catalogue", "watch-id", null);
        var punishment = new Punishment("p", PunishKind.Video, 1, watch, new LeashPerson("u", "Holder", null), now, now.AddDays(1));
        var different = new EnhancementPlayerWindow(null, null);
        EnhancementPlayerWindow? player = null;
        try
        {
            Assert.True(runner.Start(punishment));
            player = shell.ShowOrActivateDeeperPlayer();
            player.LoadEnhancementFile(path); // headless lifetime has no MainWindow
            Assert.Equal(path, player.LoadedFilePath);
            different.Show();
            different.LoadEnhancementFile(other);
            different.NotifyPlaybackFinished();
            Assert.Equal(0, completed);
            host.EndWatch();
            player.NotifyPlaybackFinished();
            Assert.Equal(0, completed);
            runner.Cancel();
            Assert.True(runner.Start(punishment));
            player.NotifyPlaybackFinished();
            Assert.Equal(1, completed);
            Assert.False(runner.IsRunning);
        }
        finally
        {
            runner.Cancel();
            different.Close();
            player?.Close();
            CoreSettings.Current.DeeperSubmissions.Remove(path);
            LeashTaskRunner.TimerFactory = oldTimer;
            Directory.Delete(dir, true);
        }
    });

    [Fact]
    public void CatalogueWatchFinishesWhenThePlayerAlreadyFinishedThatEntry() => LeashGateCardTests.Run(false, (shell, _, _) =>
    {
        var dir = Directory.CreateTempSubdirectory("leash-deeper-again-").FullName;
        var path = Path.Combine(dir, "watch.ccpenh.json");
        var enh = new Enhancement { MediaType = MediaTypes.Video, MediaSource = "https://www.tiktok.com/@a/video/1" };
        enh.Metadata.Name = "Watch";
        File.WriteAllText(path, EnhancementSerializer.Save(enh));
        CoreSettings.Current.DeeperSubmissions[path] = new DeeperSubmissionRecord { CatalogueId = "watch-id" };
        var (oldTimer, oldShell) = (LeashTaskRunner.TimerFactory, LeashTaskHost.Shell);
        LeashTaskRunner.TimerFactory = () => null;
        LeashTaskHost.Shell = () => shell;
        using var host = new LeashTaskHost();
        var runner = new LeashTaskRunner(host);
        var completed = 0;
        runner.Completed += _ => completed++;
        var now = DateTimeOffset.UtcNow;
        var punishment = new Punishment("p", PunishKind.Video, 1, new LeashWatch("catalogue", "watch-id", null),
            new LeashPerson("u", "Holder", null), now, now.AddDays(1));
        var flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        var navigated = typeof(EnhancementPlayerWindow).GetField("_videoNavigated", flags)!;
        var poll = typeof(EnhancementPlayerWindow).GetMethod("PollVideoTimeAsync", flags)!;
        var value = "99.9|100|0";
        EnhancementPlayerWindow? player = null;
        void PlayToTheEnd()
        {
            navigated.SetValue(player, true);
            var task = (System.Threading.Tasks.Task)poll.Invoke(player, null)!;
            Dispatcher.UIThread.RunJobs();
            Assert.True(task.IsCompleted);
        }
        try
        {
            // The user already played X to the end in Deeper; the window is still open.
            player = shell.ShowOrActivateDeeperPlayer();
            global::Avalonia.Controls.ControlExtensions.FindControl<ConditioningControlPanel.Avalonia.Views.Controls.WebHost>(player, "VideoBrowser")!.ScriptInvoker =
                _ => System.Threading.Tasks.Task.FromResult<string?>(value);
            player.LoadEnhancementFile(path);
            PlayToTheEnd();
            // Then the holder assigns X: WPF AppLeashTaskHost.cs:211 reloads it, so its end counts again.
            Assert.True(runner.Start(punishment));
            Assert.Same(player, shell.ShowOrActivateDeeperPlayer());
            Assert.Equal(path, player.LoadedFilePath);
            Assert.Equal(0, completed);
            PlayToTheEnd();
            Assert.Equal(1, completed);
            Assert.False(runner.IsRunning);
        }
        finally
        {
            runner.Cancel();
            player?.Close();
            CoreSettings.Current.DeeperSubmissions.Remove(path);
            (LeashTaskRunner.TimerFactory, LeashTaskHost.Shell) = (oldTimer, oldShell);
            Directory.Delete(dir, true);
        }
    });
}
