using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Dialogs;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using ConditioningControlPanel.Avalonia.Views.Tabs;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Models.Program;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Program;
using Xunit;
using AvApp = ConditioningControlPanel.Avalonia.App;

namespace CCP.Avalonia.Tests;

/// <summary>
/// Audit c36 (lane y45): the Programs tab against WPF 7.4.5 on a head where nothing is missing (Windows: the key
/// hook runs, rituals are on). Items 1, 2/4/5/7, 6 and 8.
/// </summary>
public sealed class ProgramsWpfParityC36Tests
{
    private static void EnsureAvalonia()
    {
        if (Application.Current is null)
            AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>()
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
    }

    private static Color Resource(string key) =>
        Application.Current!.TryGetResource(key, Application.Current.ActualThemeVariant, out var v) && v is ISolidColorBrush b
            ? b.Color : throw new Xunit.Sdk.XunitException("no " + key);

    /// <summary>#1 WPF MainWindow.ProgramsTab.cs:557-560, 588-589: the tier chip is theme pink on the pink tint for
    /// premium, theme muted on the surface for free (never a mint tint).</summary>
    [Fact]
    public void TierChipsWearWpfsThemeBrushes() => AvaloniaTestDispatcher.Run(() =>
    {
        EnsureAvalonia();
        var rows = MainShellWindow.BuildProgramBrowseItems(BuiltInPrograms.All());
        var free = rows.First(r => r.Definition.Tier == ProgramTier.Free);
        var premium = rows.First(r => r.Definition.Tier == ProgramTier.Premium);
        Assert.Equal(Resource("TextMutedBrush"), ((ISolidColorBrush)free.TierBrush).Color);
        Assert.Equal(Resource("SurfaceBgBrush"), ((ISolidColorBrush)free.TierBackground).Color);
        Assert.Equal(Resource("PinkBrush"), ((ISolidColorBrush)premium.TierBrush).Color);
        Assert.Equal(Resource("TransparentPinkBrush"), ((ISolidColorBrush)premium.TierBackground).Color);
        Assert.Equal(Color.Parse("#FFA7A7C1"), ((ISolidColorBrush)free.TierBrush).Color);
        Assert.Equal(Color.Parse("#30FF69B4"), ((ISolidColorBrush)premium.TierBackground).Color);
    });

    /// <summary>#2, #4, #5, #7 (decisions programs-signals, 3a, 3b): with a key source and rituals on, as on Windows,
    /// no built-in card names a missing feature, a lapsed run's Restart is never greyed, the ritual picker is offered,
    /// and neither run note shows; the read-only note never shows on Windows, where WPF greys and says nothing.</summary>
    [Fact]
    public void OnAHeadWithNothingMissingNoCapabilityGateShowsOrRefuses() => AvaloniaTestDispatcher.Run(() =>
    {
        EnsureAvalonia();
        var (oldKeyword, oldTask) = (ProgramCapabilities.KeywordInputAvailable, CoreProgram.TaskAvailableProvider);
        try
        {
            ProgramCapabilities.KeywordInputAvailable = () => true;   // the Windows hook is listening
            CoreProgram.TaskAvailableProvider = ProgramCapabilities.IsAvailable;
            Assert.True(ProgramCapabilities.RitualsAvailable);   // #5: the picker gate is open
            foreach (var p in BuiltInPrograms.All())
                Assert.Null(ProgramService.UnavailableReason(p, CoreProgram.IsTaskAvailable));
            foreach (var row in MainShellWindow.BuildProgramBrowseItems(BuiltInPrograms.All()))
                Assert.True(row.ReasonText == null || row.ReasonText == Loc.Get("programs_locked_hint")
                            || row.ReasonText == Loc.Get("programs_unavailable"), row.ProgramId + ": " + row.ReasonText);

            foreach (var id in new[] { "kept", "firmware_install" })   // the keyword programs, the ones Linux refuses
            {
                WithRun(id, ProgramEnrollmentState.Lapsed, readOnly: false, DateTime.Today, (tab, _) =>
                {
                    var restart = tab.FindControl<Button>("BtnProgramRestart")!;
                    Assert.True(restart.IsEnabled, id);
                    Assert.Null(ToolTip.GetTip(restart));
                });
                WithRun(id, ProgramEnrollmentState.Active, readOnly: false, DateTime.Today, (tab, _) =>
                {
                    Assert.False(tab.FindControl<Border>("RunUnavailableNote")!.IsVisible, id);
                    Assert.False(tab.FindControl<Border>("RunReadOnlyNote")!.IsVisible, id);
                });
            }
            WithRun("first_week", ProgramEnrollmentState.Active, readOnly: true, DateTime.Today, (tab, _) =>
                Assert.Equal(!OperatingSystem.IsWindows(), tab.FindControl<Border>("RunReadOnlyNote")!.IsVisible));
        }
        finally { (ProgramCapabilities.KeywordInputAvailable, CoreProgram.TaskAvailableProvider) = (oldKeyword, oldTask); }
    });

    /// <summary>#6: a paused run past the day boundary reads as WPF reads it (MainWindow.ProgramsTab.cs:823, 789,
    /// 1342-1364): "today", the pip "Day N - today", and the paused closes line. "Last saved" stays only where this
    /// head can never roll the day (decisions programs-run-1, 3a), the read-only case ProgramsRunViewTests pins.</summary>
    [Fact]
    public void APausedRunPastTheBoundaryIsTodayAsOnWpf() => AvaloniaTestDispatcher.Run(() =>
    {
        EnsureAvalonia();
        var savedDay = DateTime.Today.AddDays(-3);
        WithRun("first_week", ProgramEnrollmentState.Paused, readOnly: false, savedDay, (tab, _) =>
        {
            Assert.Equal(Loc.Get("programs_today_header"), tab.FindControl<TextBlock>("TxtTodayHeader")!.Text);
            var closes = tab.FindControl<TextBlock>("TxtTodayCloses")!;
            Assert.True(closes.IsVisible);
            Assert.Equal(Loc.Get("programs_closes_paused"), closes.Text);
            var pip = tab.FindControl<ItemsControl>("ProgramDayStrip")!.ItemsSource!.Cast<ProgramDayPip>().Single(p => p.IsCurrent);
            Assert.StartsWith(Loc.GetF("programs_pip_today", pip.DayIndex), pip.Tip);
        });
    });

    /// <summary>#8 WPF StartProgramSession (MainWindow.ProgramsTab.cs:2200-2232): with the engine off a program start
    /// stops the pink filter and spiral, and a start that throws says programs_session_start_failed.</summary>
    [Fact]
    public Task AProgramStartStopsThePinkFilterAndSaysWhenItFails() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        EnsureAvalonia();
        var dir = Directory.CreateTempSubdirectory("ccp-programs-c36-").FullName;
        var (oldPrograms, oldSessions, oldTask) = (AvApp.Programs, AvApp.Sessions, CoreProgram.TaskAvailableProvider);
        var settings = CoreSettings.Current;
        var (seenTab, seenIntro) = (settings.HasSeenProgramsTab, settings.HasSeenProgramsIntro);
        settings.HasSeenProgramsTab = settings.HasSeenProgramsIntro = true;
        MainShellWindow? shell = null;
        try
        {
            CoreProgram.TaskAvailableProvider = ProgramCapabilities.IsAvailable;
            var svc = AvApp.Programs = new ProgramService(Path.Combine(dir, "programs.json"), readOnly: false);
            Assert.NotNull(svc.Enroll(svc.GetProgram("first_week")!));
            var runner = AvApp.Sessions = new SessionRunner(new SessionLogService());
            shell = new MainShellWindow();
            shell.Show();
            Dispatcher.UIThread.RunJobs();

            var stops = PinkFilterOverlay.AiStopGeneration;
            await shell.StartProgramSessionAsync();
            Dispatcher.UIThread.RunJobs();
            Assert.True(runner.IsRunning);
            Assert.True(PinkFilterOverlay.AiStopGeneration > stops);   // WPF :2218 App.Overlay?.StopPinkFilter()
            runner.Stop(completed: false);
            Dispatcher.UIThread.RunJobs();
            foreach (var w in shell.OwnedWindows.ToList()) w.Close();
            Dispatcher.UIThread.RunJobs();

            shell.ProgramStartProbe = _ => throw new InvalidOperationException("test start failure");
            await shell.StartProgramSessionAsync();
            MessageDialog? dialog = null;
            for (var i = 0; i < 250 && dialog == null; i++)
            {
                Dispatcher.UIThread.RunJobs();
                dialog = shell.OwnedWindows.OfType<MessageDialog>().FirstOrDefault();
                if (dialog == null) await Task.Yield();
            }
            Assert.NotNull(dialog);
            Assert.Equal(Loc.Get("title_error"), dialog!.FindControl<TextBlock>("TxtTitle")!.Text);
            Assert.Equal(Loc.Get("programs_session_start_failed"), dialog.FindControl<TextBlock>("TxtMessage")!.Text);
        }
        finally
        {
            if (shell != null) { shell.ProgramStartProbe = null; foreach (var w in shell.OwnedWindows.ToList()) w.Close(); shell.Close(); }
            Dispatcher.UIThread.RunJobs();
            AvApp.Sessions?.Stop();
            AvApp.Programs?.Dispose();
            (AvApp.Programs, AvApp.Sessions, CoreProgram.TaskAvailableProvider) = (oldPrograms, oldSessions, oldTask);
            (settings.HasSeenProgramsTab, settings.HasSeenProgramsIntro) = (seenTab, seenIntro);
            CoreSession.IsSessionRunningProvider = null;
            Directory.Delete(dir, true);
        }
    });

    /// <summary>A shell on the Programs tab over a saved run of <paramref name="programId"/> on day 2.</summary>
    private static void WithRun(string programId, ProgramEnrollmentState state, bool readOnly, DateTime savedDay,
        Action<ProgramsTabView, ProgramService> check)
    {
        var program = BuiltInPrograms.All().First(p => p.Id == programId);
        var saved = new ProgramState
        {
            Active = new ProgramEnrollment
            {
                ProgramId = program.Id, StartedAt = savedDay.AddDays(-1).AddHours(21), CurrentDay = 2,
                CurrentDayDate = savedDay, State = state, DaysOffRemaining = 1,
                PausedAt = state == ProgramEnrollmentState.Paused ? savedDay.AddHours(12) : null,
            }
        };
        saved.Active.GetOrCreateRecord(1, savedDay.AddDays(-1)).DayCompleted = true;
        saved.Active.GetOrCreateRecord(2, savedDay);
        var dir = Directory.CreateTempSubdirectory("ccp-programs-c36-run-").FullName;
        var path = Path.Combine(dir, "programs.json");
        File.WriteAllText(path, JsonSerializer.Serialize(saved, new JsonSerializerOptions { WriteIndented = true }));
        var (oldPrograms, oldPremium, oldProgramPremium) = (AvApp.Programs, CoreEntitlement.HasPremiumProvider, CoreProgram.HasPremiumProvider);
        var settings = CoreSettings.Current;
        var (seenTab, seenIntro) = (settings.HasSeenProgramsTab, settings.HasSeenProgramsIntro);
        settings.HasSeenProgramsTab = settings.HasSeenProgramsIntro = true;
        MainShellWindow? shell = null;
        try
        {
            CoreEntitlement.HasPremiumProvider = () => true;
            CoreProgram.HasPremiumProvider = () => true;
            var svc = AvApp.Programs = new ProgramService(path, readOnly);
            shell = new MainShellWindow();
            shell.Show();
            shell.ShowTab("programs");
            Dispatcher.UIThread.RunJobs();
            check(shell.Named<ProgramsTabView>("ProgramsTab")!, svc);
        }
        finally
        {
            shell?.Close();
            Dispatcher.UIThread.RunJobs();
            AvApp.Programs?.Dispose();
            (AvApp.Programs, CoreEntitlement.HasPremiumProvider, CoreProgram.HasPremiumProvider) = (oldPrograms, oldPremium, oldProgramPremium);
            (settings.HasSeenProgramsTab, settings.HasSeenProgramsIntro) = (seenTab, seenIntro);
            Directory.Delete(dir, true);
        }
    }
}
