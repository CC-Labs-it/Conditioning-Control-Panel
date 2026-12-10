using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Platform;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Controls;
using ConditioningControlPanel.Avalonia.Views.Features;
using ConditioningControlPanel.Avalonia.Views.Tabs;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Services;
using Xunit;

namespace CCP.Avalonia.Tests;

public sealed class BrowserFullscreenGateTests
{
    private static Screen MakeScreen(int x, bool primary)
    {
        var screen = (Screen)Activator.CreateInstance(typeof(PlatformScreen),
            new object[] { new PlatformHandle(new IntPtr(x + 1), "headless-test") })!;
        var bounds = new PixelRect(x, 0, 1920, 1080);
        typeof(Screen).GetProperty(nameof(Screen.Bounds))!.SetValue(screen, bounds);
        typeof(Screen).GetProperty(nameof(Screen.WorkingArea))!.SetValue(screen, bounds);
        typeof(Screen).GetProperty(nameof(Screen.IsPrimary))!.SetValue(screen, primary);
        return screen;
    }

    private static Task WithShell(Action<MainShellWindow, SettingsTabView, WebHost> check) =>
        AvaloniaTestDispatcher.RunAsync(() =>
        {
            if (Application.Current is null)
                AppBuilder.Configure<ConditioningControlPanel.Avalonia.App>().UseSkia().WithInterFont()
                    .With(AppFonts.Options(systemEmoji: false))
                    .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                    .SetupWithoutStarting();
            var s = CoreSettings.Current;
            var old = (s.OfflineMode, s.DualMonitorEnabled, s.GlobalTargetMonitor, ScreenList.QueryOverride,
                MainShellWindow.BrowserCopyThumbnail);
            MainShellWindow.BrowserCopyThumbnail = null;
            s.OfflineMode = false;
            s.DualMonitorEnabled = false;
            s.GlobalTargetMonitor = ConditioningControlPanel.Services.UI.MonitorTarget.FollowGlobal;
            var screens = new[] { MakeScreen(0, true) };
            ScreenList.QueryOverride = _ => screens;
            var shell = new MainShellWindow();
            try
            {
                shell.Show();
                shell.ShowTab("settings");
                Dispatcher.UIThread.RunJobs();
                var page = shell.Named<SettingsTabView>("SettingsTab")!;
                var host = page.FindControl<WebHost>("BrowserWebHost")!;
                host.ScriptInvoker = _ => Task.FromResult<string?>(null);
                host.NavigationInvoker = _ => true;
                host.Navigate(new Uri("https://127.0.0.1/video/example-123.html"));
                page.SyncBrowserPrompt();
                check(shell, page, host);
            }
            finally
            {
                shell.Close();
                Dispatcher.UIThread.RunJobs();
                (s.OfflineMode, s.DualMonitorEnabled, s.GlobalTargetMonitor, ScreenList.QueryOverride,
                    MainShellWindow.BrowserCopyThumbnail) = old;
            }
            return Task.CompletedTask;
        });

    [Fact]
    public void GateCoalescesTwoRequestsIntoOneDrainAndClearsSafely()
    {
        var gate = new BrowserFullscreenGate();

        // Two requests before Take post only one drain, and latest wish wins.
        Assert.True(gate.Request(true));
        Assert.False(gate.Request(false));
        Assert.Equal(false, gate.Take());
        Assert.Null(gate.Take());

        // Clear drops a pending enter without duplicating drains, then Take frees the slot.
        Assert.True(gate.Request(true));
        gate.Clear();
        Assert.Null(gate.Take());
        Assert.True(gate.Request(true));
        Assert.Equal(true, gate.Take());
    }

    [Fact]
    public void GateTracksTakeoverArmWishHoldAndTransitionTokens()
    {
        var gate = new BrowserFullscreenGate();
        const long t0 = 10_000;

        Assert.False(gate.TakeoverArmed(t0));
        Assert.False(gate.NoteTakeoverAsk(t0));

        gate.ArmTakeover(t0);
        Assert.True(gate.TakeoverArmed(t0 + BrowserFullscreenGate.TakeoverArmMs));
        Assert.False(gate.TakeoverArmed(t0 + BrowserFullscreenGate.TakeoverArmMs + 1));

        // NoteEnterWish starts the exit hold while armed.
        gate.NoteEnterWish(t0 + 100);
        Assert.True(gate.HoldsExit(t0 + 100 + BrowserFullscreenGate.TakeoverHoldMs));
        Assert.False(gate.HoldsExit(t0 + 100 + BrowserFullscreenGate.TakeoverHoldMs + 1));

        // NoteTakeoverAsk extends the arm even after the initial arm window lapses, while takeover is live.
        Assert.True(gate.NoteTakeoverAsk(t0 + BrowserFullscreenGate.TakeoverArmMs + 500));
        Assert.True(gate.TakeoverArmed(t0 + BrowserFullscreenGate.TakeoverArmMs + 500 + BrowserFullscreenGate.TakeoverAskMs));

        // NoteEnterApplied consumes the arm and live flag and restarts the hold.
        var applyTime = t0 + BrowserFullscreenGate.TakeoverArmMs + 600;
        Assert.True(gate.NoteEnterApplied(applyTime));
        Assert.False(gate.TakeoverArmed(applyTime));
        Assert.False(gate.NoteTakeoverAsk(applyTime + 1));
        Assert.True(gate.HoldsExit(applyTime + BrowserFullscreenGate.TakeoverHoldMs));

        // Clear drops any active arm/hold and transition tokens stand down older steps.
        gate.ArmTakeover(applyTime + 10);
        gate.NoteEnterWish(applyTime + 10);
        var first = gate.BeginTransition();
        Assert.True(gate.IsCurrent(first));
        gate.Clear();
        var second = gate.BeginTransition();
        Assert.False(gate.IsCurrent(first));
        Assert.True(gate.IsCurrent(second));
        Assert.False(gate.TakeoverArmed(applyTime + 10));
        Assert.False(gate.HoldsExit(applyTime + 10));
        Assert.False(gate.NoteTakeoverAsk(applyTime + 10));
    }

    [Theory]
    [InlineData(null, false, false)]
    [InlineData(null, true, false)]
    [InlineData(true, true, false)]
    [InlineData(false, false, false)]
    [InlineData(true, false, true)]
    [InlineData(false, true, true)]
    public void GateShouldApplyOnlyChangesState(bool? wish, bool isFullscreen, bool expected)
    {
        Assert.Equal(expected, BrowserFullscreenGate.ShouldApply(wish, isFullscreen));
    }

    [Theory]
    [InlineData(false, false, false, false)]
    [InlineData(true, false, false, true)]
    [InlineData(true, true, false, false)]
    [InlineData(true, false, true, false)]
    [InlineData(true, true, true, false)]
    public void RemoteBrowserStopRuleAllowsArmedTakeoverAndRemoteVideo(
        bool overlayVisible, bool remoteVideoActive, bool takeoverArmed, bool expectedRefuse)
    {
        Assert.Equal(overlayVisible && !remoteVideoActive, RemoteBrowserStopRule.HideBrowser(overlayVisible, remoteVideoActive));
        Assert.Equal(expectedRefuse, RemoteBrowserStopRule.RefuseFullscreen(overlayVisible, remoteVideoActive, takeoverArmed));
    }

    [Fact]
    public Task DeferredSwitchDrainsQueuedRequestsOnceWithoutFlashing() => WithShell((shell, page, host) =>
    {
        var opened = 0;
        using var hook = Window.WindowOpenedEvent.AddClassHandler<Window>((w, _) =>
        {
            if (ReferenceEquals(w, shell.BrowserTakeoverWindow)) opened++;
        });

        // Enter then exit before the drain runs: single drain sees wish=false and opens nothing.
        host.OnNativeFullscreenEntered();
        Assert.Null(shell.BrowserTakeoverWindow);
        host.OnNativeFullscreenExited();
        Dispatcher.UIThread.RunJobs(DispatcherPriority.Normal);
        Assert.Null(shell.BrowserTakeoverWindow);
        Assert.Equal(0, opened);
        Assert.Contains(host, page.BrowserContainer.Children);

        // Two queued enters before drain open exactly one fullscreen window.
        host.OnNativeFullscreenEntered();
        host.OnNativeFullscreenEntered();
        Assert.Null(shell.BrowserTakeoverWindow);
        Dispatcher.UIThread.RunJobs(DispatcherPriority.Normal);
        var window = shell.BrowserTakeoverWindow;
        Assert.NotNull(window);
        Assert.Equal(1, opened);

        // Exit then re-enter before drain stays in the same fullscreen window without reopening.
        host.OnNativeFullscreenExited();
        host.OnNativeFullscreenEntered();
        Dispatcher.UIThread.RunJobs(DispatcherPriority.Normal);
        Assert.Same(window, shell.BrowserTakeoverWindow);
        Assert.Equal(1, opened);
    });

    [Fact]
    public Task ArmedTakeoverHoldsPageExitBeforeQueuedEnterDrains() => WithShell((shell, _, host) =>
    {
        shell.ArmTakeoverGestureRetry(host);
        host.OnNativeFullscreenEntered();
        Assert.Null(shell.BrowserTakeoverWindow);
        // Transient exit from the page before the deferred enter drains must be held.
        host.OnNativeFullscreenExited();
        host.OnWebMessage("ccp_browser_fullscreen_off");
        Dispatcher.UIThread.RunJobs(DispatcherPriority.Normal);
        Assert.NotNull(shell.BrowserTakeoverWindow);
        Assert.Equal(WindowState.FullScreen, shell.BrowserTakeoverWindow!.WindowState);
    });

    [Fact]
    public Task ArmedTakeoverPassesRemoteControlCardWhileUnarmedOrStoppedIsRefused() => WithShell((shell, page, host) =>
    {
        var scripts = new List<string>();
        host.ScriptInvoker = js => { scripts.Add(js); return Task.FromResult<string?>(null); };
        var overlay = shell.Named<Border>("RemoteControlOverlay")!;
        overlay.IsVisible = true;
        try
        {
            // Unarmed page fullscreen under the remote card is refused.
            host.OnNativeFullscreenEntered();
            Dispatcher.UIThread.RunJobs(DispatcherPriority.Normal);
            Assert.Null(shell.BrowserTakeoverWindow);
            Assert.Contains(host, page.BrowserContainer.Children);
            Assert.Contains(scripts, s => s.Contains("document.exitFullscreen"));

            // An armed takeover passes the remote card.
            scripts.Clear();
            shell.ArmTakeoverGestureRetry(host);
            host.OnNativeFullscreenEntered();
            Dispatcher.UIThread.RunJobs(DispatcherPriority.Normal);
            var window = shell.BrowserTakeoverWindow;
            Assert.NotNull(window);
            Assert.Same(host, window.Content);
            Assert.Equal(WindowState.FullScreen, window.WindowState);

            // Stopping the takeover clears the arm, so a late fullscreen enter is refused again.
            shell.EndWebVideoTakeover();
            Assert.Null(shell.BrowserTakeoverWindow);
            scripts.Clear();
            host.OnNativeFullscreenEntered();
            Dispatcher.UIThread.RunJobs(DispatcherPriority.Normal);
            Assert.Null(shell.BrowserTakeoverWindow);
            Assert.Contains(scripts, s => s.Contains("document.exitFullscreen"));
        }
        finally { overlay.IsVisible = false; }
    });

    [Fact]
    public Task PanicUnderLockdownAbortsQueuedFullscreenAndKeepsLockdownIntact() => WithShell((shell, page, host) =>
    {
        var strict = CoreSettings.Current.StrictLockEnabled;
        var previousLockdown = LockdownService.Current;
        using var lockdown = new LockdownService();
        try
        {
            CoreSettings.Current.StrictLockEnabled = true;
            LockdownService.Current = lockdown;
            lockdown.Activate(TimeSpan.FromMinutes(30));

            // Panic wins over a queued armed takeover enter even under StrictLock and Lockdown.
            shell.ArmTakeoverGestureRetry(host);
            host.OnNativeFullscreenEntered();
            Assert.Null(shell.BrowserTakeoverWindow);
            PanicSurfaces.StopAll("queued fullscreen panic under lockdown", shell);
            Dispatcher.UIThread.RunJobs();
            Assert.Null(shell.BrowserTakeoverWindow);
            Assert.False(shell.IsBrowserFullscreenEffectTimerRunning);
            Assert.Equal(0, shell.PendingTakeoverReassertTimerCount);
            Assert.Contains(host, page.BrowserContainer.Children);
            Assert.True(lockdown.IsActive);
            Assert.True(CoreSettings.Current.StrictLockEnabled);
        }
        finally
        {
            lockdown.Deactivate();
            LockdownService.Current = previousLockdown;
            CoreSettings.Current.StrictLockEnabled = strict;
        }
    });

    [Fact]
    public Task WindowCloseAbortsQueuedFullscreenWithoutOpeningHost() => WithShell((shell, _, host) =>
    {
        var opened = 0;
        using var hook = Window.WindowOpenedEvent.AddClassHandler<Window>((w, _) =>
        {
            if (ReferenceEquals(w, shell.BrowserTakeoverWindow)) opened++;
        });
        shell.ArmTakeoverGestureRetry(host);
        host.OnNativeFullscreenEntered();
        Assert.Null(shell.BrowserTakeoverWindow);
        shell.Close();
        Dispatcher.UIThread.RunJobs();
        Assert.Null(shell.BrowserTakeoverWindow);
        Assert.Equal(0, opened);
        Assert.False(shell.IsBrowserFullscreenEffectTimerRunning);
        Assert.Equal(0, shell.PendingTakeoverReassertTimerCount);
    });

    [Fact]
    public Task PanicEscapeAndCloseDisposePendingTakeoverReassertTimers() => WithShell((shell, _, host) =>
    {
        // Panic clears active takeover reassert timers and the effect timer.
        shell.ArmTakeoverGestureRetry(host);
        host.OnNativeFullscreenEntered();
        Dispatcher.UIThread.RunJobs(DispatcherPriority.Normal);
        Assert.NotNull(shell.BrowserTakeoverWindow);
        Assert.Equal(2, shell.PendingTakeoverReassertTimerCount);
        Assert.True(shell.IsBrowserFullscreenEffectTimerRunning);
        PanicSurfaces.StopAll("active takeover reassert timer panic test", shell);
        Assert.Null(shell.BrowserTakeoverWindow);
        Assert.Equal(0, shell.PendingTakeoverReassertTimerCount);
        Assert.False(shell.IsBrowserFullscreenEffectTimerRunning);

        // Escape clears active takeover reassert timers too.
        shell.ArmTakeoverGestureRetry(host);
        host.OnNativeFullscreenEntered();
        Dispatcher.UIThread.RunJobs(DispatcherPriority.Normal);
        var window = shell.BrowserTakeoverWindow!;
        Assert.Equal(2, shell.PendingTakeoverReassertTimerCount);
        window.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
        Assert.Null(shell.BrowserTakeoverWindow);
        Assert.Equal(0, shell.PendingTakeoverReassertTimerCount);
        Assert.False(shell.IsBrowserFullscreenEffectTimerRunning);

        // Shell close clears active takeover reassert timers too.
        shell.ArmTakeoverGestureRetry(host);
        host.OnNativeFullscreenEntered();
        Dispatcher.UIThread.RunJobs(DispatcherPriority.Normal);
        Assert.Equal(2, shell.PendingTakeoverReassertTimerCount);
        shell.Close();
        Assert.Null(shell.BrowserTakeoverWindow);
        Assert.Equal(0, shell.PendingTakeoverReassertTimerCount);
        Assert.False(shell.IsBrowserFullscreenEffectTimerRunning);
    });

    [Fact]
    public Task EngineAndSixBlinkStopAbortInFlightTakeoverRetryAndIgnoreLateAsk() => WithShell((shell, page, host) =>
    {
        var previousHook = CoreEngine.StoppedHook;
        try
        {
            CoreEngine.StoppedHook = shell.OnEngineStopped;

            // OnEngineStopped aborts an in-flight gesture retry during focus delay and ignores late fsAsk/fsDenied.
            var focusCalls = 0;
            var gestureCalls = 0;
            var delay = new TaskCompletionSource();
            shell.TakeoverFocusForTest = _ => focusCalls++;
            shell.TakeoverFocusDelay = () => delay.Task;
            host.FullscreenGestureInvoker = _ => { gestureCalls++; return Task.CompletedTask; };
            shell.ArmTakeoverGestureRetry(host);
            shell.OnBrowserMediaMessage("{\"type\":\"fsAsk\"}");
            shell.OnBrowserMediaMessage("{\"type\":\"fsDenied\",\"activation\":false}");
            Assert.Equal(1, focusCalls);

            shell.OnEngineStopped();
            delay.SetResult();
            Dispatcher.UIThread.RunJobs();
            shell.OnBrowserMediaMessage("{\"type\":\"fsAsk\"}");
            shell.OnBrowserMediaMessage("{\"type\":\"fsDenied\",\"activation\":false}");
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(1, focusCalls);
            Assert.Equal(0, gestureCalls);
            Assert.Null(shell.BrowserTakeoverWindow);

            // Six-Blink stop aborts an in-flight fallback retry (via engine stop) and ignores late fsAsk/fsDenied.
            host.FullscreenGestureInvoker = null;
            host.TakeoverFullscreenFallbackOverride = true;
            var scripts = new List<string>();
            var fallbackSetup = new TaskCompletionSource<string?>();
            host.ScriptInvoker = js =>
            {
                scripts.Add(js);
                return js == WebHostTakeover.FullscreenFallbackScript ? fallbackSetup.Task : Task.FromResult<string?>(null);
            };
            shell.TakeoverFocusDelay = () => Task.CompletedTask;
            shell.ArmTakeoverGestureRetry(host);
            shell.OnBrowserMediaMessage("{\"type\":\"fsAsk\"}");
            shell.OnBrowserMediaMessage("{\"type\":\"fsDenied\",\"activation\":false}");
            Assert.Single(scripts, s => s == WebHostTakeover.FullscreenFallbackScript);

            MainShellWindow.StopAllForRecalibration(shell);
            fallbackSetup.SetResult("true");
            Dispatcher.UIThread.RunJobs();
            Assert.Null(shell.BrowserTakeoverWindow);
            Assert.Contains(host, page.BrowserContainer.Children);
            Assert.Contains(WebHostTakeover.FullscreenFallbackCleanupScript, scripts);

            // Late fsAsk and fsDenied after Six-Blink stop must neither focus nor re-enter fullscreen.
            var focusBeforeLate = focusCalls;
            var fallbackBeforeLate = scripts.FindAll(s => s == WebHostTakeover.FullscreenFallbackScript).Count;
            shell.OnBrowserMediaMessage("{\"type\":\"fsAsk\"}");
            shell.OnBrowserMediaMessage("{\"type\":\"fsDenied\",\"activation\":false}");
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(focusBeforeLate, focusCalls);
            Assert.Equal(fallbackBeforeLate, scripts.FindAll(s => s == WebHostTakeover.FullscreenFallbackScript).Count);
            Assert.Null(shell.BrowserTakeoverWindow);
        }
        finally
        {
            CoreEngine.StoppedHook = previousHook;
            shell.CancelTakeoverGestureRetry();
        }
    });

    [Fact]
    public Task VideoEndedAndFsExitDeferFullscreenTeardownAndVideoEndedClearsTakeoverHold() => WithShell((shell, page, host) =>
    {
        var media = ConditioningControlPanel.Services.Browser.BrowserMediaSession.Shared;
        try
        {
            // Non-held fsExit releases takeover immediately but defers fullscreen teardown to Normal drain.
            media.ReplaceSession(ConditioningControlPanel.Services.Browser.BrowserMediaSession.MediaOwner.Autonomy, takeover: true);
            media.OnMediaPlaying(60);
            host.OnNativeFullscreenEntered();
            Dispatcher.UIThread.RunJobs(DispatcherPriority.Normal);
            var window = shell.BrowserTakeoverWindow;
            Assert.NotNull(window);

            shell.OnBrowserMediaMessage("{\"type\":\"fsExit\"}");
            Assert.False(media.IsTakeover);
            Assert.Same(window, shell.BrowserTakeoverWindow);
            Dispatcher.UIThread.RunJobs(DispatcherPriority.Normal);
            Assert.Null(shell.BrowserTakeoverWindow);
            Assert.Contains(host, page.BrowserContainer.Children);

            // Armed takeover holds fsExit, while videoEnded clears the hold and defers teardown to Normal drain.
            media.ReplaceSession(ConditioningControlPanel.Services.Browser.BrowserMediaSession.MediaOwner.Autonomy, takeover: true);
            media.OnMediaPlaying(60);
            shell.ArmTakeoverGestureRetry(host);
            host.OnNativeFullscreenEntered();
            Dispatcher.UIThread.RunJobs(DispatcherPriority.Normal);
            var takeoverWindow = shell.BrowserTakeoverWindow;
            Assert.NotNull(takeoverWindow);

            shell.OnBrowserMediaMessage("{\"type\":\"fsExit\"}");
            Dispatcher.UIThread.RunJobs(DispatcherPriority.Normal);
            Assert.Same(takeoverWindow, shell.BrowserTakeoverWindow);
            Assert.True(media.IsTakeover);

            shell.OnBrowserMediaMessage("{\"type\":\"videoEnded\"}");
            Assert.False(media.HoldsScreen);
            Assert.Same(takeoverWindow, shell.BrowserTakeoverWindow);
            Dispatcher.UIThread.RunJobs(DispatcherPriority.Normal);
            Assert.Null(shell.BrowserTakeoverWindow);
            Assert.Contains(host, page.BrowserContainer.Children);

            // videoEnded before a queued enter drains clears the takeover hold immediately, so a later exit is not held.
            shell.ArmTakeoverGestureRetry(host);
            host.OnNativeFullscreenEntered();
            Assert.Null(shell.BrowserTakeoverWindow);
            shell.OnBrowserMediaMessage("{\"type\":\"videoEnded\"}");
            host.OnNativeFullscreenEntered();
            host.OnNativeFullscreenExited();
            Dispatcher.UIThread.RunJobs(DispatcherPriority.Normal);
            Assert.Null(shell.BrowserTakeoverWindow);
            Assert.Contains(host, page.BrowserContainer.Children);
        }
        finally
        {
            media.OnMediaStopped("test");
            shell.CancelTakeoverGestureRetry();
        }
    });
}
