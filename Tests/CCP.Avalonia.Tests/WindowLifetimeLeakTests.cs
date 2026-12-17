using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Avalonia.Views.Windows.EmiDesk;
using ConditioningControlPanel.Controls.Leash;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Invites;
using ConditioningControlPanel.Services.Leash;
using ConditioningControlPanel.Services.Speech;
using Xunit;

namespace CCP.Avalonia.Tests;

[Collection(RunsAloneCollection.Name)]
public sealed class WindowLifetimeLeakTests
{
    private const BindingFlags NonPublicInstance = BindingFlags.Instance | BindingFlags.NonPublic;

    private static int ClosedSubscriberCount(TopLevel window) =>
        ((Delegate?)typeof(TopLevel).GetField("Closed", NonPublicInstance)!.GetValue(window))?.GetInvocationList().Length ?? 0;

    private static T? PrivateField<T>(object target, string name) where T : class =>
        (T?)target.GetType().GetField(name, NonPublicInstance)!.GetValue(target);

    // Each test writes only its own settings file, never the shared settings.json.
    private static SettingsService UsePrivateSettings()
    {
        var dir = Path.Combine(Path.GetTempPath(), "ccp-window-leak-" + Guid.NewGuid());
        Directory.CreateDirectory(dir);
        var settings = new SettingsService(Path.Combine(dir, "settings.json"));
        CoreSettings.ServiceProvider = () => settings;
        return settings;
    }

    [Fact]
    public Task LauncherWindowClosingUnlinksPanelClosed() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        LifecycleTestPump.Setup();
        var oldSettings = CoreSettings.ServiceProvider;
        UsePrivateSettings();
        CoreSettings.Current.Welcomed = true;
        CoreSettings.Current.HasAcceptedAgeVerification = true;
        CoreSettings.Current.AvatarEnabled = false;
        CoreSettings.Current.MotionLevel = MotionLevel.Off;
        var shell = new MainShellWindow();
        try
        {
            shell.Show();
            Dispatcher.UIThread.RunJobs();
            var before = ClosedSubscriberCount(shell);
            var launcher = LauncherWindow.OpenFor(shell);
            Assert.Equal(before + 1, ClosedSubscriberCount(shell));
            launcher.Close();
            Assert.Equal(before, ClosedSubscriberCount(shell));
        }
        finally
        {
            LauncherWindow.Instance?.Close();
            shell.Close();
            CoreSettings.ServiceProvider = oldSettings;
        }
        return Task.CompletedTask;
    });

    [Fact]
    public Task EmiDeskServiceHookShellDetachesWhenDeskCloses() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        LifecycleTestPump.Setup();
        var main = new Window();
        var desk = new EmiDeskWindow();
        try
        {
            main.Show();
            desk.Show();
            var before = ClosedSubscriberCount(main);
            EmiDeskService.HookShell(main, desk);
            Assert.Equal(before + 1, ClosedSubscriberCount(main));
            desk.Close();
            Assert.Equal(before, ClosedSubscriberCount(main));
        }
        finally
        {
            desk.Close();
            main.Close();
        }
        return Task.CompletedTask;
    });

    [Fact]
    public Task EmiDeskWindowClosingStopsFxSweepTimer() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        LifecycleTestPump.Setup();
        var desk = new EmiDeskWindow();
        DispatcherTimer? timer = null;
        try
        {
            desk.RunSummon();
            timer = PrivateField<DispatcherTimer>(desk, "_fxSweepTimer");
            Assert.NotNull(timer);
            Assert.True(timer!.IsEnabled);
            desk.Close();
            Assert.False(timer.IsEnabled);
            Assert.Null(PrivateField<DispatcherTimer>(desk, "_fxSweepTimer"));
        }
        finally
        {
            timer?.Stop();
            desk.Close();
        }
        return Task.CompletedTask;
    });

    [Fact]
    public Task CornerGifWindowClosingStopsApplyDebounceTimer() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        LifecycleTestPump.Setup();
        var oldSettings = CoreSettings.ServiceProvider;
        var oldRefresh = CoreCornerGif.RefreshHandler;
        UsePrivateSettings();
        var refreshed = new List<int>();
        CoreCornerGif.RefreshHandler = refreshed.Add;
        var win = new CornerGifWindow();
        DispatcherTimer? timer = null;
        try
        {
            win.Show();
            Dispatcher.UIThread.RunJobs();
            var slider = win.GetVisualDescendants().OfType<Slider>().First();
            slider.Value = slider.Value == 200 ? 250 : 200;
            timer = PrivateField<DispatcherTimer>(win, "_applyDebounce");
            Assert.NotNull(timer);
            Assert.True(timer!.IsEnabled);
            Assert.Empty(refreshed);
            win.Close();
            Assert.False(timer.IsEnabled);
            // WPF's debounce still fired after close: the last drag is applied, not dropped.
            Assert.Equal(new[] { 0 }, refreshed);
        }
        finally
        {
            timer?.Stop();
            win.Close();
            CoreCornerGif.RefreshHandler = oldRefresh;
            CoreSettings.ServiceProvider = oldSettings;
        }
        return Task.CompletedTask;
    });

    [Fact]
    public Task LayeredAudioWindowClosingStopsSaveDebounceTimer() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        LifecycleTestPump.Setup();
        var oldSettings = CoreSettings.ServiceProvider;
        var settings = UsePrivateSettings();
        var win = new LayeredAudioWindow();
        DispatcherTimer? timer = null;
        try
        {
            win.Show();
            Dispatcher.UIThread.RunJobs();
            var slider = win.FindControl<Slider>("SliderMaster")!;
            slider.Value = slider.Value == 50 ? 60 : 50;
            timer = PrivateField<DispatcherTimer>(win, "_saveDebounce");
            Assert.NotNull(timer);
            Assert.True(timer!.IsEnabled);
            Assert.False(settings.HasPendingSave);
            win.Close();
            Assert.False(timer.IsEnabled);
            // The pending debounced save is handed to the settings service, not dropped.
            Assert.True(settings.HasPendingSave);
        }
        finally
        {
            timer?.Stop();
            win.Close();
            CoreSettings.ServiceProvider = oldSettings;
        }
        return Task.CompletedTask;
    });

    [Fact]
    public Task WebcamLoadingSplashClosingReleasesErrorHoldTimer() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        LifecycleTestPump.Setup();
        var weak = OpenAndCloseSplashWithError();
        await LifecycleTestPump.UntilAsync(() => !weak.IsAlive,
            "WebcamLoadingSplash error hold timer still roots closed window.",
            collect: true, timeout: TimeSpan.FromMilliseconds(800));
    });

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference OpenAndCloseSplashWithError()
    {
        var splash = new WebcamLoadingSplash();
        splash.Show();
        splash.ShowErrorAndClose("camera error");
        splash.Close();
        return new WeakReference(splash);
    }

    [Fact]
    public Task BubbleCountResultWindowClosingReleasesCompletionTimer() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        LifecycleTestPump.Setup();
        var oldSettings = CoreSettings.ServiceProvider;
        UsePrivateSettings();
        try
        {
            var weak = OpenAndCloseBubbleResultAfterCorrectAnswer();
            await LifecycleTestPump.UntilAsync(() => !weak.IsAlive,
                "BubbleCountResultWindow completion delay timer still roots closed window.",
                collect: true, timeout: TimeSpan.FromMilliseconds(800));
        }
        finally { CoreSettings.ServiceProvider = oldSettings; }
    });

    [Fact]
    public Task BubbleCountResultForceCloseAllCancelsPendingSuccess() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        LifecycleTestPump.Setup();
        var oldSettings = CoreSettings.ServiceProvider;
        UsePrivateSettings();
        var results = new List<bool>();
        var win = new BubbleCountResultWindow(42, false, results.Add);
        DispatcherTimer? timer = null;
        try
        {
            win.Show();
            Dispatcher.UIThread.RunJobs();
            win.FindControl<TextBox>("TxtAnswer")!.Text = "42";
            win.FindControl<Button>("BtnSubmit")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            timer = PrivateField<DispatcherTimer>(win, "_completeDelayTimer");
            Assert.True(timer!.IsEnabled);
            // Panic inside the 2 s success delay must not report the game done afterwards.
            BubbleCountResultWindow.ForceCloseAll();
            Assert.False(timer.IsEnabled);
            Assert.Empty(results);
        }
        finally
        {
            timer?.Stop();
            win.Close();
            CoreSettings.ServiceProvider = oldSettings;
        }
        return Task.CompletedTask;
    });

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference OpenAndCloseBubbleResultAfterCorrectAnswer()
    {
        var win = new BubbleCountResultWindow(42, false, _ => { });
        win.Show();
        Dispatcher.UIThread.RunJobs();
        win.FindControl<TextBox>("TxtAnswer")!.Text = "42";
        win.FindControl<Button>("BtnSubmit")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        win.Close();
        return new WeakReference(win);
    }

    // The caller restores the returned settings provider in its finally.
    private static MainShellWindow NewShell(out Func<SettingsService?>? oldSettings)
    {
        LifecycleTestPump.Setup();
        oldSettings = CoreSettings.ServiceProvider;
        UsePrivateSettings();
        var s = CoreSettings.Current;
        (s.Welcomed, s.HasAcceptedAgeVerification, s.AvatarEnabled, s.MotionLevel) = (true, true, false, MotionLevel.Off);
        return new MainShellWindow();
    }

    private sealed class FakeLeashRunner : ILeashTaskRunner
    {
        public bool IsRunning => false;
        public string? RunningPid => null;
        public bool Start(Punishment punishment) => false;
        public void Cancel() { }
        public event Action<string, int, int>? Progress;
        public event Action<string>? Completed;
        public event Action<LeashTaskStopped>? Stopped;
        public (int P, int C, int S) Counts => (Progress?.GetInvocationList().Length ?? 0, Completed?.GetInvocationList().Length ?? 0, Stopped?.GetInvocationList().Length ?? 0);
    }

    private sealed class FakeInviteApi : IInviteApi
    {
        public int Calls;
        public Task<InviteMine> MineAsync(CancellationToken ct = default) { Interlocked.Increment(ref Calls); return Task.FromResult(InviteMine.Unreachable); }
        public Task<RedeemOutcome> RedeemAsync(string code, CancellationToken ct = default) => Task.FromResult(new RedeemOutcome(false, "stub", null));
    }

    [Fact]
    public Task MainShellWindowClosingUnbindsLeashRunner() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        var (prev, runner) = (LeashTaskHost.Runner, new FakeLeashRunner());
        LeashTaskHost.Runner = runner;
        var shell = NewShell(out var oldSettings);
        try
        {
            shell.Show();
            Dispatcher.UIThread.RunJobs();
            shell.CheckLeashGate();
            Assert.Equal((1, 1, 1), runner.Counts);
            shell.Close();
            Assert.Equal((0, 0, 0), runner.Counts);
            shell.CheckLeashGate();
            Assert.Equal((0, 0, 0), runner.Counts);
        }
        finally { shell.Close(); LeashTaskHost.Runner = prev; CoreSettings.ServiceProvider = oldSettings; }
        return Task.CompletedTask;
    });

    [Fact]
    public Task MainShellWindowClosingStopsVoiceVerdictTimer() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        var shell = NewShell(out var oldSettings);
        DispatcherTimer? timer = null;
        try
        {
            shell.Show();
            Dispatcher.UIThread.RunJobs();
            shell.ShowVoiceVerdict(new PhraseResult { Matched = true });
            timer = PrivateField<DispatcherTimer>(shell, "_voicePanelHideTimer");
            Assert.True(timer?.IsEnabled);
            shell.Close();
            Assert.False(timer!.IsEnabled);
            Assert.Null(PrivateField<DispatcherTimer>(shell, "_voicePanelHideTimer"));
            shell.ShowVoiceVerdict(new PhraseResult { Matched = true });
            Assert.Null(PrivateField<DispatcherTimer>(shell, "_voicePanelHideTimer"));
        }
        finally { timer?.Stop(); shell.Close(); CoreSettings.ServiceProvider = oldSettings; }
        return Task.CompletedTask;
    });

    [Fact]
    public Task MainShellWindowClosingStopsProfileBubbleTimers() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        var shell = NewShell(out var oldSettings);
        DispatcherTimer? openTimer = null, closeTimer = null;
        try
        {
            shell.Show();
            Dispatcher.UIThread.RunJobs();
            shell.GetType().GetMethod("EnsureProfileBubbleTimers", NonPublicInstance)!.Invoke(shell, null);
            openTimer = PrivateField<DispatcherTimer>(shell, "_profileBubbleOpenTimer");
            closeTimer = PrivateField<DispatcherTimer>(shell, "_profileBubbleCloseTimer");
            openTimer!.Start();
            closeTimer!.Start();
            Assert.True(openTimer.IsEnabled && closeTimer.IsEnabled);
            shell.Close();
            Assert.False(openTimer.IsEnabled);
            Assert.False(closeTimer.IsEnabled);
        }
        finally { openTimer?.Stop(); closeTimer?.Stop(); shell.Close(); CoreSettings.ServiceProvider = oldSettings; }
        return Task.CompletedTask;
    });

    [Fact]
    public Task MainShellWindowClosingStopsChasterExitBillTimer() => AvaloniaTestDispatcher.RunAsync(() => ChasterBillTests.Run((chaster, shell) =>
    {
        Assert.True(chaster.Note("attention").Booked);
        var exitCalls = 0;
        Assert.True(shell.TryShowExitBill(() => exitCalls++));
        var timer = shell.ExitBillTimer!;
        Assert.True(timer.IsEnabled);
        try
        {
            shell.Close();
            Assert.False(timer.IsEnabled);
            for (var i = 0; i < MainShellWindow.ExitBillSeconds; i++) shell.ExitBillTick?.Invoke();
            Assert.Equal(0, exitCalls);
        }
        finally { timer.Stop(); }
        return Task.CompletedTask;
    }));

    [Fact]
    public Task MainShellWindowClosingDisposesJustDropDelay() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        LifecycleTestPump.Setup();
        var weak = OpenAndCloseShellWithJustDropCheck();
        await LifecycleTestPump.UntilAsync(() => !weak.IsAlive,
            "MainShellWindow JustDrop delay timer still roots availability callback after close.",
            collect: true, timeout: TimeSpan.FromMilliseconds(800));
    });

    // Row B67: a run launched in Offline Mode skips the door's server question; switching Offline Mode off asks again,
    // once per switch, and switching it on (or a door already open) asks nothing.
    [Fact]
    public Task SwitchingOfflineModeOffAsksForTheJustDropDoorAgain() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        var prev = MainShellWindow.JustDropAvailabilityCheck;
        var calls = 0;
        MainShellWindow.JustDropAvailabilityCheck = () => { Interlocked.Increment(ref calls); return Task.CompletedTask; };
        var shell = NewShell(out var oldSettings);
        var wasEnabled = ConditioningControlPanel.Services.JustDrop.JustDropService.ServerEnabledForTests;
        try
        {
            ConditioningControlPanel.Services.JustDrop.JustDropService.SetServerEnabledForTests(false);
            CoreSettings.Current.OfflineMode = true;
            shell.SyncOfflineModeState();
            await Task.Delay(200);
            Assert.Equal(0, Volatile.Read(ref calls));
            CoreSettings.Current.OfflineMode = false;
            shell.SyncOfflineModeState();
            for (var i = 0; i < 250 && Volatile.Read(ref calls) == 0; i++) await Task.Delay(20);   // row C32: 5 s cap
            Assert.Equal(1, Volatile.Read(ref calls));
        }
        finally
        {
            ConditioningControlPanel.Services.JustDrop.JustDropService.SetServerEnabledForTests(wasEnabled);
            CoreSettings.Current.OfflineMode = false;
            shell.Close();
            MainShellWindow.JustDropAvailabilityCheck = prev;
            CoreSettings.ServiceProvider = oldSettings;
        }
    });

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference OpenAndCloseShellWithJustDropCheck()
    {
        var prev = MainShellWindow.JustDropAvailabilityCheck;
        var sentinel = new object();
        MainShellWindow.JustDropAvailabilityCheck = () => { GC.KeepAlive(sentinel); return Task.CompletedTask; };
        var shell = NewShell(out var oldSettings);
        try { shell.Show(); Dispatcher.UIThread.RunJobs(); shell.Close(); }
        finally { MainShellWindow.JustDropAvailabilityCheck = prev; CoreSettings.ServiceProvider = oldSettings; }
        return new WeakReference(sentinel);
    }

    [Fact]
    public Task MainShellWindowClosingDisposesInviteTicketDelays() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        var (prevIdentity, prevUid, api) = (InviteApi.DefaultIdentity, CoreAccount.UnifiedUserId, new FakeInviteApi());
        var shell = NewShell(out var oldSettings);
        try
        {
            InviteApi.DefaultIdentity = () => ("u_b6", "tok");
            shell.InviteTicketApi = () => api;
            shell.InvitesCardSettle = TimeSpan.FromSeconds(5);
            shell.Show();
            Dispatcher.UIThread.RunJobs();
            CoreAccount.UnifiedUserId = "u_b6_" + Guid.NewGuid().ToString("N");
            Dispatcher.UIThread.RunJobs();
            shell.OpenInvitesCard();
            var first = shell.InvitesCardOpened;
            shell.OpenInvitesCard();   // a second open replaces the first delay, it is not orphaned
            Assert.True(first.IsCompleted);
            Assert.False(shell.InvitesCardOpened.IsCompleted);
            CoreAccount.UnifiedUserId = "u_b6_" + Guid.NewGuid().ToString("N");   // its post runs after close
            shell.Close();
            Assert.True(shell.InvitesCardOpened.IsCompleted);
            Dispatcher.UIThread.RunJobs();
            Assert.Null(PrivateField<IDisposable>(shell, "_inviteTicketIdentityDelay"));
            shell.OpenInvitesCard();
            Assert.Null(PrivateField<IDisposable>(shell, "_invitesCardDelay"));
            await shell.RefreshInviteTicketAsync();
            await Task.Delay(3200);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(0, api.Calls);
        }
        finally
        {
            shell.Close();
            InviteApi.DefaultIdentity = prevIdentity;
            CoreAccount.UnifiedUserId = prevUid;
            CoreSettings.ServiceProvider = oldSettings;
        }
    });
}
