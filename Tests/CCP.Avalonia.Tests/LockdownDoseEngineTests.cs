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
                Assert.Contains("starts or restarts the engine", LockdownTabView.LockdownWarning(20, s, false));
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
    [InlineData("en", "Lockdown starts or restarts the engine while a feature is enabled")]
    [InlineData("de", "Lockdown startet den Motor, solange eine Funktion aktiviert ist, oder startet ihn erneut.")]
    [InlineData("es", "El bloqueo inicia o reinicia el motor mientras haya una función activada.")]
    [InlineData("fr", "Le verrouillage démarre ou redémarre le moteur tant qu'une fonction est activée.")]
    [InlineData("it", "Il lockdown avvia o riavvia il motore quando una funzione è attiva.")]
    [InlineData("ja", "機能が有効な間、ロックダウンはエンジンを起動または再起動します。")]
    [InlineData("ko", "기능이 켜져 있는 동안 락다운이 엔진을 시작하거나 다시 시작합니다.")]
    [InlineData("pt-BR", "O lockdown inicia ou reinicia o motor enquanto houver um recurso ativado.")]
    [InlineData("ru", "Пока включена функция, блокировка запускает или перезапускает движок.")]
    [InlineData("zh-CN", "只要有功能启用，封锁就会启动或重新启动引擎。")]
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
                Assert.Contains("- " + text + "\n", LockdownTabView.LockdownWarning(20, s, false));
                s.LockdownDoseKeeperEnabled = false;
                Assert.DoesNotContain("- " + text + "\n", LockdownTabView.LockdownWarning(20, s, false));
            }
            finally { loc.SetLanguage(previous); }
            return Task.CompletedTask;
        });
    }

    [Fact]
    public async Task EmptyDoseAndDisabledKeeperStandDownAndPreexistingEngineIsLeftRunning()
    {
        await AvaloniaTestDispatcher.RunAsync(() =>
        {
            EnsureApp();
            var s = CoreSettings.Current;
            s.FlashEnabled = s.SubliminalEnabled = s.SpiralEnabled = s.PinkFilterEnabled = false;
            s.BouncingTextEnabled = s.BubblesEnabled = s.MandatoryVideosEnabled = s.MindWipeEnabled = false;
            s.LockCardEnabled = s.BubbleCountEnabled = s.BrainDrainEnabled = s.AudioOnlySession = s.PopQuizEnabled = false;
            s.CornerGifOverlays.Clear();
            s.LockdownDoseKeeperEnabled = true;
            var ld = LockdownService.Current = new LockdownService();
            var shell = new MainShellWindow();
            shell.Show();
            try
            {
                ld.Activate(TimeSpan.FromMinutes(20));
                shell.EnforceLockdownDoseEngine(true);
                Assert.False(CoreEngine.IsRunning); // no feature selection on this head yet (#4061 re-cut)
                ld.Deactivate();
                s.FlashEnabled = true;
                s.LockdownDoseKeeperEnabled = false;
                Assert.DoesNotContain("starts or restarts the engine", LockdownTabView.LockdownWarning(20, s, false));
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
