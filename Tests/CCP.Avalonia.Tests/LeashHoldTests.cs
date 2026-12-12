using System;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Controls.Leash;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Leash;
using F = ConditioningControlPanel.Avalonia.Views.Controls.FriendsDrawer;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>feat-leash-receipts-hold (WPF MainWindow.Leash.cs:308-358, LeashHoldRing.cs, LeashCutConfirmWindow.cs,
/// LeashHolderCard.cs SentSection): holding the panic key on a leash shows 5..1, a release before five seconds
/// never asks or cuts, five seconds asks, only Yes cuts; the panic itself still fires on the first press.</summary>
[Collection(RunsAloneCollection.Name)]
public sealed class LeashHoldTests
{
    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now = new(2026, 9, 26, 10, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class Targets : LeashCutSafety.ITargets
    {
        public bool LockdownActive => false;
        public void EndLockdown() { }
        public void DiscardLockdownRecovery() { }
        public bool RemoteActive => false;
        public void EndRemote() { }
        public bool StrictVideoRunning => false;
        public void StopVideo() { }
        public void ReleaseSafetySettings() { }
        public bool DropUnpushedLeashBookings() => false;
    }

    /// <summary>Holds for <paramref name="ms"/> on the shell's 250 ms clock (the X11 path: one press, then ticks).</summary>
    private static void Hold(MainShellWindow shell, Clock clock, int ms)
    {
        shell.OnX11PanicPress();                        // the X11 listener's press: panic (off here), then the hold
        Dispatcher.UIThread.RunJobs();
        for (int t = 250; t <= ms; t += 250)
        {
            clock.Now = clock.Now.AddMilliseconds(250);
            shell.LeashHoldClockTick();
        }
        Dispatcher.UIThread.RunJobs();
    }

    private static void Release(Clock clock)
    {
        X11PanicKey.PanicReleased!();                   // what the X11 listener raises on the raw key-up
        Dispatcher.UIThread.RunJobs();
        clock.Now = clock.Now.AddSeconds(5);
    }

    /// <summary>The tests own every hold tick (stepped clock + LeashHoldClockTick). The shell's real 250 ms
    /// DispatcherTimer would otherwise fire inside a RunJobs under CI load: after the 5 s ask the hold is
    /// still held, so one wall-clock tick plays a fifth "leash-tick" (gate flake 2026-10-25).</summary>
    private static readonly TimeSpan Parked = TimeSpan.FromDays(1);

    private static void Click(Button b)
    {
        b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
    }

    [Fact]
    public void LeashOff_EndsRepeatHold_AndCloseUnsubscribes() => AvaloniaTestDispatcher.Run(() =>
    {
        if (Application.Current is null)
            AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>()
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        var oldSettings = CoreSettings.ServiceProvider;
        var settings = new SettingsService();
        CoreSettings.ServiceProvider = () => settings;
        var (oldSvc, oldClock, oldInterval) = (LeashHead.Service, MainShellWindow.LeashHoldTime, MainShellWindow.LeashHoldClockInterval);
        var clock = new Clock();
        var svc = new LeashService(new LeashHeadTests.NoLeashWire(), () => "u_me");
        svc.ApplyBlock(LeashHeadTests.BlockWithPunishment());
        (LeashHead.Service, MainShellWindow.LeashHoldTime, MainShellWindow.LeashHoldClockInterval) = (svc, clock, Parked);
        var field = typeof(LeashHead).GetField("LeashedChanged", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!;
        var before = (Action<bool>?)field.GetValue(null);
        MainShellWindow? shell = null;
        try
        {
            shell = new MainShellWindow();
            shell.Show();
            Dispatcher.UIThread.RunJobs();
            shell.LeashHoldPressed();
            clock.Now += TimeSpan.FromMilliseconds(250);
            shell.LeashHoldPressed();
            Assert.True(shell.LeashHoldHeld);
            Assert.True(LeashHoldRing.IsShown);
            LeashHead.Service = null;
            ((Action<bool>?)field.GetValue(null))?.Invoke(false);
            Dispatcher.UIThread.RunJobs();
            Assert.False(shell.LeashHoldHeld);
            Assert.False(LeashHoldRing.IsShown);
            clock.Now += TimeSpan.FromMilliseconds(250);
            shell.LeashHoldPressed();
            Assert.False(LeashHoldRing.IsShown);
            Assert.Null(LeashCutConfirmWindow.Current);
            shell.Close();
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(before, (Action<bool>?)field.GetValue(null));
        }
        finally
        {
            shell?.Close();
            LeashHoldRing.Dismiss();
            (LeashHead.Service, MainShellWindow.LeashHoldTime, MainShellWindow.LeashHoldClockInterval) = (oldSvc, oldClock, oldInterval);
            CoreSettings.ServiceProvider = oldSettings;
        }
    });

    [Fact]
    public void HeldPanicKey_ReleaseEarlyNeverAsks_FiveSecondsAsks_OnlyYesCuts() => AvaloniaTestDispatcher.Run(() =>
    {
        if (Application.Current is null)
            AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>()
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
        var settings = new SettingsService();
        CoreSettings.ServiceProvider = () => settings;
        (CoreSettings.Current.Welcomed, CoreSettings.Current.HasAcceptedAgeVerification, CoreSettings.Current.PanicKeyEnabled) = (true, true, false);
        var (oldSvc, oldTime, oldReleased) = (LeashHead.Service, MainShellWindow.LeashHoldTime, X11PanicKey.PanicReleased);
        var (oldKeyDown, oldInterval) = (MainShellWindow.LeashHoldKeyDown, MainShellWindow.LeashHoldClockInterval);
        MainShellWindow.LeashHoldClockInterval = Parked;
        bool keyDown = true;
        MainShellWindow.LeashHoldKeyDown = () => keyDown;
        var (oldTargets, oldUi) = (LeashCutSafety.LiveTargets, LeashCutSafety.RunOnUi);
        var clock = new Clock();
        var svc = new LeashService(new LeashHeadTests.NoLeashWire(), () => "u_me");
        svc.ApplyBlock(LeashHeadTests.BlockWithPunishment());
        (LeashHead.Service, MainShellWindow.LeashHoldTime) = (svc, clock);
        (LeashCutSafety.LiveTargets, LeashCutSafety.RunOnUi) = (new Targets(), a => a());
        MainShellWindow? shell = null;
        try
        {
            shell = new MainShellWindow();              // the ctor wires the hold (InitializeLeashHold)
            shell.Show();
            Dispatcher.UIThread.RunJobs();

            // 4.75 s: the ring counts down to 1; the key comes up; nothing is asked, nothing is cut.
            Hold(shell, clock, 2000);
            Assert.True(LeashHoldRing.IsShown);
            Assert.Equal(3, LeashHoldRing.Number);
            Hold2(shell, clock);
            Assert.Equal(1, LeashHoldRing.Number);
            Release(clock);
            Assert.False(LeashHoldRing.IsShown);
            Assert.Null(LeashCutConfirmWindow.Current);
            Assert.NotNull(svc.Snapshot.Me);

            // A lost key-up (focus left for a native Wayland window): the next tick reads the key as up,
            // the hold ends, and six seconds later nothing has asked.
            Hold(shell, clock, 2000);
            Assert.True(LeashHoldRing.IsShown);
            keyDown = false;
            Hold2(shell, clock);
            Assert.False(LeashHoldRing.IsShown);
            Assert.Null(LeashCutConfirmWindow.Current);
            keyDown = true;
            clock.Now = clock.Now.AddSeconds(5);

            // Five seconds: the question, ring gone. No keeps the leash.
            var (oldAudio, oldArt, oldSuppressed) = (CoreAudio.PlayOneShotProvider, CoreModArt.AudioOverridePathProvider, CoreAudio.IsOutputSuppressedProvider);
            var cue = System.IO.Path.GetTempFileName();
            var sounds = new System.Collections.Generic.List<string>();
            try
            {
                CoreSettings.Current.MasterVolume = 100;
                CoreAudio.IsOutputSuppressedProvider = () => false;
                CoreModArt.AudioOverridePathProvider = _ => cue;
                CoreAudio.PlayOneShotProvider = (_, volume, tag, _, _) => { Assert.Equal(0.10f, volume); sounds.Add(tag); };
                Hold(shell, clock, 5000);
                Assert.Equal(new[] { "leash-tick", "leash-tick", "leash-tick", "leash-tick" }, sounds);
            }
            finally
            {
                (CoreAudio.PlayOneShotProvider, CoreModArt.AudioOverridePathProvider, CoreAudio.IsOutputSuppressedProvider) = (oldAudio, oldArt, oldSuppressed);
                System.IO.File.Delete(cue);
            }
            Assert.False(LeashHoldRing.IsShown);
            var ask = LeashCutConfirmWindow.Current!;
            Assert.NotNull(ask);
            Assert.Equal(Loc.GetF("leash_cut_confirm_body", "Vex"), ask.GetLogicalDescendants().OfType<TextBlock>().ElementAt(1).Text);
            Assert.Equal(Color.FromRgb(0x3A, 0x1F, 0x66), ((ISolidColorBrush)ask.NoButton.Resources["ButtonBackgroundPointerOver"]!).Color);
            Assert.Same(F.Pink, ask.YesButton.Resources["ButtonBackgroundPointerOver"]);
            Assert.Same(ask.YesButton.Foreground, ask.YesButton.Resources["ButtonForegroundPressed"]);
            var key = new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter };
            ask.RaiseEvent(key);
            Assert.True(key.Handled);
            Assert.Same(ask, LeashCutConfirmWindow.Current);
            Click(ask.NoButton);
            Release(clock);
            Assert.Null(LeashCutConfirmWindow.Current);
            Assert.NotNull(svc.Snapshot.Me);

            // Five seconds again: Yes cuts.
            Hold(shell, clock, 5000);
            // The existing cut path must close even a locked punishment before cutting.
            var oldWeb = LeashPunishWindow.CreateWeb;
            try
            {
                LeashPunishWindow.CreateWeb = false;
                Assert.True(LeashPunishWindow.OpenUrl("https://example.invalid", "Vex", true));
                Click(LeashCutConfirmWindow.Current!.YesButton);
                Assert.Null(LeashPunishWindow.Current);
            }
            finally { LeashPunishWindow.CloseNow(); LeashPunishWindow.CreateWeb = oldWeb; }
            Release(clock);
            Assert.Null(svc.Snapshot.Me);

            // Off the leash a hold shows nothing and asks nothing.
            Hold(shell, clock, 6000);
            Assert.False(LeashHoldRing.IsShown);
            Assert.Null(LeashCutConfirmWindow.Current);
        }
        finally
        {
            LeashCutConfirmWindow.Current?.Close();
            LeashHoldRing.Dismiss();
            shell?.Close();
            (LeashHead.Service, MainShellWindow.LeashHoldTime) = (oldSvc, oldTime);
            X11PanicKey.PanicReleased = oldReleased;
            (MainShellWindow.LeashHoldKeyDown, MainShellWindow.LeashHoldClockInterval) = (oldKeyDown, oldInterval);
            (LeashCutSafety.LiveTargets, LeashCutSafety.RunOnUi) = (oldTargets, oldUi);
            CoreSettings.ServiceProvider = null;
        }
    });

    [Fact]
    public void PortalHold_UsesReleaseRatherThanX11State_AndOnlyAsksAfterFiveSeconds() => AvaloniaTestDispatcher.Run(() =>
    {
        if (Application.Current is null)
            AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>()
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        var oldSettings = CoreSettings.ServiceProvider;
        var settings = new SettingsService();
        CoreSettings.ServiceProvider = () => settings;
        CoreSettings.Current.PanicKeyEnabled = false;
        CoreSettings.Current.MasterVolume = 0;
        var (oldSvc, oldClock, oldKey, oldInterval) = (LeashHead.Service, MainShellWindow.LeashHoldTime, MainShellWindow.LeashHoldKeyDown, MainShellWindow.LeashHoldClockInterval);
        var clock = new Clock();
        var svc = new LeashService(new LeashHeadTests.NoLeashWire(), () => "u_me");
        svc.ApplyBlock(LeashHeadTests.BlockWithPunishment());
        (LeashHead.Service, MainShellWindow.LeashHoldTime, MainShellWindow.LeashHoldKeyDown, MainShellWindow.LeashHoldClockInterval) = (svc, clock, () => false, Parked);
        MainShellWindow? shell = null;
        try
        {
            shell = new MainShellWindow();
            // A portal that has never sent Deactivated: the hold falls back to X11 key state (here: up),
            // so a press with no release can never ask.
            PortalPanicShortcut.SetSessionForTests("/test/session", null);
            shell.OnPortalPanicPressed();
            for (int t = 250; t <= 6000; t += 250) { clock.Now += TimeSpan.FromMilliseconds(250); shell.LeashHoldClockTick(); }
            Assert.Null(LeashCutConfirmWindow.Current);
            Assert.False(LeashHoldRing.IsShown);
            // The compositor proves it reports release: from now on only Deactivated ends a portal hold.
            PortalPanicShortcut.Route("/test/session", "panic", false, () => { }, () => { });
            clock.Now += TimeSpan.FromSeconds(2);
            shell.OnPortalPanicPressed();
            for (int t = 250; t <= 2000; t += 250) { clock.Now += TimeSpan.FromMilliseconds(250); shell.LeashHoldClockTick(); }
            X11PanicKey.PanicReleased?.Invoke(); // focus transfer synthesizes an XWayland release
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(3, LeashHoldRing.Number); // only portal Deactivated ends this hold.
            shell.OnPortalPanicReleased();
            clock.Now += TimeSpan.FromSeconds(6);
            shell.LeashHoldClockTick();
            Assert.False(LeashHoldRing.IsShown);
            Assert.Null(LeashCutConfirmWindow.Current);
            shell.OnPortalPanicPressed();
            for (int t = 250; t <= 5000; t += 250) { clock.Now += TimeSpan.FromMilliseconds(250); shell.LeashHoldClockTick(); }
            Assert.NotNull(LeashCutConfirmWindow.Current);
            Assert.NotNull(svc.Snapshot.Me);
            Click(LeashCutConfirmWindow.Current!.NoButton);
            shell.OnPortalPanicReleased();
            Assert.NotNull(svc.Snapshot.Me);
        }
        finally
        {
            LeashCutConfirmWindow.Current?.Close();
            LeashHoldRing.Dismiss();
            shell?.Close();
            PortalPanicShortcut.SetSessionForTests(null, null);
            (LeashHead.Service, MainShellWindow.LeashHoldTime, MainShellWindow.LeashHoldKeyDown, MainShellWindow.LeashHoldClockInterval) = (oldSvc, oldClock, oldKey, oldInterval);
            CoreSettings.ServiceProvider = oldSettings;
        }
    });

    /// <summary>A leashed shell with a bound test portal session (no D-Bus) and the X11 key state <paramref name="key"/>.</summary>
    private static void WithPortalShell(Func<bool?> key, Action<MainShellWindow, Clock> body) => AvaloniaTestDispatcher.Run(() =>
    {
        if (!OperatingSystem.IsLinux()) return;   // the GlobalShortcuts portal and the hold clock are Linux-only
        if (Application.Current is null)
            AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>()
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        var oldSettings = CoreSettings.ServiceProvider;
        var settings = new SettingsService();
        CoreSettings.ServiceProvider = () => settings;
        (CoreSettings.Current.PanicKeyEnabled, CoreSettings.Current.MasterVolume) = (false, 0);
        var (oldSvc, oldClock, oldKey, oldInterval) = (LeashHead.Service, MainShellWindow.LeashHoldTime, MainShellWindow.LeashHoldKeyDown, MainShellWindow.LeashHoldClockInterval);
        var clock = new Clock();
        var svc = new LeashService(new LeashHeadTests.NoLeashWire(), () => "u_me");
        svc.ApplyBlock(LeashHeadTests.BlockWithPunishment());
        (LeashHead.Service, MainShellWindow.LeashHoldTime, MainShellWindow.LeashHoldKeyDown, MainShellWindow.LeashHoldClockInterval) = (svc, clock, key, Parked);
        MainShellWindow? shell = null;
        var oldTeardown = PanicWatchdog.Teardown;
        PanicWatchdog.Teardown = () => { };           // a slow first press must not run the real teardown off-thread
        try
        {
            shell = new MainShellWindow();
            Dispatcher.UIThread.RunJobs();            // the ctor's queued work runs here, not inside a later test's hold
            PortalPanicShortcut.SetSessionForTests("/test/session", null);
            body(shell, clock);
        }
        finally
        {
            LeashCutConfirmWindow.Current?.Close();
            LeashHoldRing.Dismiss();
            shell?.LeashHoldReleased();               // a never-shown window raises no Closed, so stop its clock here
            shell?.Close();
            Dispatcher.UIThread.RunJobs();
            PortalPanicShortcut.SetSessionForTests(null, null);
            PanicWatchdog.Teardown = oldTeardown;
            ConditioningControlPanel.Services.Safety.PanicAftermath.EndQuiet();
            (LeashHead.Service, MainShellWindow.LeashHoldTime, MainShellWindow.LeashHoldKeyDown, MainShellWindow.LeashHoldClockInterval) = (oldSvc, oldClock, oldKey, oldInterval);
            CoreSettings.ServiceProvider = oldSettings;
        }
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void HoldHeardOnBothRoutes_KeepsThePortal_AndStillAsks(bool x11First) => WithPortalShell(() => true, (shell, clock) =>
    {
        // PR #4442: dropping the portal's echo also dropped the hold's portal ownership, so the idle poll
        // closed the grab at 2 s, the hold ended with the key still down and the cut was never offered.
        CoreSettings.Current.PanicKeyEnabled = true;
        shell.PanicRouteClock = () => 1000;
        PortalPanicShortcut.SetSessionForTests("/test/session", shell.OnPortalPanicReleased);
        Action portal = () => PortalPanicShortcut.Route("/test/session", "panic", true, shell.OnPortalPanicActivated, shell.OnPortalPanicReleased, clock.Now.UtcDateTime);
        if (x11First) { shell.OnX11PanicPress(); portal(); } else { portal(); shell.OnX11PanicPress(); }
        Dispatcher.UIThread.RunJobs();
        Assert.True(MainShellWindow.PortalHoldLive);
        Assert.False(LeashHoldRing.IsShown);          // a tap shows no ring: the echo is not a repeat
        for (int t = 250; t <= 2000; t += 250) { clock.Now += TimeSpan.FromMilliseconds(250); shell.LeashHoldClockTick(); }
        MainShellWindow.ReleasePortalWhenUnused();    // the 2 s poll, with no effect left running
        Dispatcher.UIThread.RunJobs();
        Assert.True(PortalPanicShortcut.IsBound);
        Assert.True(LeashHoldRing.IsShown);
        for (int t = 2250; t <= 5500; t += 250) { clock.Now += TimeSpan.FromMilliseconds(250); shell.LeashHoldClockTick(); }
        Dispatcher.UIThread.RunJobs();
        Assert.NotNull(LeashCutConfirmWindow.Current);
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void PressHeardOnBothRoutes_IsWatchedWhicheverRouteWon(bool x11First) => WithPortalShell(() => true, (shell, clock) =>
    {
        // PR #4442: only the X11 route armed the watchdog, so a portal win left a wedged UI with no fallback.
        CoreSettings.Current.PanicKeyEnabled = true;
        shell.PanicRouteClock = () => 1000;
        var fired = new System.Threading.ManualResetEventSlim();
        var old = PanicWatchdog.Teardown;
        PanicWatchdog.Teardown = fired.Set;
        try
        {
            if (x11First) { shell.OnX11PanicPress(); shell.OnPortalPanicActivated(); }
            else { shell.OnPortalPanicActivated(); shell.OnX11PanicPress(); }
            // This thread is the UI thread and does not pump, so the queued press never runs.
            Assert.True(fired.Wait(PanicWatchdog.Timeout + TimeSpan.FromSeconds(8)));
        }
        finally
        {
            Dispatcher.UIThread.RunJobs();       // the press was left queued: run it before its hold state leaks
            shell.LeashHoldReleased();
            PanicWatchdog.Teardown = old;
        }
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ProvenPortalHold_HeardOnBothRoutes_OnlyDeactivatedEndsIt(bool x11First) => WithPortalShell(() => false, (shell, clock) =>
    {
        // Real desktops send Deactivated, so a hold both routes heard is the portal's: X11's release and key
        // state are ignored, or a focus change to a Wayland window would end it with the key still down.
        CoreSettings.Current.PanicKeyEnabled = true;
        shell.PanicRouteClock = () => 1000;
        PortalPanicShortcut.SetSessionForTests("/test/session", shell.OnPortalPanicReleased);
        Action<bool> route = pressed => PortalPanicShortcut.Route("/test/session", "panic", pressed, shell.OnPortalPanicActivated, shell.OnPortalPanicReleased, clock.Now.UtcDateTime);
        route(false);                                 // the portal has proven it reports release
        if (x11First) { shell.OnX11PanicPress(); route(true); } else { route(true); shell.OnX11PanicPress(); }
        Dispatcher.UIThread.RunJobs();
        X11PanicKey.PanicReleased?.Invoke();
        Dispatcher.UIThread.RunJobs();
        for (int t = 250; t <= 1000; t += 250) { clock.Now += TimeSpan.FromMilliseconds(250); shell.LeashHoldClockTick(); }
        Assert.True(MainShellWindow.PortalHoldLive);
        route(false);
        Assert.False(MainShellWindow.PortalHoldLive);
    });

    [Fact]
    public void AnEchoThatOvertakesTheX11HoldStep_ShowsNoRing() => WithPortalShell(() => true, (shell, clock) =>
    {
        // The echo is posted from the D-Bus thread and can land before the X11 thread posts its hold step.
        shell.OnPortalEchoPressed();
        shell.OnX11HoldPressed();
        Dispatcher.UIThread.RunJobs();
        Assert.False(LeashHoldRing.IsShown);
        Assert.True(MainShellWindow.PortalHoldLive);
    });

    [Fact]
    public void APortalPressWhoseStopPassThrows_StillStartsTheHold() => WithPortalShell(() => true, (shell, clock) =>
    {
        // XInput2's report of this press was dropped as an echo, so this is the only route that can start it.
        Assert.Throws<InvalidOperationException>(() => shell.RunPortalPress(() => throw new InvalidOperationException("stop pass")));
        Assert.True(MainShellWindow.PortalHoldLive);
    });

    [Fact]
    public void X11Hold_LostKeyStateDismissesAndNeverAsks_NextProvenHoldStillWorks()
    {
        if (!OperatingSystem.IsLinux()) return;
        // The shell uses Windows-only font names; the shared setup maps them to the bundled font.
        AvaloniaTestDispatcher.Run(AmbientBeatLoopsTests.Setup);
        bool? keyDown = true;
        WithPortalShell(() => keyDown, (shell, clock) =>
        {
            shell.OnX11PanicPress();
            Dispatcher.UIThread.RunJobs();
            for (int t = 250; t <= 2000; t += 250) { clock.Now += TimeSpan.FromMilliseconds(250); shell.LeashHoldClockTick(); }
            Assert.True(LeashHoldRing.IsShown);

            // The key-up may be lost when X11 becomes unavailable. Unknown is not proof of a hold.
            keyDown = null;
            clock.Now += TimeSpan.FromMilliseconds(250);
            shell.LeashHoldClockTick();
            Assert.False(LeashHoldRing.IsShown);
            for (int t = 500; t <= 6000; t += 250) { clock.Now += TimeSpan.FromMilliseconds(250); shell.LeashHoldClockTick(); }
            Assert.Null(LeashCutConfirmWindow.Current);

            keyDown = true;
            shell.OnX11PanicPress();
            Dispatcher.UIThread.RunJobs();
            for (int t = 250; t <= 5000; t += 250) { clock.Now += TimeSpan.FromMilliseconds(250); shell.LeashHoldClockTick(); }
            Assert.NotNull(LeashCutConfirmWindow.Current);
            Click(LeashCutConfirmWindow.Current!.NoButton);
            shell.LeashHoldReleased();
        });
    }

    [Fact]
    public void UnprovenPortalHold_NoX11Listener_EndsOnFirstTick_NeverAsks() => WithPortalShell(() => null, (shell, clock) =>
    {
        // A portal that never sent Deactivated, and no X11 listener (key state unknown): treat as released.
        shell.OnPortalPanicPressed();
        Assert.True(MainShellWindow.KeepPortalBound);
        for (int t = 250; t <= 6000; t += 250) { clock.Now += TimeSpan.FromMilliseconds(250); shell.LeashHoldClockTick(); }
        Dispatcher.UIThread.RunJobs();
        Assert.Null(LeashCutConfirmWindow.Current);
        Assert.False(LeashHoldRing.IsShown);
        Assert.False(MainShellWindow.PortalHoldLive);
        Assert.False(MainShellWindow.KeepPortalBound); // decision C: no effects or live hold.
    });

    [Fact]
    public void LostDeactivated_HoldEnds_PortalNoLongerKeptBound_NextPressStillPanics() => WithPortalShell(() => false, (shell, clock) =>
    {
        var presses = 0;
        Action down = () => { presses++; shell.OnPortalPanicPressed(); };
        PortalPanicShortcut.Route("/test/session", "panic", true, down, () => { }, clock.Now.UtcDateTime);
        Assert.True(PortalPanicShortcut.IsHeld);
        Assert.True(MainShellWindow.KeepPortalBound);   // a live hold keeps the session until it ends
        clock.Now += TimeSpan.FromMilliseconds(250);
        shell.LeashHoldClockTick();                     // X11 says up; no Deactivated ever arrives
        Assert.True(PortalPanicShortcut.IsHeld);        // the portal still believes it is held ...
        Assert.False(MainShellWindow.PortalHoldLive);  // ... but the stale IsHeld never extends the hold
        Assert.False(MainShellWindow.KeepPortalBound);  // a leash alone never retains the consuming grab
        PortalPanicShortcut.Route("/test/session", "panic", true, down, () => { }, (clock.Now + LeashHoldToCut.RepeatGap * 2).UtcDateTime);
        Assert.Equal(2, presses);                       // the panic key never goes dead
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DisablingPanicDuringPortalHold_PreservesLeashEscape(bool lockdown) => WithPortalShell(() => false, (shell, clock) =>
    {
        var s = CoreSettings.Current;
        var ld = LockdownService.Current = new LockdownService();
        s.PanicKeyEnabled = true;
        s.LockdownDisablePanicKey = true;
        s.LockdownForceStrictLock = false;
        Dispatcher.UIThread.RunJobs();
        // Real unbind calls this release callback: a premature close must end the hold and fail.
        PortalPanicShortcut.SetSessionForTests("/test/session", shell.OnPortalPanicReleased);
        PortalPanicShortcut.Route("/test/session", "panic", false, () => { }, shell.OnPortalPanicReleased);
        PortalPanicShortcut.Route("/test/session", "panic", true, shell.OnPortalPanicPressed, shell.OnPortalPanicReleased, clock.Now.UtcDateTime);
        Assert.True(PortalPanicShortcut.IsHeld);
        for (int t = 250; t <= 2000; t += 250) { clock.Now += TimeSpan.FromMilliseconds(250); shell.LeashHoldClockTick(); }
        Assert.Equal(3, LeashHoldRing.Number);
        try
        {
            if (lockdown) ld.Activate(TimeSpan.FromMinutes(30));
            else s.PanicKeyEnabled = false;
            Dispatcher.UIThread.RunJobs();
            Assert.False(s.PanicKeyEnabled);
            Assert.True(PortalPanicShortcut.IsBound);
            Assert.True(MainShellWindow.PortalHoldLive);
            MainShellWindow.ReleasePortalWhenUnused();
            Assert.True(PortalPanicShortcut.IsBound);

            for (int t = 2250; t <= 5000; t += 250) { clock.Now += TimeSpan.FromMilliseconds(250); shell.LeashHoldClockTick(); }
            Assert.NotNull(LeashCutConfirmWindow.Current);
            Assert.NotNull(LeashHead.Service!.Snapshot.Me); // a hold asks; it never cuts without Yes.
            LeashCutConfirmWindow.Current!.Close();
            shell.OnPortalPanicReleased();
            MainShellWindow.ReleasePortalWhenUnused();
            Assert.NotNull(LeashHead.Service!.Snapshot.Me); // still leashed, but the live hold ended.
            Assert.False(PortalPanicShortcut.IsBound); // decision C: give Escape back to other apps.
        }
        finally { ld.Deactivate(); }
    });

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void LeashedEffectsKeepPortalWhenPanicIsDisabled(bool lockdown, bool disableBeforeEffect) =>
        WithPortalShell(() => false, (shell, clock) =>
    {
        var s = CoreSettings.Current;
        var ld = LockdownService.Current = new LockdownService();
        s.PanicKeyEnabled = true;
        s.LockdownDisablePanicKey = true;
        s.LockdownForceStrictLock = false;
        Dispatcher.UIThread.RunJobs();
        PortalPanicShortcut.UnbindAsync().GetAwaiter().GetResult(); // discard the helper's seeded session.
        int binds = 0;
        PortalPanicShortcut.BindForTests = (_, up) =>
        {
            binds++;
            PortalPanicShortcut.SetSessionForTests("/test/leashed-effects", up);
            // The desktop bound the asked key: a different trigger is the #1752 wrong-key path, which lets the grab go.
            return System.Threading.Tasks.Task.FromResult<string?>(MainShellWindow.PortalKeyForTest);
        };
        void Disable()
        {
            if (lockdown) ld.Activate(TimeSpan.FromMinutes(30));
            else s.PanicKeyEnabled = false;
            Dispatcher.UIThread.RunJobs();
        }
        try
        {
            Assert.NotNull(LeashHead.Service!.Snapshot.Me);
            Assert.False(MainShellWindow.PortalHoldLive); // no in-progress hold can mask a lost route.
            if (disableBeforeEffect) Disable();
            CoreFlash.Start();
            MainShellWindow.StartEffect(() => { });
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(1, binds); // also covers starting an effect with panic already disabled.
            Assert.True(PortalPanicShortcut.IsBound);
            if (!disableBeforeEffect) Disable();
            Assert.False(s.PanicKeyEnabled);
            Assert.True(CoreFlash.IsRunning);
            Assert.True(PortalPanicShortcut.IsBound); // settings/Lockdown sync must preserve the route.
            MainShellWindow.ReleasePortalWhenUnused();
            Assert.True(PortalPanicShortcut.IsBound); // the periodic poll must preserve it too.

            CoreFlash.Stop();
            MainShellWindow.ReleasePortalWhenUnused();
            Assert.NotNull(LeashHead.Service.Snapshot.Me);
            Assert.False(MainShellWindow.PortalHoldLive);
            Assert.False(PortalPanicShortcut.IsBound); // decision C: no effects/hold, even still leashed.
        }
        finally
        {
            CoreFlash.Stop();
            MainShellWindow.ReleasePortalWhenUnused();
            PortalPanicShortcut.BindForTests = null;
            ld.Deactivate();
            Dispatcher.UIThread.RunJobs();
            MainShellWindow.ResetPortalForTests();   // no portal static outlives the test (#1752 CI)
        }
    });

    /// <summary>Continues a running hold from 2 s to 4.75 s.</summary>
    private static void Hold2(MainShellWindow shell, Clock clock)
    {
        for (int t = 2250; t <= 4750; t += 250)
        {
            clock.Now = clock.Now.AddMilliseconds(250);
            shell.LeashHoldClockTick();
        }
        Dispatcher.UIThread.RunJobs();
    }

    /// <summary>The X11 listener's routing: the bound key's press still runs the panic on the first press;
    /// its release only ends a hold; any other key does neither.</summary>
    [Fact]
    public void X11Route_PanicFiresOnTheFirstPress_ReleaseOnlyEndsTheHold()
    {
        var old = X11PanicKey.PanicReleased;
        var oldCode = X11PanicKey.BoundKeycode;
        int presses = 0, releases = 0;
        try
        {
            X11PanicKey.PanicReleased = () => releases++;
            X11PanicKey.BindKeycodeForTest(9);
            Assert.True(X11PanicKey.Route(true, 9, () => presses++));
            Assert.Equal((1, 0), (presses, releases));
            Assert.True(X11PanicKey.Route(false, 9, () => presses++));
            Assert.Equal((1, 1), (presses, releases));
            Assert.False(X11PanicKey.Route(true, 10, () => presses++));
            Assert.Equal((1, 1), (presses, releases));
        }
        finally { X11PanicKey.PanicReleased = old; X11PanicKey.BindKeycodeForTest(oldCode); }
    }

    /// <summary>WPF SentSection/SentRow: nothing until the server speaks receipts; then the newest four rows,
    /// each with its lit step dots, step word and kind tag.</summary>
    [Fact]
    public void SentList_DrawsNothingWithoutReceipts_ThenFourRowsWithSteps() => AvaloniaTestDispatcher.Run(() =>
    {
        Assert.Null(LeashSentList.For(null, "u_vex"));
        Assert.Null(LeashSentList.For(new LeashService(new LeashHeadTests.NoLeashWire(), () => "u_me"), "u_vex"));
        var now = DateTimeOffset.UtcNow;
        var items = Enumerable.Range(0, 6).Select(i =>
            new LeashSentItem("l" + i, LeashItemKind.Punish, "u_vex", null, i == 0 ? LeashStep.Seen : LeashStep.Sent, now.AddMinutes(-i), now.AddMinutes(-i))
            { Punish = PunishKind.Lines, Size = 3, SeenAt = i == 0 ? now : null }).ToList();
        var list = new LeashSentList(items, now);
        var rows = list.Children.OfType<Grid>().ToList();
        Assert.Equal(4, rows.Count);
        Assert.Equal("leash-sent-row:punish:seen", rows[0].Tag);
        var dots = rows[0].GetLogicalDescendants().OfType<Ellipse>().Select(e => (string)e.Tag!).ToArray();
        Assert.Equal(new[] { "leash-step-dot:0:on", "leash-step-dot:1:on", "leash-step-dot:2:on", "leash-step-dot:3:off" }, dots);
        var word = rows[0].GetLogicalDescendants().OfType<TextBlock>().Single(t => (string?)t.Tag == "leash-step-word");
        Assert.Equal(Loc.Get("leash_step_seen"), word.Text);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RaceShellEscape_HoldsUntilItsKeyUp_ThenTheProbeWhenTheShellLetsGo(bool focusLost) => WithPortalShell(() => true, (shell, clock) =>
    {
        if (!OperatingSystem.IsLinux()) return;
        using var p = LinuxRaceHostTests.StartCat();
        var (provider, key) = (ConditioningControlPanel.Avalonia.Views.Games.LinuxRaceHost.Shell, CoreSettings.Current.PanicKey);
        var host = new ConditioningControlPanel.Avalonia.Views.Games.LinuxRaceHost(new ConditioningControlPanel.Avalonia.Views.Games.GameWindow(), p, _ => { }, () => false);
        try
        {
            (CoreSettings.Current.PanicKey, ConditioningControlPanel.Avalonia.Views.Games.LinuxRaceHost.Shell) = ("Escape", () => shell);
            void Press(int seq) { host.ReadFrame(new Newtonsoft.Json.Linq.JObject { ["type"] = "shell-escape", ["sequence"] = seq, ["displayBackend"] = "wayland" }); Dispatcher.UIThread.RunJobs(); }
            Press(1);
            X11PanicKey.PanicReleased?.Invoke(); Dispatcher.UIThread.RunJobs();   // XWayland's synthesized release is not this key's
            for (int t = 250; t <= 2000; t += 250) { clock.Now += TimeSpan.FromMilliseconds(250); shell.LeashHoldClockTick(); }
            Assert.True(LeashHoldRing.IsShown);
            host.Receive(new Newtonsoft.Json.Linq.JObject { ["type"] = "shell-escape-up" });
            Assert.False(LeashHoldRing.IsShown);
            Press(2);   // Escape down again, then the shell lets go of it without a key-up: the key probe carries the hold
            if (focusLost) host.Receive(new Newtonsoft.Json.Linq.JObject { ["type"] = "shell-focus", ["active"] = false });
            else { host.Dispose(); host.Dispose(); Assert.Null(ConditioningControlPanel.Avalonia.Views.Games.LinuxRaceHost.Current); }
            for (int t = 250; t <= 5000; t += 250) { clock.Now += TimeSpan.FromMilliseconds(250); shell.LeashHoldClockTick(); }
            Assert.NotNull(LeashCutConfirmWindow.Current);
        }
        finally { host.Dispose(); (ConditioningControlPanel.Avalonia.Views.Games.LinuxRaceHost.Shell, CoreSettings.Current.PanicKey) = (provider, key); }
    });
}
