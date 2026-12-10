using System;
using System.IO;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Headless;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Tabs;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services.Safety;
using Xunit;
using AvApp = global::ConditioningControlPanel.Avalonia.App;

namespace CCP.Avalonia.Tests;

public class LockdownDoseEngineTests
{
    private static void EnsureApp()
    {
        if (Application.Current is null)
            AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>()
                .WithInterFont().With(AppFonts.Options()).ConfigureFonts(AppFonts.Register)
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
    }

    [Fact]
    public async Task ActivationStartsAnEnabledDoseAndGivesTheEngineBack()
    {
        await AvaloniaTestDispatcher.RunAsync(async () =>
        {
            EnsureApp();
            var s = CoreSettings.Current;
            s.LockdownDoseKeeperEnabled = true;
            s.FlashEnabled = true;
            var count = s.TotalSessions;
            var ld = LockdownService.Current = new LockdownService();
            var shell = new MainShellWindow();
            shell.Show();
            try
            {
                Assert.Contains("picks features for you", LockdownTabView.LockdownWarning(20, s, false));
                // Isolate the real kickoff: countdown ticks can otherwise restart the engine after
                // four ticks and mask a broken kickoff while this test waits on a busy dispatcher.
                var countdown = typeof(LockdownService).GetField("CountdownTick",
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                Assert.NotNull(countdown);
                countdown.SetValue(ld, null);
                ld.Activate(TimeSpan.FromMinutes(20));
                Assert.False(CoreEngine.IsRunning);
                var timer = Assert.IsType<DispatcherTimer>(typeof(MainShellWindow).GetField("_doseEngineKickoff",
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(shell));
                Assert.Equal(TimeSpan.FromSeconds(2), timer.Interval);
                // Exercise the real two-second kickoff without assuming the dispatcher gets a
                // time slice within one extra second on a loaded CI runner.
                var deadline = System.Diagnostics.Stopwatch.StartNew();
                while (!CoreEngine.IsRunning && deadline.Elapsed < TimeSpan.FromSeconds(30))
                    await Task.Delay(100);
                Assert.True(CoreEngine.IsRunning);
                Assert.Equal(count, s.TotalSessions); // system starts are not user sessions
                ld.Deactivate();
                Assert.False(CoreEngine.IsRunning);
            }
            finally { ld.Dispose(); CoreEngine.Stop(); LockdownService.Current = null; shell.RequestExit(); }
        });
    }

    [Fact]
    public async Task RestartWaitsFourTicksAndRespectsSessionAndPanicHolds()
    {
        await AvaloniaTestDispatcher.RunAsync(() =>
        {
            EnsureApp();
            var s = CoreSettings.Current;
            s.LockdownDoseKeeperEnabled = true;
            s.FlashEnabled = true;
            var ld = LockdownService.Current = new LockdownService();
            var shell = new MainShellWindow();
            shell.Show();
            try
            {
                ld.Activate(TimeSpan.FromMinutes(20));
                CoreSession.IsSessionRunningProvider = () => true;
                for (var i = 0; i < 5; i++) shell.EnforceLockdownDoseEngine(false);
                Assert.False(CoreEngine.IsRunning);
                CoreSession.IsSessionRunningProvider = () => false;
                PanicAftermath.ArmQuiet();
                for (var i = 0; i < 5; i++) shell.EnforceLockdownDoseEngine(false);
                Assert.False(CoreEngine.IsRunning);
                PanicAftermath.ReleaseEngineHold();
                for (var i = 0; i < 3; i++) shell.EnforceLockdownDoseEngine(false);
                Assert.False(CoreEngine.IsRunning);
                shell.EnforceLockdownDoseEngine(false);
                Assert.True(CoreEngine.IsRunning);
                CoreSession.IsSessionRunningProvider = () => true;
                ld.Deactivate();
                Assert.True(CoreEngine.IsRunning); // the session now owns it
            }
            finally
            {
                CoreSession.IsSessionRunningProvider = null; PanicAftermath.EndQuiet();
                ld.Dispose(); CoreEngine.Stop(); LockdownService.Current = null; shell.RequestExit();
            }
            return Task.CompletedTask;
        });
    }

    // The trunk's portal seam (PortalPanicShortcut.BindForTests) holds the bind; #3975 used its own override.
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task KeeperTickDoesNotSupersedeAUserStartWaitingForThePortal(bool keeperFirst, bool exitBeforePortal)
    {
        await AvaloniaTestDispatcher.RunAsync(async () =>
        {
            EnsureApp();
            var s = CoreSettings.Current;
            s.LockdownDoseKeeperEnabled = s.PanicKeyEnabled = s.FlashEnabled = true;
            s.LockdownDisablePanicKey = false;
            var count = s.TotalSessions;
            var bound = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
            var ld = LockdownService.Current = new LockdownService();
            var shell = new MainShellWindow();
            shell.Show();
            try
            {
                PortalPanicShortcut.BindForTests = (_, _) => bound.Task;
                ld.Activate(TimeSpan.FromMinutes(20));
                if (keeperFirst) shell.EnforceLockdownDoseEngine(true);   // the keeper's own start waits too
                shell.StartEngineFromUser();
                Assert.False(CoreEngine.IsRunning);
                shell.EnforceLockdownDoseEngine(true);
                for (var i = 0; i < 5; i++) shell.EnforceLockdownDoseEngine(false);
                Assert.False(CoreEngine.IsRunning);
                if (exitBeforePortal) ld.Deactivate();   // the user's start is not the keeper's to take back
                bound.TrySetResult(MainShellWindow.PortalKeyForTest);   // the desktop bound the asked key (#1752)
                var until = System.Diagnostics.Stopwatch.StartNew();
                while (!CoreEngine.IsRunning && until.Elapsed < TimeSpan.FromSeconds(5)) await Task.Delay(20);
                Assert.True(CoreEngine.IsRunning);
                Assert.Equal(count + 1, s.TotalSessions);   // the user's start ran, not a system start
                if (!exitBeforePortal) ld.Deactivate();
                Assert.True(CoreEngine.IsRunning);
            }
            finally
            {
                bound.TrySetResult(MainShellWindow.PortalKeyForTest);   // the desktop bound the asked key (#1752)
                PortalPanicShortcut.BindForTests = null;
                ld.Dispose(); MainShellWindow.StopEngine(); LockdownService.Current = null; shell.RequestExit();
                MainShellWindow.ReleasePortalWhenUnused();
                await PortalPanicShortcut.UnbindAsync();
                Dispatcher.UIThread.RunJobs();
                MainShellWindow.ResetPortalForTests();   // no portal static outlives the test (#1752 CI)
            }
        });
    }

    // WPF MainWindow.RemoteControl.cs:1293-1330 starts the requested session; a keeper tick
    // must not replace its start while the Linux panic-key portal is still binding.
    [Theory]
    [InlineData(false, "none")]
    [InlineData(true, "none")]
    [InlineData(false, "leave")]
    [InlineData(false, "stop")]
    [InlineData(false, "panic")]
    public Task KeeperDoesNotSupersedeRemoteSessionWaitingForPortal(bool keeperFirst, string interruption) => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        EnsureApp();
        var oldProvider = CoreSettings.ServiceProvider;
        var settingsDir = Directory.CreateTempSubdirectory("ccp-dose-session-");
        var isolated = new SettingsService(Path.Combine(settingsDir.FullName, "settings.json"));
        var s = isolated.Current;
        var oldSettings = (s.LockdownDoseKeeperEnabled, s.PanicKeyEnabled, s.FlashEnabled, s.AudioOnlySession, s.LockdownDisablePanicKey);
        var old = (LockdownService.Current, AvApp.Sessions, CoreSession.IsSessionRunningProvider, CoreSession.IsSessionPausedProvider,
            PortalPanicShortcut.BindForTests, MainShellWindow.PostPortalStart);
        var bound = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var posted = new TaskCompletionSource<Action>(TaskCreationOptions.RunContinuationsAsynchronously);
        var ld = new LockdownService();
        SessionRunner? runner = null;
        MainShellWindow? shell = null;
        bool queued = false, drained = false;
        try
        {
            CoreSettings.ServiceProvider = () => isolated;
            s.LockdownDoseKeeperEnabled = s.PanicKeyEnabled = s.FlashEnabled = s.AudioOnlySession = true;
            s.LockdownDisablePanicKey = false;
            LockdownService.Current = ld;
            runner = AvApp.Sessions = new SessionRunner(new SessionLogService());
            shell = new MainShellWindow();
            shell.Show();
            MainShellWindow.ResetPortalForTests();
            PortalPanicShortcut.BindForTests = (_, _) => bound.Task;
            MainShellWindow.PostPortalStart = action => posted.TrySetResult(action);
            ld.Activate(TimeSpan.FromMinutes(20));
            if (keeperFirst) { shell.EnforceLockdownDoseEngine(true); queued = true; }
            var session = new ConditioningControlPanel.Models.Session { Id = "remote-dose", DurationMinutes = 30 };
            var stillCurrent = true;
            shell.StartSession(session, remote: true, () => stillCurrent);
            queued = true;
            shell.EnforceLockdownDoseEngine(true);
            for (var i = 0; i < 5; i++) shell.EnforceLockdownDoseEngine(false);
            Assert.False(runner.IsRunning);
            Assert.False(CoreEngine.IsRunning);
            if (interruption == "leave") stillCurrent = false;
            if (interruption == "stop") MainShellWindow.StopSessionFromRemote();
            if (interruption == "panic") RemoteCommands.Execute("trigger_panic", null);
            bound.TrySetResult("F8");
            var drain = await posted.Task.WaitAsync(TimeSpan.FromSeconds(10));
            drain(); drained = true;
            Assert.Equal(interruption == "none", runner.IsRunning);
            if (interruption == "none")
            {
                Assert.Same(session, runner.CurrentSession);
                Assert.True(shell.IsSessionRemoteStarted);
                Assert.True(CoreEngine.IsRunning);
            }
        }
        finally
        {
            try
            {
                bound.TrySetResult("F8");
                if (queued && !drained && await Task.WhenAny(posted.Task, Task.Delay(TimeSpan.FromSeconds(10))) == posted.Task)
                    (await posted.Task)();
                PortalPanicShortcut.BindForTests = null;
                ld.Dispose();
                runner?.Stop();
                MainShellWindow.StopEngine();
                shell?.RequestExit();
                MainShellWindow.ReleasePortalWhenUnused();
                await PortalPanicShortcut.UnbindAsync();
                MainShellWindow.ResetPortalForTests();
            }
            finally
            {
                try
                {
                    (LockdownService.Current, AvApp.Sessions, CoreSession.IsSessionRunningProvider, CoreSession.IsSessionPausedProvider,
                        PortalPanicShortcut.BindForTests, MainShellWindow.PostPortalStart) = old;
                    (s.LockdownDoseKeeperEnabled, s.PanicKeyEnabled, s.FlashEnabled, s.AudioOnlySession, s.LockdownDisablePanicKey) = oldSettings;
                    PanicAftermath.EndQuiet();
                    Dispatcher.UIThread.RunJobs();
                }
                finally
                {
                    try { isolated.SealForReset(); }
                    finally { CoreSettings.ServiceProvider = oldProvider; settingsDir.Delete(recursive: true); }
                }
            }
        }
    });

    [Theory]
    [InlineData("en", "Nothing running? Lockdown starts the engine and picks features for you\n  (and switches them back on if you turn them all off - one more each time)")]
    [InlineData("de", "Nichts läuft? Lockdown startet die Engine und wählt Features für dich. Schaltest du alle aus, wählt er neu, jedes Mal eins mehr.")]
    [InlineData("es", "¿Nada en marcha? El bloqueo enciende el motor y elige funciones por ti. Si las apagas todas, vuelve a elegir, una más cada vez.")]
    [InlineData("fr", "Rien ne tourne ? Le verrouillage lance le moteur et choisit des fonctions pour toi. Si tu les coupes toutes, il choisit à nouveau, une de plus à chaque fois.")]
    [InlineData("it", "Niente in funzione? Il lockdown avvia il motore e sceglie le funzioni per te. Se le spegni tutte, sceglie di nuovo, una in più ogni volta.")]
    [InlineData("ja", "何も動いていなければ、ロックダウンがエンジンを起動し、機能を選びます。全部オフにすると選び直し、毎回ひとつずつ増えます。")]
    [InlineData("ko", "실행 중인 것이 없으면 락다운이 엔진을 켜고 기능을 대신 고릅니다. 전부 끄면 다시 고르며, 매번 하나씩 늘어납니다.")]
    [InlineData("pt-BR", "Nada rodando? O lockdown liga o motor e escolhe recursos por você. Se desligar todos, ele escolhe de novo, um a mais a cada vez.")]
    [InlineData("ru", "Ничего не запущено? Локдаун запустит движок и выберет функции за тебя. Если выключить все, он выберет снова, каждый раз на одну больше.")]
    [InlineData("zh-CN", "什么都没运行？封锁会启动引擎并替你选择功能。全部关掉后会重新选择，每次多一个。")]
    public async Task DoseWarningUsesTheSelectedLanguageOnlyWhenEnabled(string language, string text)
    {
        await AvaloniaTestDispatcher.RunAsync(() =>
        {
            var loc = LocalizationManager.Instance;
            var previous = loc.CurrentLanguage;
            try
            {
                loc.SetLanguage(language);
                var s = new ConditioningControlPanel.Models.AppSettings { LockdownDoseKeeperEnabled = true };
                Assert.Contains("\n- " + text, LockdownTabView.LockdownWarning(20, s, false));
                s.LockdownDoseKeeperEnabled = false;
                Assert.DoesNotContain("\n- " + text, LockdownTabView.LockdownWarning(20, s, false));
            }
            finally { loc.SetLanguage(previous); }
            return Task.CompletedTask;
        });
    }

    [Fact]
    public async Task DisabledKeeperStandsDownAndPreexistingEngineIsLeftRunning()
    {
        await AvaloniaTestDispatcher.RunAsync(() =>
        {
            EnsureApp();
            var s = CoreSettings.Current;
            var ld = LockdownService.Current = new LockdownService();
            var shell = new MainShellWindow();
            shell.Show();
            try
            {
                s.FlashEnabled = true;
                s.LockdownDoseKeeperEnabled = false;
                Assert.DoesNotContain("picks features for you", LockdownTabView.LockdownWarning(20, s, false));
                ld.Activate(TimeSpan.FromMinutes(20));
                shell.EnforceLockdownDoseEngine(true);
                Assert.False(CoreEngine.IsRunning);
                ld.Deactivate();
                s.LockdownDoseKeeperEnabled = true;
                shell.StartEngine();
                Assert.True(CoreEngine.IsRunning);
                ld.Activate(TimeSpan.FromMinutes(20));
                MainShellWindow.StopEngine();
                shell.EnforceLockdownDoseEngine(true); // keeper restarts an engine that predated lockdown
                Assert.True(CoreEngine.IsRunning);
                ld.Deactivate();
                Assert.True(CoreEngine.IsRunning);
            }
            finally { ld.Dispose(); CoreEngine.Stop(); LockdownService.Current = null; shell.RequestExit(); }
            return Task.CompletedTask;
        });
    }
}
