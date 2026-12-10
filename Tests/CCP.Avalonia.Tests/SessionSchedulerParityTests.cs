using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Helpers;
using ConditioningControlPanel.Avalonia.Views.Dialogs;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Helpers;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Deeper;
using ConditioningControlPanel.Services.Safety;
using Xunit;
using AvApp = global::ConditioningControlPanel.Avalonia.App;

namespace CCP.Avalonia.Tests;

/// <summary>Sessions against the Scheduler and the START button, as WPF 7.4.5 runs them (audit c12):
/// the scheduler's window end stops the engine and leaves the session counting (StartStop.cs:871-881);
/// a session started from the list with the engine off goes through BtnStart_Click (Presets.cs:1636-1639);
/// only that START clears the scheduler's manual-stop memory (StartStop.cs:111); and every early stop of
/// a session arms Relapse (SessionEngine.cs:481-492).</summary>
public sealed class SessionSchedulerParityTests
{
    private static readonly DateTime InWindow = new(2026, 10, 26, 17, 0, 0);   // a Monday, inside 16:00-22:00

    private static void EnsureApp()
    {
        if (Application.Current is null)
            global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp()
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
    }

    private static void QuietEffects(AppSettings s)
    {
        s.FlashEnabled = s.SubliminalEnabled = s.BubblesEnabled = s.BouncingTextEnabled = false;
        s.LockCardEnabled = s.PopQuizEnabled = s.MindWipeEnabled = s.MandatoryVideosEnabled = s.BubbleCountEnabled = false;
        s.PanicKeyEnabled = false;
        s.SchedulerEnabled = s.SchedulerMonday = true;
        s.SchedulerStartTime = "16:00";
        s.SchedulerEndTime = "22:00";
    }

    [Fact]
    public Task SchedulerWindowEndStopsTheEngineAndTheSessionCompletesOnItsOwnClock() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        EnsureApp();
        var service = new SettingsService();
        CoreSettings.ServiceProvider = () => service;
        QuietEffects(service.Current);
        var shell = new MainShellWindow();
        var runner = AvApp.Sessions = new SessionRunner(new SessionLogService());
        var paused = 0;
        bool? completed = null;
        runner.Paused += _ => paused++;
        runner.Stopped += (_, done) => completed = done;
        try
        {
            shell.Show();
            CoreEngine.StoppedHook = shell.OnEngineStopped;
            shell.SchedulerNow = () => InWindow;
            var session = new Session { Id = "scheduled", Name = "Scheduled", DurationMinutes = 1, BonusXP = 100 };
            shell.StartSession(session);
            Assert.True(runner.IsRunning && CoreEngine.IsRunning);

            var apply = typeof(MainShellWindow).GetMethod("ApplySchedulerAction", BindingFlags.Instance | BindingFlags.NonPublic)!;
            apply.Invoke(shell, new object[] { SchedulerRun.Action.Stop });

            // WPF StopEngineCore never touches the session engine: the effects stop, the session keeps counting.
            Assert.False(CoreEngine.IsRunning);
            Assert.True(runner.IsRunning);
            Assert.False(runner.IsPaused);
            Assert.Equal(0, runner.PauseCount);
            Assert.Equal(0, paused);

            runner.Tick(TimeSpan.FromSeconds(61));   // its own clock reaches the end: completed, XP paid
            Assert.False(runner.IsRunning);
            Assert.True(completed);
        }
        finally
        {
            foreach (var w in shell.OwnedWindows.ToArray()) w.Close();
            runner.Stop();
            CoreEngine.StoppedHook = null;
            CoreEngine.Stop();
            AvApp.Sessions = null;
            CoreSession.IsSessionRunningProvider = null;
            shell.Close();
            CoreSettings.ServiceProvider = null;
        }
        return Task.CompletedTask;
    });

    [Fact]
    public Task AListStartWithTheEngineOffIsTheStartButton() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        EnsureApp();
        var service = new SettingsService();
        CoreSettings.ServiceProvider = () => service;
        var s = service.Current;
        QuietEffects(s);
        (s.MotionLevel, s.PerformanceMode) = (MotionLevel.Full, false);
        // The player's own video switch is what WPF's prompt reads (StartEngine runs before the session applies).
        (s.MandatoryVideosEnabled, s.SkipMandatoryVideoEnhanceNudge, s.VideoEnhanceIfPossible) = (true, false, false);
        var oldTime = BeatLoop.Time;
        BeatLoop.Time = new SteppedTime();
        var (shown, scan, dialog, queue) = (MainShellWindow.VideoEnhanceNudgeShown, MainShellWindow.VideoEnhanceScan,
            MainShellWindow.VideoEnhanceNudgeDialog, MainShellWindow.QueueVideoNudge);
        var asked = 0;
        var shell = new MainShellWindow();
        var runner = AvApp.Sessions = new SessionRunner(new SessionLogService());
        try
        {
            MainShellWindow.VideoEnhanceNudgeShown = false;
            MainShellWindow.VideoEnhanceScan = _ => new MandatoryVideoEnhancementScanner.ScanResult(true, false);
            MainShellWindow.QueueVideoNudge = (_, _, show) => show();
            MainShellWindow.VideoEnhanceNudgeDialog = (_, _, _) => { asked++; return Task.FromResult((false, false)); };
            shell.Show();
            Dispatcher.UIThread.RunJobs();
            CoreEngine.StoppedHook = shell.OnEngineStopped;
            shell.SchedulerNow = () => InWindow;
            shell.Scheduler.NoteManualStop(s, InWindow);
            PanicAftermath.ArmQuiet();
            Assert.True(shell.Scheduler.ManuallyStoppedDuringSchedule && PanicAftermath.HoldsEngineRestart);

            var session = new Session { Id = "from_list", Name = "From the list", IsAvailable = true, DurationMinutes = 30 };
            shell.BtnStartSession_Click(session);
            var confirm = Assert.Single(shell.OwnedWindows.OfType<MessageDialog>());
            confirm.FindControl<Button>("BtnOk")!.RaiseEvent(new global::Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            await Task.Yield();
            Dispatcher.UIThread.RunJobs();

            Assert.True(runner.IsRunning && CoreEngine.IsRunning);
            Assert.True(shell.StartIgniting);                                  // WPF StartStop.cs:40
            Assert.False(shell.Scheduler.ManuallyStoppedDuringSchedule);       // :111
            Assert.False(PanicAftermath.HoldsEngineRestart);                   // :129 EndQuiet
            for (int i = 0; i < 100 && asked == 0; i++) { await Task.Delay(20); Dispatcher.UIThread.RunJobs(); }
            Assert.Equal(1, asked);                                            // :444, once per launch
        }
        finally
        {
            foreach (var w in shell.OwnedWindows.ToArray()) w.Close();
            runner.Stop();
            CoreEngine.StoppedHook = null;
            CoreEngine.Stop();
            AvApp.Sessions = null;
            CoreSession.IsSessionRunningProvider = null;
            PanicAftermath.EndQuiet();
            (MainShellWindow.VideoEnhanceNudgeShown, MainShellWindow.VideoEnhanceScan,
                MainShellWindow.VideoEnhanceNudgeDialog, MainShellWindow.QueueVideoNudge) = (shown, scan, dialog, queue);
            shell.Close();
            Dispatcher.UIThread.RunJobs();
            BeatLoop.Time = oldTime;
            CoreSettings.ServiceProvider = null;
        }
    });

    /// <summary>WPF's leash punishment goes through StartSessionFromRemote, which calls StartEngine()
    /// (RemoteControl.cs:1319), whose prompt runs for every start that is not a system one (StartStop.cs:444):
    /// a leash start (the direct StartSession, LeashTaskHost.cs:156) asks too. The prompt's own gates still
    /// refuse while a controller is connected or Lockdown runs (DeeperTab.cs:385-386, VideoEnhanceNudge.cs:33).</summary>
    [Fact]
    public Task ALeashStartWithTheEngineOffAsksAboutEnhancedVideosToo() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        EnsureApp();
        var service = new SettingsService();
        CoreSettings.ServiceProvider = () => service;
        var s = service.Current;
        QuietEffects(s);
        (s.MandatoryVideosEnabled, s.SkipMandatoryVideoEnhanceNudge, s.VideoEnhanceIfPossible) = (true, false, false);
        var (shown, scan, dialog, queue) = (MainShellWindow.VideoEnhanceNudgeShown, MainShellWindow.VideoEnhanceScan,
            MainShellWindow.VideoEnhanceNudgeDialog, MainShellWindow.QueueVideoNudge);
        var asked = 0;
        var shell = new MainShellWindow();
        var runner = AvApp.Sessions = new SessionRunner(new SessionLogService());
        try
        {
            MainShellWindow.VideoEnhanceNudgeShown = false;
            MainShellWindow.VideoEnhanceScan = _ => new MandatoryVideoEnhancementScanner.ScanResult(true, false);
            MainShellWindow.QueueVideoNudge = (_, _, show) => show();
            MainShellWindow.VideoEnhanceNudgeDialog = (_, _, _) => { asked++; return Task.FromResult((false, false)); };
            shell.Show();
            CoreEngine.StoppedHook = shell.OnEngineStopped;
            shell.SchedulerNow = () => InWindow;
            shell.StartSession(new Session { Id = "leash", Name = "Leash", DurationMinutes = 30 });
            Dispatcher.UIThread.RunJobs();
            Assert.True(runner.IsRunning && CoreEngine.IsRunning);
            for (int i = 0; i < 100 && asked == 0; i++) { await Task.Delay(20); Dispatcher.UIThread.RunJobs(); }
            Assert.Equal(1, asked);
        }
        finally
        {
            foreach (var w in shell.OwnedWindows.ToArray()) w.Close();
            runner.Stop();
            CoreEngine.StoppedHook = null;
            CoreEngine.Stop();
            AvApp.Sessions = null;
            CoreSession.IsSessionRunningProvider = null;
            (MainShellWindow.VideoEnhanceNudgeShown, MainShellWindow.VideoEnhanceScan,
                MainShellWindow.VideoEnhanceNudgeDialog, MainShellWindow.QueueVideoNudge) = (shown, scan, dialog, queue);
            shell.Close();
            Dispatcher.UIThread.RunJobs();
            CoreSettings.ServiceProvider = null;
        }
    });

    /// <summary>WPF AppLeashTaskHost.StartSession (AppLeashTaskHost.cs:118-128) is StartSessionFromRemote, which marks
    /// the run controller-owned (MainWindow.RemoteControl.cs:1331): IsSessionRemoteStarted reads true, so a remote
    /// teardown ends it like any remote start (audit e3 E3-2).</summary>
    [Fact]
    public void ALeashSessionStartsAsARemoteStartedSession() => AvaloniaTestDispatcher.Run(() =>
    {
        EnsureApp();
        var service = new SettingsService();
        CoreSettings.ServiceProvider = () => service;
        QuietEffects(service.Current);
        service.Current.MandatoryVideosEnabled = false;
        var shell = new MainShellWindow();
        var runner = AvApp.Sessions = new SessionRunner(new SessionLogService());
        var seam = ConditioningControlPanel.Avalonia.Platform.LeashTaskHost.Shell;
        var host = new ConditioningControlPanel.Avalonia.Platform.LeashTaskHost();
        try
        {
            shell.Show();
            CoreEngine.StoppedHook = shell.OnEngineStopped;
            shell.SchedulerNow = () => InWindow;
            ConditioningControlPanel.Avalonia.Platform.LeashTaskHost.Shell = () => shell;
            Assert.True(host.StartSession(ConditioningControlPanel.Services.Leash.PunishKind.Pink, 5));
            Dispatcher.UIThread.RunJobs();
            Assert.True(runner.IsRunning);
            Assert.StartsWith("leash_", runner.CurrentSession?.Id);
            Assert.True(shell.IsSessionRemoteStarted);
            // A second start while that one runs is refused, as WPF's SessionRunning check.
            Assert.False(host.StartSession(ConditioningControlPanel.Services.Leash.PunishKind.Pink, 5));
        }
        finally
        {
            ConditioningControlPanel.Avalonia.Platform.LeashTaskHost.Shell = seam;
            host.Dispose();
            foreach (var w in shell.OwnedWindows.ToArray()) w.Close();
            runner.Stop();
            CoreEngine.StoppedHook = null;
            CoreEngine.Stop();
            AvApp.Sessions = null;
            CoreSession.IsSessionRunningProvider = null;
            shell.Close();
            Dispatcher.UIThread.RunJobs();
            CoreSettings.ServiceProvider = null;
        }
    });

    [Fact]
    public Task OnlyTheStartPressClearsTheSchedulersManualStop() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        EnsureApp();
        var service = new SettingsService();
        CoreSettings.ServiceProvider = () => service;
        var s = service.Current;
        QuietEffects(s);
        var shell = new MainShellWindow();
        try
        {
            shell.Show();
            CoreEngine.StoppedHook = shell.OnEngineStopped;
            shell.SchedulerNow = () => InWindow;
            shell.Scheduler.NoteManualStop(s, InWindow);

            // WPF MenuStartNormal_Click (:159) and RandomizeAndStart (:174) go straight to StartEngineFromUser.
            shell.Named<MenuItem>("MenuStartNormal")!.RaiseEvent(new global::Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
            Assert.True(CoreEngine.IsRunning);
            Assert.True(shell.Scheduler.ManuallyStoppedDuringSchedule);
            MainShellWindow.StopEngine();
            shell.RandomizeAndStart(new Random(1));
            Assert.True(CoreEngine.IsRunning);
            Assert.True(shell.Scheduler.ManuallyStoppedDuringSchedule);
            MainShellWindow.StopEngine();
            QuietEffects(s);

            // WPF BtnStart_Click's start branch (:110-111).
            shell.Named<Button>("BtnStart")!.RaiseEvent(new global::Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Assert.True(CoreEngine.IsRunning);
            Assert.False(shell.Scheduler.ManuallyStoppedDuringSchedule);
        }
        finally
        {
            CoreEngine.StoppedHook = null;
            CoreEngine.Stop();
            shell.Close();
            CoreSettings.ServiceProvider = null;
        }
        return Task.CompletedTask;
    });

    /// <summary>WPF SessionLock.ApplyLockToolTip: the locked (disabled) control shows its reason, and the
    /// unlock hands back the old tip and the default disabled-tip behaviour.</summary>
    [Fact]
    public void ALockedControlShowsItsReasonWhileDisabled() => AvaloniaTestDispatcher.Run(() =>
    {
        EnsureApp();
        var button = new Button();
        ToolTip.SetTip(button, "own tip");
        ConditioningControlPanel.Avalonia.Views.Features.SessionLock.ApplyLockToolTip(button, true, "the session owns this");
        Assert.Equal("the session owns this", ToolTip.GetTip(button));
        Assert.True(ToolTip.GetShowOnDisabled(button));
        ConditioningControlPanel.Avalonia.Views.Features.SessionLock.ApplyLockToolTip(button, false, null);
        Assert.Equal("own tip", ToolTip.GetTip(button));
        Assert.False(ToolTip.GetShowOnDisabled(button));
    });

    [Theory]
    [InlineData(false, false, true)]
    [InlineData(false, true, true)]
    [InlineData(true, false, false)]
    public void EveryEarlyStopArmsRelapse(bool completed, bool suppressAbandon, bool armed)
    {
        var dir = Path.Combine(Path.GetTempPath(), "ccp-y17-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var oldAchievements = AvApp.Achievements;
        var engine = new AchievementEngine(new AchievementStore(Path.Combine(dir, "achievements.json"))) { SuppressPopups = true };
        var runner = new SessionRunner(new SessionLogService());
        try
        {
            AvApp.Achievements = engine;
            AvApp.WireQuestRewards(runner);
            engine.Progress.LastPanicPressTime = null;
            runner.Start(new Session { Id = "relapse", Name = "Relapse", DurationMinutes = 30 });
            // A remote stop, a program withdraw (suppressed abandon), a leash stop or exit: WPF arms them all.
            runner.Stop(completed, suppressAbandonTracking: suppressAbandon);
            Assert.Equal(armed, engine.Progress.LastPanicPressTime != null);
        }
        finally
        {
            runner.Stop();
            CoreEngine.Stop();
            AvApp.Achievements = oldAchievements;
            CoreSession.IsSessionRunningProvider = null;
            try { Directory.Delete(dir, true); } catch { }
        }
    }
}
