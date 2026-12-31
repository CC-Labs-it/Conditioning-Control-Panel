using System;
using Avalonia.Threading;
using ConditioningControlPanel.Helpers;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services.Safety;

namespace ConditioningControlPanel.Avalonia.Views.Windows;

public partial class MainShellWindow
{
    internal readonly SchedulerRun Scheduler = new();
    internal Func<DateTime> SchedulerNow = () => DateTime.Now;
    private DispatcherTimer? _schedulerTimer;
    private IDisposable? _schedulerGrace;

    // WPF MainWindow.xaml.cs:606-627. Desktop startup only, never renders or tests.
    internal void StartSchedulerClock()
    {
        if (_schedulerGrace != null || _schedulerTimer != null) return;
        Scheduler.LoadPanicHold();
        _schedulerGrace = DispatcherTimer.RunOnce(() =>
        {
            _schedulerTimer = new DispatcherTimer { Interval = SchedulerRun.PollInterval };
            _schedulerTimer.Tick += (_, _) => TickEngineScheduler();
            _schedulerTimer.Start();
            // A panic during the grace period must win over this delayed start too.
            if (!PanicAftermath.HoldsEngineRestart)
                ApplySchedulerAction(Scheduler.CheckOnStartup(CoreSettings.Current, SchedulerNow()));
        }, SchedulerRun.GracePeriod);
        Closed += (_, _) => { _schedulerGrace?.Dispose(); _schedulerTimer?.Stop(); };
    }

    internal void TickEngineScheduler()
    {
        // Keep processing window exits during the hold, but never arm an automatic start.
        if (PanicAftermath.HoldsEngineRestart)
            Scheduler.NoteManualStop(CoreSettings.Current, SchedulerNow());
        ApplySchedulerAction(Scheduler.Tick(CoreSettings.Current, SchedulerNow(), CoreEngine.IsRunning));
    }

    private void ApplySchedulerAction(SchedulerRun.Action action)
    {
        // WPF MainWindow.StartStop.cs:795-874, with the base's indefinite panic hold retained.
        if (action == SchedulerRun.Action.Start && !PanicAftermath.HoldsEngineRestart)
        {
            // WPF :824/:864 MinimizeToTray() then ShowNotification: the one-time "minimized to tray" notice first.
            if (Tray != null && TrayHostPresent()) { if (IsVisible) _hiddenToTray = true; Hide(); HideAvatarTube(); NotifyFirstMinimize(); }
            // WPF's icon is always up here (it just minimised); with no tray host to hide behind, the notice still shows.
            Platform.OsNotifications.Show(Loc.Get("scheduler_started_title"), Loc.Get("scheduler_started_body"));
            if (!CoreEngine.IsRunning) StartEngine(systemInitiated: false);   // WPF :789/:807 StartEngine() defaults to false: Relapse check + empty-library notice run
        }
        else if (action == SchedulerRun.Action.Stop)
        {
            StopEngineKeepingSession();   // WPF :878 StopEngine(): a session it ran keeps counting and completes
            ShowTrayBalloon(Loc.Get("scheduler_ended_title"), Loc.Get("scheduler_ended_body"));   // WPF :880, under its icon rule
        }
    }
}
