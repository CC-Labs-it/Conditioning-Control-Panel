using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Controls;
using Avalonia.Skia;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Views.Tabs;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel;
using Newtonsoft.Json.Linq;
using Xunit;
using AvApp = ConditioningControlPanel.Avalonia.App;

namespace CCP.Avalonia.Tests;

/// <summary>The intake window's lifecycle through the opener Begin Intake uses
/// (WPF IntakeHostService.Launch / DuckMainWindow / ApplyHostFullscreen / StartHeartbeatWatch / Recover).
/// Page messages are fed through HandleMessage; time is a stepped clock.</summary>
public sealed class IntakeLifecycleTests
{
    private static void Setup()
    {
        if (Application.Current is null)
            global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp().UseSkia()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
    }

    private sealed class SteppedClock : TimeProvider
    {
        public DateTimeOffset Now = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private static IntakeHostWindow Only() => Assert.Single(IntakeHostWindow.Snapshot());

    private static async Task WithCleanState(Func<Task> body)
    {
        var fullscreen = CoreSettings.Current.IntakeFullscreen;
        try { await AvaloniaTestDispatcher.RunAsync(() => { Setup(); return body(); }); }
        finally
        {
            await AvaloniaTestDispatcher.RunAsync(() => { IntakeHostWindow.CloseAllForPanic(); return Task.CompletedTask; });
            IntakeHostWindow.RelaunchedOnce = false;
            CoreSettings.Current.IntakeFullscreen = fullscreen;
        }
    }

    [Fact]
    public Task IntakeOwnerTracksShellAndUnhooksOnClose() => WithCleanState(() =>
    {
        var get = NativeWindowOwner.HandleForTests;
        var set = NativeWindowOwner.SetForTests;
        var visible = NativeWindowOwner.NativeVisibleForTests;
        var show = NativeWindowOwner.ShowForTests;
        var owners = new List<Window?>();
        var repaired = new List<Window>();
        NativeWindowOwner.HandleForTests = _ => new PlatformHandle(new IntPtr(42), "HWND");
        NativeWindowOwner.SetForTests = (_, owner) => { owners.Add(owner); return true; };
        NativeWindowOwner.NativeVisibleForTests = _ => false;
        NativeWindowOwner.ShowForTests = repaired.Add;
        var main = new Window();
        main.Show();
        try
        {
            var intake = GradedIntakeTabView.OpenIntake(main, duckMain: false);
            Assert.Same(main, owners.Last());
            Assert.True(intake.IntakeOwnerLinked);
            main.WindowState = WindowState.Minimized;
            Assert.Null(owners.Last());
            Dispatcher.UIThread.RunJobs();
            Assert.Contains(intake, repaired);
            main.WindowState = WindowState.Normal;
            Assert.Same(main, owners.Last());
            main.Hide();
            Assert.Null(owners.Last());
            main.Show();
            Assert.Same(main, owners.Last());
            intake.Close();
            int count = owners.Count;
            main.Hide();
            Assert.Equal(count, owners.Count);
        }
        finally
        {
            main.Close();
            NativeWindowOwner.HandleForTests = get;
            NativeWindowOwner.SetForTests = set;
            NativeWindowOwner.NativeVisibleForTests = visible;
            NativeWindowOwner.ShowForTests = show;
        }
        return Task.CompletedTask;
    });

    // WPF IntakeHostService.cs:153 OwnedByMainWindow on X11: the games' restack watch keeps the run above the panel
    // (never a transient parent, so it is not minimized with it), it closes with the panel, and stops on close.
    [Fact]
    public Task X11IntakeRestacksAbovePanelAndClosesWithIt() => WithCleanState(() =>
    {
        var get = NativeWindowOwner.HandleForTests;
        var restack = global::ConditioningControlPanel.Avalonia.Views.Games.GameWindow.RestackGameAboveOwner;
        NativeWindowOwner.HandleForTests = _ => new PlatformHandle(new IntPtr(42), "XID");
        var main = new Window();
        main.Show();
        int calls = 0;
        IntakeHostWindow? intake = null;
        bool mainClosed = false;
        global::ConditioningControlPanel.Avalonia.Views.Games.GameWindow.RestackGameAboveOwner = (game, shell) =>
        {
            Assert.Same(intake, game);
            Assert.Same(main, shell);
            calls++;
            return true;
        };
        try
        {
            intake = GradedIntakeTabView.OpenIntake(main, duckMain: false);
            Dispatcher.UIThread.RunJobs();
            Assert.True(calls > 0);
            calls = 0;
            main.Activate();
            Dispatcher.UIThread.RunJobs();
            Assert.True(calls > 0);
            main.WindowState = WindowState.Minimized;
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(WindowState.Normal, intake.WindowState);
            main.WindowState = WindowState.Normal;
            main.Close();
            mainClosed = true;
            Dispatcher.UIThread.RunJobs();
            Assert.Empty(IntakeHostWindow.Snapshot());
            calls = 0;
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(0, calls);
        }
        finally
        {
            if (!mainClosed) main.Close();
            NativeWindowOwner.HandleForTests = get;
            global::ConditioningControlPanel.Avalonia.Views.Games.GameWindow.RestackGameAboveOwner = restack;
        }
        return Task.CompletedTask;
    });

    [Fact]
    public Task OwnerCascadeIsVetoedAndResyncsController() => WithCleanState(() =>
    {
        var get = NativeWindowOwner.HandleForTests;
        var set = NativeWindowOwner.SetForTests;
        var owners = new List<Window?>();
        var table = Marshal.AllocHGlobal(5 * IntPtr.Size);
        var controller = Marshal.AllocHGlobal(IntPtr.Size);
        int calls = 0;
        WebHost.WindowsVisibleSetter setter = (IntPtr ptr, int on) => { Assert.Equal(controller, ptr); Assert.Equal(1, on); calls++; return 0; };
        Marshal.WriteIntPtr(table, 4 * IntPtr.Size, Marshal.GetFunctionPointerForDelegate(setter));
        Marshal.WriteIntPtr(controller, table);
        NativeWindowOwner.HandleForTests = _ => new PlatformHandle(new IntPtr(42), "HWND");
        NativeWindowOwner.SetForTests = (_, owner) => { owners.Add(owner); return true; };
        var main = new Window();
        main.Show();
        try
        {
            var intake = GradedIntakeTabView.OpenIntake(main, duckMain: false);
            Dispatcher.UIThread.RunJobs();
            intake.Web.WindowsRenderControllerForTests = () => controller;
            bool handled = false;
            intake.VetoOwnerCascade(IntPtr.Zero, 0x18, new IntPtr(1), new IntPtr(1), ref handled);
            Assert.False(handled);
            Assert.True(intake.IntakeOwnerLinked);
            intake.VetoOwnerCascade(IntPtr.Zero, 0x18, IntPtr.Zero, new IntPtr(1), ref handled);
            Assert.True(handled);
            Assert.False(intake.IntakeOwnerLinked);
            Assert.Null(owners.Last());
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(1, calls);
            intake.Close();
            handled = false;
            intake.VetoOwnerCascade(IntPtr.Zero, 0x18, IntPtr.Zero, new IntPtr(1), ref handled);
            Dispatcher.UIThread.RunJobs();
            Assert.False(handled);
            Assert.Equal(1, calls);
        }
        finally
        {
            main.Close();
            NativeWindowOwner.HandleForTests = get;
            NativeWindowOwner.SetForTests = set;
            Marshal.FreeHGlobal(controller);
            Marshal.FreeHGlobal(table);
            GC.KeepAlive(setter);
        }
        return Task.CompletedTask;
    });

    [Fact]
    public Task HealedWindowsCascadeRestoresWebViewControllerVisibility() => WithCleanState(() =>
    {
        var get = NativeWindowOwner.HandleForTests;
        var set = NativeWindowOwner.SetForTests;
        var visible = NativeWindowOwner.NativeVisibleForTests;
        var show = NativeWindowOwner.ShowForTests;
        var table = Marshal.AllocHGlobal(5 * IntPtr.Size);
        var controller = Marshal.AllocHGlobal(IntPtr.Size);
        int calls = 0, value = 0;
        WebHost.WindowsVisibleSetter setter = (IntPtr ptr, int on) =>
        {
            Assert.Equal(controller, ptr);
            calls++;
            value = on;
            return 0;
        };
        Marshal.WriteIntPtr(table, 4 * IntPtr.Size, Marshal.GetFunctionPointerForDelegate(setter));
        Marshal.WriteIntPtr(controller, table);
        bool nativeVisible = true;
        NativeWindowOwner.HandleForTests = _ => new PlatformHandle(new IntPtr(42), "HWND");
        NativeWindowOwner.SetForTests = (_, _) => true;
        NativeWindowOwner.NativeVisibleForTests = _ => nativeVisible;
        NativeWindowOwner.ShowForTests = _ => nativeVisible = true;
        var main = new Window();
        main.Show();
        try
        {
            var intake = GradedIntakeTabView.OpenIntake(main, duckMain: false);
            intake.Web.WindowsRenderControllerForTests = () => controller;
            main.WindowState = WindowState.Minimized;
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(0, calls); // already visible, no cascade was healed
            main.WindowState = WindowState.Normal;
            nativeVisible = false;
            main.WindowState = WindowState.Minimized;
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(1, calls);
            Assert.Equal(1, value); // WebView2 BOOL true

            // A cascade may land before main is restored, before the queued repair runs.
            main.WindowState = WindowState.Normal;
            nativeVisible = false;
            main.WindowState = WindowState.Minimized;
            main.WindowState = WindowState.Normal;
            Assert.True(intake.IntakeOwnerLinked);
            Dispatcher.UIThread.RunJobs();
            Assert.True(nativeVisible);
            Assert.Equal(2, calls);
            Assert.Equal(1, value);

            intake.Close();
            nativeVisible = false;
            main.WindowState = WindowState.Normal;
            main.WindowState = WindowState.Minimized;
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(2, calls);
        }
        finally
        {
            main.Close();
            NativeWindowOwner.HandleForTests = get;
            NativeWindowOwner.SetForTests = set;
            NativeWindowOwner.NativeVisibleForTests = visible;
            NativeWindowOwner.ShowForTests = show;
            Marshal.FreeHGlobal(controller);
            Marshal.FreeHGlobal(table);
            GC.KeepAlive(setter);
        }
        return Task.CompletedTask;
    });

    // WPF ChaosWebViewHost.cs:254-260, 283: black before the page paints.
    [Fact]
    public Task IntakeWindowAndPageAreBlackBeforeThePagePaints() => WithCleanState(() =>
    {
        var intake = GradedIntakeTabView.OpenIntake(null, duckMain: false);
        Assert.Equal(global::Avalonia.Media.Colors.Black, Assert.IsAssignableFrom<global::Avalonia.Media.ISolidColorBrush>(intake.Background).Color);
        Assert.Equal(global::Avalonia.Media.Colors.Black, Assert.IsAssignableFrom<global::Avalonia.Media.ISolidColorBrush>(intake.Web.Background).Color);
        return Task.CompletedTask;
    });

    [Fact]
    public Task IntakeEnablesAutoplay() => WithCleanState(() =>
    {
        var intake = GradedIntakeTabView.OpenIntake(null, duckMain: false);
        Assert.Contains("--autoplay-policy=no-user-gesture-required", intake.Web.WindowsBrowserArguments);
        return Task.CompletedTask;
    });

    [Fact]
    public Task OpeningRecordsOnceAndHoldEndsOnCloseAndRecovery() => WithCleanState(() =>
    {
        var state = ConditioningControlPanel.Services.EmiDesk.EmiState.Current;
        var engine = ConditioningControlPanel.Services.EmiDesk.EmiLineEngine.Instance;
        state.Usage.TryGetValue("intake", out var before);
        IntakeHostWindow.RelaunchedOnce = false;
        var first = GradedIntakeTabView.OpenIntake(null, duckMain: false);
        Assert.Equal(before + 1, state.Usage["intake"]);
        Assert.Equal("intakeRunning", engine.HeldBy);
        Assert.Same(first, GradedIntakeTabView.OpenIntake(null, duckMain: false));
        Assert.Equal(before + 1, state.Usage["intake"]);
        first.Web.OnBrowserProcessFailed(); Dispatcher.UIThread.RunJobs();
        Assert.Equal(before + 2, state.Usage["intake"]);
        Assert.Equal("intakeRunning", engine.HeldBy);
        Only().HandleMessage("{\"type\":\"intake-close\"}");
        Assert.Null(engine.HeldBy);
        var next = GradedIntakeTabView.OpenIntake(null, duckMain: false);
        next.Close();
        Assert.Null(engine.HeldBy);
        GradedIntakeTabView.OpenIntake(null, duckMain: false);
        IntakeHostWindow.CloseAllForPanic();
        Assert.Null(engine.HeldBy);
        return Task.CompletedTask;
    });

    [Fact]
    public Task AFailedLaunchReleasesTheHold() => WithCleanState(() =>
    {
        var engine = ConditioningControlPanel.Services.EmiDesk.EmiLineEngine.Instance;
        var show = GradedIntakeTabView.LoadAndShowIntake;
        GradedIntakeTabView.LoadAndShowIntake = _ => throw new InvalidOperationException("no engine");
        try
        {
            Assert.Throws<InvalidOperationException>(() => GradedIntakeTabView.OpenIntake(null, duckMain: false));
            Assert.Null(engine.HeldBy);
            Assert.Empty(IntakeHostWindow.Snapshot());
        }
        finally { GradedIntakeTabView.LoadAndShowIntake = show; }
        return Task.CompletedTask;
    });

    [Fact]
    public Task NativeDeathBeforeReadyRetriesWindowedOnceAndIgnoresClosedEngines() => WithCleanState(() =>
    {
        IntakeHostWindow.RelaunchedOnce = false;
        CoreSettings.Current.IntakeFullscreen = true;
        var first = GradedIntakeTabView.OpenIntake(null, duckMain: false);
        first.Web.OnBrowserProcessFailed(); Dispatcher.UIThread.RunJobs(); // a crash during boot has no heartbeat yet
        var second = Only();
        Assert.NotSame(first, second);
        Assert.NotEqual(WindowState.FullScreen, second.WindowState);
        Assert.True(CoreSettings.Current.IntakeFullscreen); // recovery does not overwrite the preference
        first.Web.OnBrowserProcessFailed(); Dispatcher.UIThread.RunJobs();
        Assert.Same(second, Only());
        second.Web.OnBrowserProcessFailed(); Dispatcher.UIThread.RunJobs();
        Assert.Empty(IntakeHostWindow.Snapshot());
        return Task.CompletedTask;
    });

    [Fact]
    public Task NativeRecoveryKeepsDuckChoiceAndRestoresMainOnSecondDeath() => WithCleanState(() =>
    {
        IntakeHostWindow.RelaunchedOnce = false;
        var main = new Window();
        main.Show();
        try
        {
            var first = GradedIntakeTabView.OpenIntake(main, duckMain: true);
            first.Web.OnBrowserProcessFailed(); Dispatcher.UIThread.RunJobs();
            var second = Only();
            Assert.NotSame(first, second);
            Assert.Equal(WindowState.Minimized, main.WindowState);
            second.Web.OnBrowserProcessFailed(); Dispatcher.UIThread.RunJobs();
            Assert.Empty(IntakeHostWindow.Snapshot());
            Assert.NotEqual(WindowState.Minimized, main.WindowState);
        }
        finally { main.Close(); }
        return Task.CompletedTask;
    });

    [Fact]
    public Task TheRunDucksTheControlPanelAndEveryCloseGivesItBack() => WithCleanState(() =>
    {
        var main = new Window();
        main.Show();
        main.WindowState = WindowState.Maximized;

        var run = GradedIntakeTabView.OpenIntake(main, duckMain: true);
        Assert.Equal(WindowState.Minimized, main.WindowState);
        Assert.True(Only().HeartbeatWatchRunning);
        Assert.Same(run, GradedIntakeTabView.OpenIntake(main, duckMain: true)); // one live run: focused, not doubled
        Assert.Same(run, Only());

        IntakeHostWindow.CloseAllForPanic();                       // panic is one of the close paths
        Assert.Empty(IntakeHostWindow.Snapshot());
        Assert.Equal(WindowState.Maximized, main.WindowState);     // a maximised panel comes back maximised

        GradedIntakeTabView.OpenIntake(main, duckMain: false);     // first-ever run: no duck
        Assert.Equal(WindowState.Maximized, main.WindowState);
        main.Close();
        return Task.CompletedTask;
    });

    [Fact]
    public Task BeginUsesUnsavedIntakeHistoryToDuck() => WithCleanState(() =>
    {
        var dir = System.IO.Directory.CreateTempSubdirectory("intake-history-");
        using var card = new ConditioningControlPanel.Services.IntakePunchCardService(
            System.IO.Path.Combine(dir.FullName, "card.json"));
        var previous = AvApp.IntakePunchCard;
        AvApp.IntakePunchCard = card;
        CoreAccount.IsLoggedInProvider = () => true;
        CoreAccount.HasPremiumAccessProvider = () => true;
        CoreAi.IsAvailableProvider = () => true;
        var view = new GradedIntakeTabView();
        var main = new Window { Content = view };
        main.Show();
        try
        {
            view.BtnStartIntake_Click(null, new global::Avalonia.Interactivity.RoutedEventArgs());
            Assert.NotEqual(WindowState.Minimized, main.WindowState);
            Only().Close();
            card.NotifyIntakeCompleted("draft"); // pending save: the live service must win over disk
            Assert.False(System.IO.File.Exists(System.IO.Path.Combine(dir.FullName, "card.json")));
            view.BtnStartIntake_Click(null, new global::Avalonia.Interactivity.RoutedEventArgs());
            Assert.Equal(WindowState.Minimized, main.WindowState);
        }
        finally
        {
            IntakeHostWindow.CloseAllForPanic();
            main.Close();
            AvApp.IntakePunchCard = previous;
            card.Dispose();
            dir.Delete(true);
        }
        return Task.CompletedTask;
    });

    [Fact]
    public Task FullscreenSetEchoesTheRealModeAndTheNextLaunchRemembersIt() => WithCleanState(() =>
    {
        CoreSettings.Current.IntakeFullscreen = false;
        var first = GradedIntakeTabView.OpenIntake(null, duckMain: false);
        Assert.NotEqual(WindowState.FullScreen, first.WindowState);
        var sent = new List<JObject>();
        first.Posted += json => sent.Add(JObject.Parse(json));

        first.HandleMessage("{\"type\":\"fullscreen-set\",\"on\":true}");
        Assert.Equal(WindowState.FullScreen, first.WindowState);
        Assert.True((bool)sent.Single(m => (string?)m["type"] == "fullscreen")["on"]!);
        Assert.True(CoreSettings.Current.IntakeFullscreen);
        first.Close();

        var second = GradedIntakeTabView.OpenIntake(null, duckMain: false);
        Assert.Equal(WindowState.FullScreen, second.WindowState);
        second.HandleMessage("{\"type\":\"fullscreen-set\",\"on\":false}");
        Assert.NotEqual(WindowState.FullScreen, second.WindowState);
        Assert.False(CoreSettings.Current.IntakeFullscreen);
        return Task.CompletedTask;
    });

    // WPF ChaosWebViewHost.SetFullscreen: same mode = nothing; leaving puts a maximized frame back
    // maximized; a real change activates the window.
    [Fact]
    public Task LeavingFullscreenKeepsMaximizedAndTheSameModeIsANoOp() => WithCleanState(() =>
    {
        CoreSettings.Current.IntakeFullscreen = false;
        var intake = GradedIntakeTabView.OpenIntake(null, duckMain: false);
        intake.WindowState = WindowState.Maximized;
        int activations = 0;
        Dispatcher.UIThread.RunJobs();
        intake.Activated += (_, _) => activations++;

        intake.HandleMessage("{\"type\":\"fullscreen-set\",\"on\":false}");   // already windowed: untouched
        Assert.Equal(WindowState.Maximized, intake.WindowState);
        Assert.Equal(0, activations);

        intake.HandleMessage("{\"type\":\"fullscreen-set\",\"on\":true}");
        Assert.Equal(WindowState.FullScreen, intake.WindowState);
        Dispatcher.UIThread.RunJobs();
        Assert.True(activations >= 1);

        intake.HandleMessage("{\"type\":\"fullscreen-set\",\"on\":false}");
        Assert.Equal(WindowState.Maximized, intake.WindowState);             // a maximized frame comes back maximized

        intake.WindowState = WindowState.Normal;
        intake.HandleMessage("{\"type\":\"fullscreen-set\",\"on\":true}");
        intake.HandleMessage("{\"type\":\"fullscreen-set\",\"on\":false}");
        Assert.Equal(WindowState.Normal, intake.WindowState);
        return Task.CompletedTask;
    });

    // WPF IntakeHostService.PostKeptEscape: post kept-escape, then FocusWeb hands the native page the
    // keyboard (here WebHost.FocusPage, the call the game windows use).
    [Fact]
    public Task AKeptEscapeHandsTheKeyboardBackToThePage() => WithCleanState(() =>
    {
        var previous = IntakeHostWindow.FocusPageForTests;
        var order = new List<string>();
        WebHost? focused = null;
        IntakeHostWindow.FocusPageForTests = w => { focused = w; order.Add("focus"); };
        try
        {
            var intake = GradedIntakeTabView.OpenIntake(null, duckMain: false);
            intake.Posted += json => order.Add((string)JObject.Parse(json)["type"]!);
            intake.PostKeptEscape();
            Assert.Same(intake.Web, focused);
            Assert.Equal(new[] { "kept-escape", "focus" }, order);
        }
        finally { IntakeHostWindow.FocusPageForTests = previous; }
        return Task.CompletedTask;
    });

    // Audit e6-1, WPF IntakeHostService.cs:283 (after the duck) and :340 (ready, before init): FocusWeb hands the
    // page the keyboard, so its inputs work before the first click.
    [Fact]
    public Task TheDuckAndThePagesReadyHandTheKeyboardToThePage() => WithCleanState(() =>
    {
        var previous = IntakeHostWindow.FocusPageForTests;
        var order = new List<string>();
        var focused = new List<WebHost>();
        IntakeHostWindow.FocusPageForTests = w => { focused.Add(w); order.Add("focus"); };
        var main = new Window();
        try
        {
            main.Show();
            var intake = GradedIntakeTabView.OpenIntake(main, duckMain: true);
            Assert.Equal(WindowState.Minimized, main.WindowState);
            Assert.Contains(intake.Web, focused);
            order.Clear();
            intake.Posted += json => order.Add((string)JObject.Parse(json)["type"]!);
            intake.HandleMessage("{\"type\":\"ready\"}");
            Assert.Equal(new[] { "focus", "init", "fullscreen" }, order);
            intake.Close();
        }
        finally { IntakeHostWindow.FocusPageForTests = previous; main.Close(); }
        return Task.CompletedTask;
    });

    [Fact]
    public Task ASilentPageRelaunchesOnceWindowedThenGivesUp() => WithCleanState(() =>
    {
        IntakeHostWindow.RelaunchedOnce = false;
        CoreSettings.Current.IntakeFullscreen = true;
        var main = new Window();
        main.Show();
        var first = GradedIntakeTabView.OpenIntake(main, duckMain: true);
        var clock = new SteppedClock();
        first.Clock = clock;

        clock.Now += TimeSpan.FromMinutes(5);
        first.CheckHeartbeat();                                     // still loading: never trips
        Assert.Same(first, Only());

        first.HandleMessage("{\"type\":\"ready\"}");
        clock.Now += TimeSpan.FromSeconds(15);
        first.HandleMessage("{\"type\":\"heartbeat\"}");
        clock.Now += TimeSpan.FromSeconds(19);
        first.CheckHeartbeat();
        Assert.Same(first, Only());                                 // beats keep it alive

        clock.Now += TimeSpan.FromSeconds(2);
        first.CheckHeartbeat();
        var second = Only();
        Assert.NotSame(first, second);                              // relaunched...
        Assert.NotEqual(WindowState.FullScreen, second.WindowState); // ...windowed, despite the remembered mode
        Assert.Equal(WindowState.Minimized, main.WindowState);      // and the duck choice carried

        second.Clock = clock;
        second.HandleMessage("{\"type\":\"ready\"}");
        clock.Now += TimeSpan.FromSeconds(21);
        second.CheckHeartbeat();
        Assert.Empty(IntakeHostWindow.Snapshot());                  // second wedge: gives up
        Assert.NotEqual(WindowState.Minimized, main.WindowState);   // and hands the panel back
        main.Close();
        return Task.CompletedTask;
    });
}
