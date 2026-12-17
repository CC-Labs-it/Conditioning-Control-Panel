using System;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Games;
using ConditioningControlPanel.Avalonia.Views.Tabs;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.GoonGame;
using ConditioningControlPanel.Services.Haptics.Core;
using ConditioningControlPanel.Services.Safety;
using Newtonsoft.Json.Linq;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>The Goon Game host (WPF GoonHostService.cs:229-337 Launch, :426 OnPageReady, :983
/// ApplyHostFullscreen, :1667 watchdog; MainWindow.PlayTab.cs:60-64 door; GameSurfaces.cs:64 panic).</summary>
public sealed partial class GameWindowTests
{
    [Fact]
    public void GoonWatch_PingsOnlyAfterReadyAndPanicCancelsRecovery() => Run((shell, launcher) =>
    {
        var old = GameWindow.GoonUtcNow;
        var now = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        GameWindow.GoonUtcNow = () => now;
        try
        {
            var w = new GameWindow(new GameWindow.Game("goon", "launcher_game_goon_title", "goon/index.html"));
            w.Load(GameWindow.Server()); w.Show();
            var pings = 0;
            w.Posted += json => { if (json.Contains("\"ping\"")) pings++; };
            now = now.AddSeconds(30); w.CheckGoonWatch(now);
            Assert.Contains(w, GameWindow.OpenWindowsForTests());
            Assert.Equal(0, pings);
            w.HandleMessage("{\"type\":\"ready\"}");
            now = now.AddSeconds(9); w.CheckGoonWatch(now);
            Assert.Equal(1, pings);
            w.Closed += (_, _) => GameWindow.CloseAllForPanic();
            now = now.AddSeconds(12); w.CheckGoonWatch(now);
            Assert.DoesNotContain(GameWindow.OpenWindowsForTests(), x => x.Spec.Id == "goon");
        }
        finally { GameWindow.GoonUtcNow = old; }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void GoonWatch_RecoversOnceFromSilentOrFrozenPage(bool frozen) => Run((shell, launcher) =>
    {
        var old = GameWindow.GoonUtcNow;
        var now = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        GameWindow.GoonUtcNow = () => now;
        try
        {
            var w = new GameWindow(new GameWindow.Game("goon", "launcher_game_goon_title", "goon/index.html"));
            w.Load(GameWindow.Server());
            w.Show();
            w.HandleMessage("{\"type\":\"ready\"}");
            if (frozen) w.HandleMessage("{\"type\":\"heartbeat\",\"paint\":1,\"vis\":\"visible\"}");
            for (var i = 0; i < 5; i++)
            {
                now = now.AddSeconds(5);
                if (frozen) w.HandleMessage("{\"type\":\"pong\",\"paint\":1,\"vis\":\"visible\"}");
                w.CheckGoonWatch(now);
            }
            var next = Assert.Single(GameWindow.OpenWindowsForTests().Where(x => x.Spec.Id == "goon"));
            Assert.NotSame(w, next);
            next.HandleMessage("{\"type\":\"ready\"}");
            for (var i = 0; i < 5; i++) { now = now.AddSeconds(5); next.CheckGoonWatch(now); }
            Assert.DoesNotContain(next, GameWindow.OpenWindowsForTests());
            Assert.DoesNotContain(GameWindow.OpenWindowsForTests(), x => x.Spec.Id == "goon");
        }
        finally { GameWindow.GoonUtcNow = old; }
    });

    /// <summary>WPF GoonHostService.cs:300,1789-1792: a recovery relaunch comes back windowed whatever the
    /// remembered mode, and the remembered mode itself is left alone.</summary>
    [Fact]
    public void GoonWatch_RecoveryRelaunchIsWindowed() => Run((shell, launcher) =>
    {
        var old = GameWindow.GoonUtcNow;
        var now = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        GameWindow.GoonUtcNow = () => now;
        try
        {
            CoreSettings.Current.GoonFullscreen = true;
            var w = GameWindow.Launch(GameWindow.GoonId)!;
            Assert.Equal(WindowState.FullScreen, w.WindowState);
            w.HandleMessage("{\"type\":\"ready\"}");
            now = now.AddSeconds(21); w.CheckGoonWatch(now);
            var next = Assert.Single(GameWindow.OpenWindowsForTests(), x => x.Spec.Id == GameWindow.GoonId);
            Assert.NotSame(w, next);
            Assert.Equal(WindowState.Normal, next.WindowState);
            Assert.True(CoreSettings.Current.GoonFullscreen);
            next.Close();
            // Only the relaunch is windowed: the next ordinary open uses the remembered mode again.
            var again = GameWindow.Launch(GameWindow.GoonId)!;
            Assert.Equal(WindowState.FullScreen, again.WindowState);
            again.Close();
        }
        finally { GameWindow.GoonUtcNow = old; CoreSettings.Current.GoonFullscreen = false; }
    });

    /// <summary>WPF MainWindow.xaml.cs:1526-1588 through the shell: once Goon is up the first Escape is its
    /// pause (kept-escape), a second within 2 s is the panic that closes it.</summary>
    [Fact]
    public void Goon_EscapePausesOnceUp_ASecondEscapeClosesIt() => Run((shell, launcher) =>
    {
        var s = CoreSettings.Current;
        var (oldKey, oldEnabled) = (s.PanicKey, s.PanicKeyEnabled);
        try
        {
            CoreAccount.IsLoggedInProvider = () => true;
            (s.PanicKey, s.PanicKeyEnabled) = ("Escape", true);
            launcher.Hide();
            var t0 = new DateTime(2026, 1, 1, 12, 0, 0);
            var w = GameWindow.Launch(GameWindow.GoonId)!;
            w.Activate();
            Dispatcher.UIThread.RunJobs();
            var sent = new System.Collections.Generic.List<JObject>();
            w.Posted += json => sent.Add(JObject.Parse(json));
            w.HandleMessage("{\"type\":\"ready\"}");
            WaitGoonReplies(sent, 3);   // init, fullscreen and the off-thread manifest
            sent.Clear();
            shell.HandlePanicKeyPress(t0);
            Dispatcher.UIThread.RunJobs();
            Assert.Contains(w, GameWindow.OpenWindowsForTests());
            Assert.Equal("kept-escape", (string?)Assert.Single(sent, f => (string?)f["type"] != "cache-state")["type"]);   // the cache bridge ticks on its own timer

            shell.HandlePanicKeyPress(t0.AddSeconds(1));
            Dispatcher.UIThread.RunJobs();
            Assert.False(GameWindow.IsAnyOpen());
        }
        finally { (s.PanicKey, s.PanicKeyEnabled) = (oldKey, oldEnabled); }
    });

    [Fact]
    public void GoonWatch_HiddenPageAndLateUiTickDoNotRecover() => Run((shell, launcher) =>
    {
        var old = GameWindow.GoonUtcNow;
        var now = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        GameWindow.GoonUtcNow = () => now;
        try
        {
            var w = new GameWindow(new GameWindow.Game("goon", "launcher_game_goon_title", "goon/index.html"));
            w.Load(GameWindow.Server()); w.Show(); w.HandleMessage("{\"type\":\"ready\"}");
            w.HandleMessage("{\"type\":\"heartbeat\",\"paint\":1}");
            for (var i = 0; i < 6; i++)
            {
                now = now.AddSeconds(5);
                w.HandleMessage("{\"type\":\"heartbeat\",\"paint\":1,\"vis\":\"hidden\"}");
                w.CheckGoonWatch(now);
            }
            now = now.AddSeconds(30);
            w.HandleMessage("{\"type\":\"pong\",\"paint\":1,\"vis\":\"visible\"}");
            w.CheckGoonWatch(now);
            Assert.Contains(w, GameWindow.OpenWindowsForTests());
            GameWindow.CloseAllForPanic();
            Assert.DoesNotContain(w, GameWindow.OpenWindowsForTests());
        }
        finally { GameWindow.GoonUtcNow = old; }
    });

    /// <summary>WPF GoonHostService.cs:1733-1741: a stalled UI thread (VideoDiag.UiStallMs) restarts the paint clock
    /// rather than relaunching a duel whose heartbeats were only stuck behind the app.</summary>
    [Fact]
    public void GoonWatch_UiThreadStallRestartsThePaintClock() => Run((shell, launcher) =>
    {
        var (oldNow, oldStall) = (GameWindow.GoonUtcNow, GameWindow.GoonUiStallMs);
        var now = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        long stall = 0;
        GameWindow.GoonUtcNow = () => now;
        GameWindow.GoonUiStallMs = () => stall;
        try
        {
            var w = new GameWindow(new GameWindow.Game("goon", "launcher_game_goon_title", "goon/index.html"));
            w.Load(GameWindow.Server()); w.Show(); w.HandleMessage("{\"type\":\"ready\"}");
            w.HandleMessage("{\"type\":\"heartbeat\",\"paint\":1,\"vis\":\"visible\"}");
            for (var i = 0; i < 4; i++) { now = now.AddSeconds(5); w.HandleMessage("{\"type\":\"pong\",\"paint\":1,\"vis\":\"visible\"}"); w.CheckGoonWatch(now); }
            stall = 4000;   // the UI thread itself was stuck: the 20 s frozen figure is not evidence about the page
            now = now.AddSeconds(5); w.HandleMessage("{\"type\":\"pong\",\"paint\":1,\"vis\":\"visible\"}"); w.CheckGoonWatch(now);
            Assert.Contains(w, GameWindow.OpenWindowsForTests());
            stall = 0;
            for (var i = 0; i < 4; i++) { now = now.AddSeconds(5); w.HandleMessage("{\"type\":\"pong\",\"paint\":1,\"vis\":\"visible\"}"); w.CheckGoonWatch(now); }
            Assert.Contains(w, GameWindow.OpenWindowsForTests());   // the clock restarted 20 s ago, not 45 s ago
            GameWindow.CloseAllForPanic();
            Assert.DoesNotContain(w, GameWindow.OpenWindowsForTests());
        }
        finally { (GameWindow.GoonUtcNow, GameWindow.GoonUiStallMs) = (oldNow, oldStall); }
    });

    [Fact]
    public void Goon_SignedInPlayOpensTheGameAndPanicClosesIt() => Run((shell, _) =>
    {
        CoreAccount.IsLoggedInProvider = () => true;
        shell.ShowTab("play");
        Dispatcher.UIThread.RunJobs();
        var button = shell.Named<Control>("PlayTab")!.FindControl<Button>("BtnPlayGoon")!;
        Assert.True(button.IsEnabled);
        Assert.Null(ToolTip.GetTip(button));

        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
        var goon = GameWindow.OpenForTests(GameWindow.GoonId);
        Assert.NotNull(goon);
        Assert.EndsWith("/goon/index.html", goon!.PageUrl!.AbsolutePath);
        // A second press focuses the live game, never a second window.
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
        Assert.Single(GameWindow.OpenWindowsForTests(), w => w.Spec.Id == GameWindow.GoonId);

        PanicSurfaces.All.Single(x => x.Id == "games").Stop(shell);
        Dispatcher.UIThread.RunJobs();
        Assert.Null(GameWindow.OpenForTests(GameWindow.GoonId));
        Assert.False(GameWindow.IsAnyOpen());
    });

    [Fact]
    public void Goon_ReadyGetsInitManifestAndWindowMode() => Run((_, _) =>
    {
        CoreAccount.IsLoggedInProvider = () => true;
        var goon = GameWindow.Launch(GameWindow.GoonId)!;
        var frames = new System.Collections.Generic.List<JObject>();
        goon.Posted += json => frames.Add(JObject.Parse(json));
        goon.HandleMessage("{\"type\":\"ready\"}");
        WaitGoonReplies(frames, 3);   // the inbox boot posts the manifest off the UI thread

        Assert.Equal(new[] { "init", "fullscreen", "manifest" }, frames.Select(f => (string?)f["type"]));
        var init = frames[0];
        Assert.Equal(1, (int)init["protocol"]!);
        Assert.False((bool)init["solo"]!);
        Assert.Equal("", (string?)init["net"]!["authToken"]);   // no confirmed navigation, so no token
        Assert.True((bool)init["net"]!["viaHost"]!);
        Assert.False((bool)init["caps"]!["haptics"]!);   // no toy connected
        // WPF GoonHostService.cs:466-479 sends no assetCache cap: the page reads its compressed cache as on.
        Assert.Null(init["caps"]!["assetCache"]);
        Assert.False((bool)init["autoHost"]!);
        Assert.NotNull(init["discord"]);   // #6027 block still rides on the Goon init
        Assert.NotNull(init["media"]);
        Assert.NotNull(init["consent"]!["liveDurationSec"]);
        Assert.NotNull(frames[2]["images"]);
        Assert.IsType<JArray>(frames[2]["received"]);
        Assert.True(goon.KeptEscapeReady);
        Assert.Equal(PanicPolicy.KeptEscapePage.Goon, goon.KeptEscapePage);
    });

    [Fact]
    public void Goon_NonMediaFramesLeaveTheStaticMediaDelegatesAlone() => Run((_, _) =>
    {
        // r2 review: every Goon frame used to set these process-wide delegates and leak them into later tests.
        var (materialize, release) = (ConditioningControlPanel.Services.GoonGame.GoonOnlineMedia.Materialize,
            ConditioningControlPanel.Services.GoonGame.GoonOnlineMedia.ReleaseTempFile);
        try
        {
            ConditioningControlPanel.Services.GoonGame.GoonOnlineMedia.Materialize = null;
            ConditioningControlPanel.Services.GoonGame.GoonOnlineMedia.ReleaseTempFile = null;
            CoreAccount.IsLoggedInProvider = () => true;
            var goon = GameWindow.Launch(GameWindow.GoonId)!;
            goon.HandleMessage("{\"type\":\"ready\"}");
            goon.HandleMessage("{\"type\":\"heartbeat\"}");
            Assert.Null(ConditioningControlPanel.Services.GoonGame.GoonOnlineMedia.Materialize);
            Assert.Null(ConditioningControlPanel.Services.GoonGame.GoonOnlineMedia.ReleaseTempFile);
        }
        finally
        {
            ConditioningControlPanel.Services.GoonGame.GoonOnlineMedia.Materialize = materialize;
            ConditioningControlPanel.Services.GoonGame.GoonOnlineMedia.ReleaseTempFile = release;
        }
    });

    [Fact]
    public void Goon_FullscreenIsEchoedAndRemembered() => Run((_, _) =>
    {
        CoreAccount.IsLoggedInProvider = () => true;
        var goon = GameWindow.Launch(GameWindow.GoonId)!;
        var frames = new System.Collections.Generic.List<JObject>();
        goon.Posted += json => frames.Add(JObject.Parse(json));

        goon.HandleMessage("{\"type\":\"fullscreen-set\",\"on\":true}");
        Assert.Equal(WindowState.FullScreen, goon.WindowState);
        Assert.True((bool)Assert.Single(frames)["on"]!);
        Assert.True(CoreSettings.Current.GoonFullscreen);
        goon.Close();
        // WPF :300: the next window is built in the remembered mode.
        var again = GameWindow.Launch(GameWindow.GoonId)!;
        Assert.Equal(WindowState.FullScreen, again.WindowState);
        again.HandleMessage("{\"type\":\"fullscreen-set\",\"on\":false}");
        Assert.False(CoreSettings.Current.GoonFullscreen);
    });

    /// <summary>WPF GoonHostService.cs:757-768: a finished practice claims practice and the slip reaches the page.</summary>
    [Fact]
    public void Goon_PracticeResultClaimsSparklesAndPostsTheSlip() => Run((_, _) =>
    {
        var previous = SparklesHead.Service;
        var wire = new RewardWire();
        using var http = new System.Net.Http.HttpClient(wire);
        try
        {
            CoreAccount.IsLoggedInProvider = () => true;
            SparklesHead.Service = new ConditioningControlPanel.Services.Sparkles.Claims.SparklesClaimService(http, () => ("account", "test-token"), "http://localhost");
            var goon = GameWindow.Launch(GameWindow.GoonId)!;
            var frames = new System.Collections.Generic.List<JObject>();
            goon.Posted += json => frames.Add(JObject.Parse(json));
            goon.HandleMessage("{\"type\":\"match-result\",\"practice\":true,\"code\":\"\",\"result\":{\"endReason\":1,\"winnerIsHost\":true,\"localIsHost\":true,\"survivedMs\":90000}}");
            wire.Reply.SetResult(new(System.Net.HttpStatusCode.OK) { Content = new System.Net.Http.StringContent("{ok:true,receipt:{paid:8,credited:8,result:{kind:'duel',outcome:'win'}}}") });
            var deadline = DateTime.UtcNow.AddSeconds(10);
            while (!goon.SparklesPending.IsCompleted && DateTime.UtcNow < deadline) { Dispatcher.UIThread.RunJobs(); System.Threading.Thread.Sleep(1); }
            Assert.True(goon.SparklesPending.IsCompletedSuccessfully);
            Assert.Equal(1, wire.Calls);
            Assert.Equal(("goon", "practice", "win"), ((string?)wire.Body!["game"], (string?)wire.Body["mode"], (string?)wire.Body["result"]!["outcome"]));
            Assert.Single(frames, f => (string?)f["type"] == "sparkles-receipt");
            goon.Close();
        }
        finally { SparklesHead.Service = previous; }
    });

    /// <summary>WPF GoonHostService.cs:469,749-756,2074-2099 and :361: a connected toy is advertised, its state is
    /// pushed, cues play on it, and once the window closes the cue stops and later cues are refused.</summary>
    [Fact]
    public void Goon_ToyCuesPlayOnAConnectedToyAndStopWithTheWindow() => Run((_, _) => WithGoonToy((haptics, toasts, Wait) =>
    {
        var goon = GameWindow.Launch(GameWindow.GoonId)!;
        var frames = new System.Collections.Generic.List<JObject>();
        goon.Posted += json => frames.Add(JObject.Parse(json));
        goon.HandleMessage("{\"type\":\"ready\"}");
        Assert.True((bool)frames.First(f => (string?)f["type"] == "init")["caps"]!["haptics"]!);

        haptics.DisconnectAsync().Wait();
        Assert.True(Wait(() => frames.Any(f => (string?)f["type"] == "haptics-state" && !(bool)f["connected"]!)));
        Assert.True(haptics.ConnectAsync().Result);
        Assert.True(Wait(() => frames.Any(f => (string?)f["type"] == "haptics-state" && (bool)f["connected"]!)));

        goon.HandleMessage("{\"type\":\"toy-pattern\",\"intensity\":0.3,\"durationMs\":0,\"pattern\":\"steady\"}");
        Assert.True(Wait(() => toasts.Any(t => t.Contains('%'))), string.Join(" | ", toasts));
        goon.Close();
        goon.HandleMessage("{\"type\":\"ready\"}");   // a late frame from the closed page must not open the cues again
        System.Threading.Thread.Sleep(400);
        toasts.Clear();
        GoonToyCues.OnPattern(JObject.Parse("{\"intensity\":0.9,\"durationMs\":0}"));
        System.Threading.Thread.Sleep(600);
        Assert.DoesNotContain(toasts, t => t.Contains('%'));
    }));

    /// <summary>The stops that leave the Goon window up. WPF MainWindow.Haptics.cs:747 and MainWindow.xaml.cs:1170
    /// refuse later cues as well; KillAllAudio (App.xaml.cs:1310: remote stop, blink stop) ends only the running one.</summary>
    [Theory]
    [InlineData("haptics-button", true)]
    [InlineData("watchdog", true)]
    [InlineData("remote", false)]
    [InlineData("blink", false)]
    public void Goon_EveryStopEndsTheToyCue(string route, bool refusesLater) => Run((shell, _) => WithGoonToy((_, toasts, Wait) =>
    {
        const string cue = "{\"type\":\"toy-pattern\",\"intensity\":0.5,\"durationMs\":0,\"pattern\":\"wave\"}";
        bool Buzz() => toasts.Any(t => t.Contains('%'));
        var goon = GameWindow.Launch(GameWindow.GoonId)!;
        goon.HandleMessage("{\"type\":\"ready\"}");
        goon.HandleMessage(cue);
        Assert.True(Wait(Buzz));
        switch (route)
        {
            case "haptics-button":
                new HapticsTabView().FindControl<Button>("BtnHapticPanic")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                break;
            case "watchdog":
                try { System.Threading.Tasks.Task.Run(PanicWatchdog.Teardown).Wait(); }
                finally { PanicWatchdog.ResetPressStateForTest(); }   // row C49: no press state leaks to a later test
                PanicAftermath.EndQuiet();
                break;
            case "remote": RemoteStopPass.Post(); Dispatcher.UIThread.RunJobs(); break;
            case "blink":
                Assert.Contains("goon-toys", MainShellWindow.BlinkStopIds);
                PanicSurfaces.All.Single(x => x.Id == "goon-toys").Stop(shell);
                break;
        }
        System.Threading.Thread.Sleep(600);   // past PanicStop's own 400 ms mute
        toasts.Clear();
        System.Threading.Thread.Sleep(1500);
        Assert.False(Buzz(), string.Join(" | ", toasts));
        goon.HandleMessage(cue);
        if (refusesLater) { System.Threading.Thread.Sleep(800); Assert.False(Buzz(), string.Join(" | ", toasts)); }
        else Assert.True(Wait(Buzz));
        Assert.Contains(goon, GameWindow.OpenWindowsForTests());
    }));

    /// <summary>WPF GoonHostService.cs:315,1773: a renderer crash closes GoonToyCues immediately (before the
    /// posted UI-thread recovery even runs) and recovers once into a windowed replacement.</summary>
    [Fact]
    public void Goon_BrowserProcessFailedClosesToysImmediatelyAndRecoversOnce() => Run((_, _) => WithGoonToy((_, toasts, Wait) =>
    {
        var openField = typeof(GoonToyCues).GetField("_open", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
        CoreSettings.Current.GoonFullscreen = true;
        try
        {
            var goon = GameWindow.Launch(GameWindow.GoonId)!;
            goon.HandleMessage("{\"type\":\"ready\"}");
            Assert.True((bool)openField.GetValue(null)!);
            goon.HandleMessage("{\"type\":\"toy-pattern\",\"intensity\":0.5,\"durationMs\":0,\"pattern\":\"steady\"}");
            Assert.True(Wait(() => toasts.Any(t => t.Contains('%'))));

            goon.Web.OnBrowserProcessFailed();
            // Toys close synchronously in the crash handler, before Dispatcher.UIThread processes RecoverGoon().
            Assert.False((bool)openField.GetValue(null)!);

            Dispatcher.UIThread.RunJobs();
            var next = Assert.Single(GameWindow.OpenWindowsForTests(), x => x.Spec.Id == GameWindow.GoonId);
            Assert.NotSame(goon, next);
            Assert.Equal(WindowState.Normal, next.WindowState);

            // A second renderer crash on the recovery window closes it without relaunching a third.
            next.Web.OnBrowserProcessFailed();
            Dispatcher.UIThread.RunJobs();
            Assert.DoesNotContain(GameWindow.OpenWindowsForTests(), x => x.Spec.Id == GameWindow.GoonId);
        }
        finally { CoreSettings.Current.GoonFullscreen = false; }
    }));

    /// <summary>PanicWatchdog and the Haptics tab panic button must close GoonToyCues BEFORE calling PanicStop
    /// so no pending cue can race the hardware all-stop.</summary>
    [Theory]
    [InlineData("watchdog")]
    [InlineData("haptics-button")]
    public void Goon_PanicStopsCloseToyCuesBeforeHapticsPanicStop(string route) => Run((_, _) => WithGoonToy((_, toasts, _) =>
    {
        var openField = typeof(GoonToyCues).GetField("_open", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
        var prevToast = MockProviderV2.Toast;
        bool allStopSeen = false;
        bool openAtPanicStop = true;
        MockProviderV2.Toast = msg =>
        {
            prevToast?.Invoke(msg);
            if (!allStopSeen && msg == "Mock haptics: ALL STOP")
            {
                allStopSeen = true;
                openAtPanicStop = (bool)openField.GetValue(null)!;
            }
        };
        try
        {
            var goon = GameWindow.Launch(GameWindow.GoonId)!;
            goon.HandleMessage("{\"type\":\"ready\"}");
            Assert.True((bool)openField.GetValue(null)!);

            if (route == "watchdog")
            {
                try { System.Threading.Tasks.Task.Run(PanicWatchdog.Teardown).Wait(); }
                finally { PanicWatchdog.ResetPressStateForTest(); }   // row C49: no press state leaks to a later test
                PanicAftermath.EndQuiet();
            }
            else
            {
                new HapticsTabView().FindControl<Button>("BtnHapticPanic")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }

            Assert.True(allStopSeen);
            Assert.False(openAtPanicStop);
        }
        finally { MockProviderV2.Toast = prevToast; }
    }));

    [Fact]
    public void Goon_ExitWindDownClosesToysAndIgnoresOpenPrime() => Run((_, _) =>
    {
        var openField = typeof(GoonToyCues).GetField("_open", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
        var oldPremium = CoreEntitlement.HasPremiumProvider;
        var oldDenied = CoreEntitlement.ShowDeniedHandler;
        var denied = 0;
        try
        {
            CoreAccount.IsLoggedInProvider = () => true;
            CoreEntitlement.HasPremiumProvider = () => false;
            CoreEntitlement.ShowDeniedHandler = _ => denied++;
            var goon = GameWindow.Launch(GameWindow.GoonId)!;
            goon.HandleMessage("{\"type\":\"ready\"}");
            Assert.True((bool)openField.GetValue(null)!);

            goon.HandleMessage("{\"type\":\"open-prime\"}");
            Assert.Equal(1, denied);

            goon.HandleMessage("{\"type\":\"exit\"}");
            Assert.False((bool)openField.GetValue(null)!);
            goon.HandleMessage("{\"type\":\"open-prime\"}");
            Assert.Equal(1, denied);
            goon.Close();
        }
        finally
        {
            CoreEntitlement.HasPremiumProvider = oldPremium;
            CoreEntitlement.ShowDeniedHandler = oldDenied;
        }
    });

    [Fact]
    public void Goon_BrowserProcessFailedDuringExitWindDownClosesWithoutRelaunch() => Run((_, _) =>
    {
        CoreAccount.IsLoggedInProvider = () => true;
        var goon = GameWindow.Launch(GameWindow.GoonId)!;
        goon.HandleMessage("{\"type\":\"ready\"}");
        goon.HandleMessage("{\"type\":\"exit\"}");

        goon.Web.OnBrowserProcessFailed();
        Dispatcher.UIThread.RunJobs();

        Assert.DoesNotContain(GameWindow.OpenWindowsForTests(), x => x.Spec.Id == GameWindow.GoonId);
    });

    private static void WithGoonToy(Action<HapticService, System.Collections.Concurrent.ConcurrentQueue<string>, Func<Func<bool>, bool>> body)
    {
        var s = CoreSettings.Current.Haptics;
        s.EnsureV2Migrated();
        var old = (CoreHaptics.Service, CoreEntitlement.HasPremiumProvider, MockProviderV2.Toast);
        var toasts = new System.Collections.Concurrent.ConcurrentQueue<string>();
        MockProviderV2.Toast = toasts.Enqueue;
        CoreEntitlement.HasPremiumProvider = () => true;
        (s.Enabled, s.ButtplugUrl) = (true, "ws://127.0.0.1:1");
        s.V2.Provider("mock").Enabled = true;
        s.V2.Provider("buttplug").Enabled = false;
        s.V2.Provider("lovense").Enabled = false;
        var haptics = new HapticService(s);
        CoreHaptics.Service = haptics;
        bool Wait(Func<bool> done)
        {
            for (var t = 0; t < 3000 && !done(); t += 20) { Dispatcher.UIThread.RunJobs(); System.Threading.Thread.Sleep(20); }
            return done();
        }
        try
        {
            Assert.True(haptics.ConnectAsync().Result);
            CoreAccount.IsLoggedInProvider = () => true;
            body(haptics, toasts, Wait);
        }
        finally
        {
            haptics.PanicStop();
            haptics.Dispose();
            (CoreHaptics.Service, CoreEntitlement.HasPremiumProvider, MockProviderV2.Toast) = old;
        }
    }

    /// <summary>WPF GoonHostService.cs:258 NoteOpen("goon"): every open counts for Emi's ring, a refocus does not.</summary>
    [Fact]
    public void Goon_OpenNotesUsageOnce() => Run((_, _) =>
    {
        var (old, usage) = (GameWindow.RaceNoteUsage, new System.Collections.Generic.List<string>());
        GameWindow.RaceNoteUsage = usage.Add;
        try
        {
            GameWindow.Launch(GameWindow.GoonId);
            GameWindow.Launch(GameWindow.GoonId);
            Assert.Equal(new[] { GameWindow.GoonId }, usage);
        }
        finally { GameWindow.RaceNoteUsage = old; }
    });
}
