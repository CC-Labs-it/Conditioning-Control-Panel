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

}
