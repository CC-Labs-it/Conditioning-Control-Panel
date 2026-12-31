using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Headless;
using Avalonia.Platform;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Features;
using ConditioningControlPanel.Avalonia.Views.Windows;
using Xunit;
using Step = ConditioningControlPanel.Avalonia.Platform.LockCardDeadManSwitch.Step;

namespace CCP.Avalonia.Tests;

/// <summary>WPF LockCardWindow.xaml.cs:103-146 and :1332-1558: the lock card's dead-man's switch. A fake
/// clock and a fake "UI answered" probe drive it.</summary>
public sealed class LockCardDeadManSwitchTests
{
    private sealed class Rig
    {
        public long Clock;
        public Action? Pong;
        public Action? Recovery;
        public readonly List<(IntPtr Handle, OverlayBackend Backend)[]> Drops = new();
        public readonly List<string> Kills = new();
        public int Recovered;
        public bool ShuttingDown;
        public readonly LockCardDeadManSwitch Switch;

        // A ten-minute interval: the real thread starts on Register but never ticks during the test.
        public Rig(int intervalMs = 600_000) => Switch = new LockCardDeadManSwitch(
            clock: () => Clock,
            ping: pong => { Pong = pong; return true; },
            postRecovery: action => Recovery = action,
            drop: covers => Drops.Add(covers),
            kill: message => Kills.Add(message),
            shuttingDown: () => ShuttingDown,
            recovered: () => Recovered++,
            intervalMs: intervalMs);
    }

    [Fact]
    public void ARealWakeKeepsTheTimeAlreadySpentWaiting()
    {
        var rig = new Rig();
        var card = new object();
        rig.Switch.Register(card, new PlatformHandle((IntPtr)11, "HWND"));
        try
        {
            Assert.Equal(Step.Pinged, rig.Switch.Tick());
            rig.Clock = 8000;
            Assert.Equal(Step.Waiting, rig.Switch.Tick());
            // The awake clock stands still over a lid close.
            Assert.Equal(Step.Waiting, rig.Switch.Tick());
            rig.Clock += 2000;
            Assert.Equal(Step.Dropped, rig.Switch.Tick());
        }
        finally { rig.Switch.Unregister(card); }
    }

    [Fact]
    public void ThresholdsAreWpfs()
    {
        Assert.Equal(10_000, LockCardDeadManSwitch.WedgeMs);
        Assert.Equal(40_000, LockCardDeadManSwitch.FailFastMs);
        Assert.Equal("LockCardWindow dead-man's switch: UI thread wedged with a fullscreen topmost lock card up",
            LockCardDeadManSwitch.FailFastMessage);
    }

    [Fact]
    public void CoversDropAtTenSecondsNotBeforeAndTheKillComesAtForty()
    {
        var rig = new Rig();
        rig.Switch.Register(new object(), new PlatformHandle((IntPtr)11, "HWND"));
        rig.Switch.Register(new object(), new PlatformHandle((IntPtr)22, "XID"));
        rig.Switch.Register(new object(), new PlatformHandle((IntPtr)33, "headless-test"));

        Assert.Equal(Step.Pinged, rig.Switch.Tick());
        Assert.NotNull(rig.Pong);
        rig.Clock = LockCardDeadManSwitch.WedgeMs - 1;
        Assert.Equal(Step.Waiting, rig.Switch.Tick());
        Assert.Empty(rig.Drops);

        rig.Clock = LockCardDeadManSwitch.WedgeMs;
        Assert.Equal(Step.Dropped, rig.Switch.Tick());
        var drop = Assert.Single(rig.Drops);
        Assert.Contains(((IntPtr)11, OverlayBackend.Win32), drop);
        Assert.Contains(((IntPtr)22, OverlayBackend.X11), drop);
        // A handle no thread can hide is still counted: it keeps the kill rung live.
        Assert.Contains((IntPtr.Zero, OverlayBackend.None), drop);
        Assert.NotNull(rig.Recovery);

        rig.Clock = LockCardDeadManSwitch.FailFastMs - 1;
        Assert.Equal(Step.Waiting, rig.Switch.Tick());
        Assert.Single(rig.Drops);   // dropped once per wedge
        Assert.Empty(rig.Kills);

        rig.Clock = LockCardDeadManSwitch.FailFastMs;
        Assert.Equal(Step.Killed, rig.Switch.Tick());
        Assert.Equal(new[] { LockCardDeadManSwitch.FailFastMessage }, rig.Kills);
    }

    [Fact]
    public void AUiThatAnswersAgainResetsIt()
    {
        var rig = new Rig();
        rig.Switch.Register(new object(), new PlatformHandle((IntPtr)1, "HWND"));

        Assert.Equal(Step.Pinged, rig.Switch.Tick());
        rig.Clock = 9_000;
        rig.Pong!();   // the UI thread answered
        Assert.Equal(Step.Pinged, rig.Switch.Tick());   // a fresh ping at 9 s
        rig.Clock = 9_000 + LockCardDeadManSwitch.WedgeMs - 1;
        Assert.Equal(Step.Waiting, rig.Switch.Tick());
        rig.Clock = 9_000 + LockCardDeadManSwitch.WedgeMs;
        Assert.Equal(Step.Dropped, rig.Switch.Tick());

        // The UI thread is back: the Send-priority cleanup runs first and acknowledges the ping, so a
        // recovery near the 40 s mark never kills a healthy app off the stale clock.
        rig.Recovery!();
        Assert.Equal(1, rig.Recovered);
        rig.Clock = 9_000 + LockCardDeadManSwitch.FailFastMs + 1;
        Assert.Equal(Step.Pinged, rig.Switch.Tick());
        Assert.Empty(rig.Kills);

        // A second wedge is a new episode: drop first, never straight to the kill.
        rig.Clock += LockCardDeadManSwitch.FailFastMs;
        Assert.Equal(Step.Dropped, rig.Switch.Tick());
        Assert.Equal(2, rig.Drops.Count);
        Assert.Empty(rig.Kills);
    }

    [Fact]
    public void NoCardMeansNoPingAndShutdownEndsTheThread()
    {
        var rig = new Rig();
        Assert.Equal(Step.Idle, rig.Switch.Tick());
        Assert.Null(rig.Pong);
        Assert.False(rig.Switch.ThreadRunning);

        var card = new object();
        rig.Switch.Register(card, null);
        rig.ShuttingDown = true;
        Assert.Equal(Step.Exit, rig.Switch.Tick());
        Assert.Null(rig.Pong);
        rig.Switch.Unregister(card);
    }

    [Fact]
    public void ALastCardLeavingBeforeTheKillCancelsIt()
    {
        var rig = new Rig();
        var card = new object();
        rig.Switch.Register(card, new PlatformHandle((IntPtr)1, "HWND"));
        rig.Switch.Tick();
        rig.Clock = LockCardDeadManSwitch.WedgeMs;
        Assert.Equal(Step.Dropped, rig.Switch.Tick());
        rig.Switch.Unregister(card);
        rig.Clock = LockCardDeadManSwitch.FailFastMs;
        Assert.Equal(Step.Idle, rig.Switch.Tick());
        Assert.Empty(rig.Kills);
    }

    [Fact]
    public void ClosingTheLastCardStopsTheThread()
    {
        // A real thread on a short interval; the fake UI never answers and the fake clock never moves.
        var rig = new Rig(intervalMs: 10);
        object a = new(), b = new();
        rig.Switch.Register(a, null);
        rig.Switch.Register(b, null);
        Assert.True(rig.Switch.ThreadRunning);
        Assert.True(SpinWait.SpinUntil(() => rig.Pong != null, TimeSpan.FromSeconds(5)));

        rig.Switch.Unregister(a);
        Thread.Sleep(100);
        Assert.True(rig.Switch.ThreadRunning);   // one card is still up

        rig.Switch.Unregister(b);
        Assert.True(SpinWait.SpinUntil(() => !rig.Switch.ThreadRunning, TimeSpan.FromSeconds(5)));

        rig.Switch.Register(a, null);   // the next card starts it again
        Assert.True(rig.Switch.ThreadRunning);
        rig.Switch.Unregister(a);
        Assert.True(SpinWait.SpinUntil(() => !rig.Switch.ThreadRunning, TimeSpan.FromSeconds(5)));
        Assert.Empty(rig.Drops);
    }

    [Fact]
    public void EachBackendIsDroppedOffTheUiThreadAndOneFailureDoesNotStopTheRest()
    {
        var win32 = new List<IntPtr>();
        var x11 = new List<IntPtr[]>();
        LockCardDeadManSwitch.DropCovers(new[]
        {
            ((IntPtr)1, OverlayBackend.Win32),
            ((IntPtr)2, OverlayBackend.Win32),
            ((IntPtr)3, OverlayBackend.X11),
            ((IntPtr)4, OverlayBackend.X11),
            (IntPtr.Zero, OverlayBackend.None),
        }, h => { win32.Add(h); if (h == (IntPtr)1) throw new InvalidOperationException("one window fails"); },
            xids => x11.Add(xids), work => { work(); return Task.CompletedTask; });
        Assert.Equal(new[] { 1, 2 }, win32.Select(h => h.ToInt32()));
        Assert.Equal(new[] { 3, 4 }, Assert.Single(x11).Select(h => h.ToInt32()));
    }

    [Fact]
    public void EveryCardOnEveryScreenIsRegisteredAndForceCloseStandsItDown() => AvaloniaTestDispatcher.Run(() =>
    {
        if (Application.Current == null)
            ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp()
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
        var oldQuery = ScreenList.QueryOverride;
        var oldDual = CoreSettings.Current.DualMonitorEnabled;
        var left = MakeScreen(new PixelRect(0, 0, 1920, 1080), primary: true);
        var right = MakeScreen(new PixelRect(1920, 0, 1920, 1080), primary: false);
        ScreenList.QueryOverride = _ => new[] { left, right };
        CoreSettings.Current.DualMonitorEnabled = true;
        try
        {
            LockCardWindow.ForceCloseAll();
            Assert.Equal(0, LockCardDeadManSwitch.Cards.OpenCount);
            LockCardWindow.ShowOnAllMonitors("obey", 1, strictMode: true, isTest: true);
            var primary = LockCardWindow.Primary;
            Assert.NotNull(primary);
            Assert.Equal(2, LockCardDeadManSwitch.Cards.OpenCount);   // the mirror on the second screen too
            Assert.True(LockCardDeadManSwitch.Cards.IsRegistered(primary!));
            Assert.True(LockCardDeadManSwitch.Cards.ThreadRunning);

            LockCardWindow.ForceCloseAll();   // strict does not keep a card registered past panic
            Assert.Equal(0, LockCardDeadManSwitch.Cards.OpenCount);
        }
        finally
        {
            LockCardWindow.ForceCloseAll();
            ScreenList.QueryOverride = oldQuery;
            CoreSettings.Current.DualMonitorEnabled = oldDual;
        }
    });

    [Fact]
    public void TheRecoveryCleanupClosesEveryDroppedCardStrictIncluded() => AvaloniaTestDispatcher.Run(() =>
    {
        if (Application.Current == null)
            ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp()
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
        try
        {
            LockCardWindow.ForceCloseAll();
            LockCardWindow.ShowOnAllMonitors("obey", 1, strictMode: true, isTest: true);
            Assert.True(LockCardWindow.IsAnyOpen());
            LockCardWindow.EmergencyRecoveryCleanup();
            Assert.False(LockCardWindow.IsAnyOpen());
            Assert.Equal(0, LockCardDeadManSwitch.Cards.OpenCount);
        }
        finally { LockCardWindow.ForceCloseAll(); }
    });

    /// <summary>Every fullscreen cover this head can leave on a wedged UI thread names its wedge guard.</summary>
    [Theory]
    [InlineData("Views/Windows/LockCardWindow.axaml.cs", "LockCardDeadManSwitch.Cards.Register")]
    [InlineData("Views/Windows/BubbleCountWindow.axaml.cs", "BubbleCountWedgeWatchdog")]
    [InlineData("Views/Overlays/MandatoryVideoOverlay.cs", "VideoWedgeWatchdog")]
    public void EveryWedgeGuardedCoverStillReachesItsGuard(string file, string guard)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "CCP.Avalonia", "CCP.Avalonia.csproj"))) dir = dir.Parent;
        Assert.NotNull(dir);
        Assert.Contains(guard, File.ReadAllText(Path.Combine(dir!.FullName, "CCP.Avalonia", file)));
    }

    private static global::Avalonia.Platform.Screen MakeScreen(PixelRect bounds, bool primary)
    {
        // Same Avalonia 12.1 internals as LockCardMultiMonitorTests.MakeScreen.
        var screen = (global::Avalonia.Platform.Screen)Activator.CreateInstance(typeof(PlatformScreen),
            new object[] { new PlatformHandle(new IntPtr(bounds.X + 1), "headless-test") })!;
        typeof(global::Avalonia.Platform.Screen).GetProperty(nameof(global::Avalonia.Platform.Screen.Scaling))!.SetValue(screen, 1.0);
        typeof(global::Avalonia.Platform.Screen).GetProperty(nameof(global::Avalonia.Platform.Screen.Bounds))!.SetValue(screen, bounds);
        typeof(global::Avalonia.Platform.Screen).GetProperty(nameof(global::Avalonia.Platform.Screen.WorkingArea))!.SetValue(screen, bounds);
        typeof(global::Avalonia.Platform.Screen).GetProperty(nameof(global::Avalonia.Platform.Screen.IsPrimary))!.SetValue(screen, primary);
        return screen;
    }
}
